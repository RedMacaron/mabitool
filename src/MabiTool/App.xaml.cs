using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using MabiTool.Core;
using MabiTool.Dxvk;
using MabiTool.Network;
using MabiTool.Priority;
using MabiTool.Recording;
using MabiTool.UI;
using Forms = System.Windows.Forms;

namespace MabiTool;

public partial class App : Application
{
    private const int HotkeyId = 1;
    private Mutex? _instance;
    private EventWaitHandle? _showRequest;
    private Forms.NotifyIcon? _tray;
    private MainWindow? _window;
    private HwndSource? _hotkeySource;

    public Settings Settings { get; private set; } = null!;
    public RecorderService Recorder { get; private set; } = null!;
    public PriorityService Priority { get; private set; } = null!;
    public bool IsExiting { get; private set; }
    /// <summary>찾아 둔 새 버전. 없거나 아직 확인하지 않았으면 null.</summary>
    public AppRelease? NewRelease { get; private set; }
    /// <summary>새 버전을 확인해 <see cref="NewRelease"/>가 정해졌을 때.</summary>
    public event Action? UpdateChecked;
    internal Updater Updater = new();
    private bool _exitRequested;
    private long _unreportedDrops, _nextDropNotice;

    // 시험할 때 실제 네트워크 설정을 바꾸지 않도록 갈아 끼운다.
    internal Func<bool> IsFastPingOn = () => FastPing.GetStatus() is { IsApplied: true };
    internal Func<Task> ReleaseFastPing = () => FastPing.SetAsync(false);
    internal Func<string, bool> ConfirmExit = message =>
        MessageBox.Show(message, "MabiTool", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (e.Args is [FastPing.CommandLineSwitch, var mode])
        {
            Shutdown(FastPing.RunElevated(mode));
            return;
        }
        if (e.Args is [Updater.Switch, var process, var target, .. var restart])
        {
            if (Updater.Replace(int.Parse(process), target, restart) is { } problem)
                MessageBox.Show($"업데이트하지 못해 이전 버전을 다시 켰습니다.\n{problem}", "MabiTool", MessageBoxButton.OK, MessageBoxImage.Warning);
            Shutdown();
            return;
        }

        // 데이터 폴더가 다르면(시험용) 별개의 프로그램으로 취급한다.
        var identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Settings.DataDirectory.ToUpperInvariant())))[..16];
        _showRequest = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\MabiTool.Show.{identity}");
        _instance = new Mutex(true, $@"Local\MabiTool.Instance.{identity}", out var first);
        if (!first)
        {
            _showRequest.Set(); // 이미 실행 중인 창을 띄운다.
            Shutdown();
            return;
        }
        ThreadPool.RegisterWaitForSingleObject(_showRequest, (_, _) => Dispatcher.BeginInvoke(ShowWindow), null, -1, false);

        Diagnostics.Start();
        DispatcherUnhandledException += (_, args) =>
        {
            Log.Error("처리되지 않은 오류", args.Exception);
            _window?.ShowMessage($"⚠ {args.Exception.Message}");
            args.Handled = true;
        };

        Settings = Settings.Load();
        Appearance.Apply(Settings);
        Recorder = CreateRecorder();
        Priority = new PriorityService(Settings);
        _window = new MainWindow(this, new DxvkService(Settings));
        CreateTray();
        RegisterQuickSaveHotkey();
        if (!e.Args.Contains(AutoStart.TraySwitch)) ShowWindow();

        if (e.Args is [Updater.UpdatedSwitch, var previous, ..])
        {
            var text = $"업데이트했습니다: {previous} → {Updater.Current}";
            Notices.Add(FeatureLevel.On, text);
            _window.ShowMessage(text);
        }
        _ = Updater.CleanUpAsync();
        if (Updater.IsSupported) WatchForUpdates();
    }

    /// <summary>켠 직후와 12시간마다 새 버전이 있는지만 확인한다. 설치는 사용자가 설정에서 시작한다.</summary>
    private async void WatchForUpdates()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(12));
        do
        {
            try { await CheckForUpdateAsync(); }
            catch (Exception e) { Log.Write($"업데이트 확인 실패: {e.Message}"); }
        }
        while (await timer.WaitForNextTickAsync());
    }

    public async Task<AppRelease?> CheckForUpdateAsync()
    {
        var found = await Updater.FindNewerAsync();
        if (found is not null && found.Version != NewRelease?.Version)
            Notices.Add(FeatureLevel.Attention, $"새 버전({found.Version})이 나왔습니다. 설정에서 업데이트할 수 있습니다.");
        NewRelease = found;
        UpdateChecked?.Invoke();
        return found;
    }

    /// <summary>저장 위치가 바뀌었을 때 녹화 서비스를 새로 만든다.</summary>
    public async Task RestartRecorderAsync()
    {
        var old = Recorder;
        await Task.Run(old.Dispose);
        Recorder = CreateRecorder();
    }

    private RecorderService CreateRecorder()
    {
        var recorder = new RecorderService(Settings);
        recorder.FramesDropped += count => Dispatcher.BeginInvoke(() => ReportDrops(count));
        return recorder;
    }

    /// <summary>게임을 방해하지 않도록 5분 동안 놓친 수를 모아 한 번만 알린다.</summary>
    private void ReportDrops(long count)
    {
        _unreportedDrops += count;
        if (Environment.TickCount64 < _nextDropNotice) return;
        var text = $"녹화 중 프레임 {_unreportedDrops}개를 놓쳤습니다.";
        (_unreportedDrops, _nextDropNotice) = (0, Environment.TickCount64 + 5 * 60_000);
        Notices.Add(FeatureLevel.Attention, text);
        if (Settings.NotifyDrops) _tray?.ShowBalloonTip(3000, "MabiTool", text, Forms.ToolTipIcon.None);
    }

    private void ShowWindow()
    {
        if (_window is null) return;
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    private void CreateTray()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("열기", null, (_, _) => ShowWindow());
        menu.Items.Add("종료", null, async (_, _) => await ExitAsync());
        using var icon = GetResourceStream(new Uri("/MabiTool;component/Assets/app.ico", UriKind.Relative)).Stream;
        _tray = new Forms.NotifyIcon
        {
            Icon = new System.Drawing.Icon(icon, Forms.SystemInformation.SmallIconSize), Text = "MabiTool", ContextMenuStrip = menu, Visible = true,
        };
        _tray.DoubleClick += (_, _) => ShowWindow();
    }

    /// <summary>적용한 것을 모두 되돌리고 종료한다. 되돌리지 못했을 때 사용자가 취소하면 계속 실행한다.</summary>
    public Task ExitAsync() => ExitAsync(false);

    /// <summary>준비된 새 버전으로 바꾸고 다시 켠다. 곧 돌아오므로 패스트핑은 그대로 둔다.</summary>
    public Task RestartForUpdateAsync() => ExitAsync(true);

    private async Task ExitAsync(bool forUpdate)
    {
        if (_exitRequested) return;
        _exitRequested = true;
        _window?.BeginExit(forUpdate ? "새 버전으로 바꾸고 다시 켜는 중…" : "적용한 것을 해제하고 종료하는 중…");
        if (_window is not null) await _window.PendingSave;
        if (forUpdate)
        {
            try { Updater.Launch(_window is { IsVisible: true } ? [] : [AutoStart.TraySwitch]); }
            catch
            {
                _exitRequested = false;
                _window?.CancelExit();
                throw;
            }
        }
        else if (!await TryReleaseFastPingAsync())
        {
            _exitRequested = false;
            _window?.CancelExit();
            return;
        }

        IsExiting = true;
        _window?.Close();
        _hotkeySource?.Dispose();
        if (_tray is not null)
        {
            _tray.Visible = false;
            _tray.Dispose();
        }
        Priority.Dispose();
        Recorder.Dispose();
        Diagnostics.Stop("종료");
        Shutdown();
    }

    /// <returns>종료해도 되면 true.</returns>
    private async Task<bool> TryReleaseFastPingAsync()
    {
        if (!Settings.ReleaseFastPingOnExit || !IsFastPingOn()) return true;
        try
        {
            await ReleaseFastPing();
            return true;
        }
        catch (Exception e)
        {
            Log.Warn($"종료하면서 패스트핑을 해제하지 못함: {e.Message}");
            return ConfirmExit($"패스트핑을 해제하지 못했습니다.\n{e.Message}\n\n패스트핑을 켜 둔 채로 종료할까요?");
        }
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        base.OnSessionEnding(e);
        IsExiting = true; // 이어서 창이 닫힐 때 패스트핑 해제(관리자 권한 요청)를 시작하지 않는다.
        Diagnostics.Stop("Windows 종료 또는 로그아웃");
    }

    private void RegisterQuickSaveHotkey()
    {
        _hotkeySource = new HwndSource(new HwndSourceParameters("MabiTool.Hotkey") { ParentWindow = new IntPtr(-3) /* HWND_MESSAGE */ });
        _hotkeySource.AddHook((IntPtr _, int message, IntPtr _, IntPtr _, ref bool handled) =>
        {
            if (message == 0x0312 /* WM_HOTKEY */)
            {
                handled = true;
                QuickSave();
            }
            return IntPtr.Zero;
        });
        const uint modifiers = 0x0002 /* CONTROL */ | 0x0004 /* SHIFT */ | 0x4000 /* NOREPEAT */;
        if (!RegisterHotKey(_hotkeySource.Handle, HotkeyId, modifiers, 0x79 /* F10 */))
            _window!.ShowMessage("⚠ 빠른 저장 단축키(Ctrl+Shift+F10)를 다른 프로그램이 쓰고 있습니다.");
    }

    private async void QuickSave()
    {
        var result = await _window!.QuickSaveAsync();
        _tray?.ShowBalloonTip(3000, "빠른 저장", result, Forms.ToolTipIcon.None);
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
}
