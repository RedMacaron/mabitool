using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using MabiTool.Core;
using MabiTool.Dxvk;
using MabiTool.Recording;
using MabiTool.UI.Pages;
using Microsoft.Win32;
using Page = MabiTool.UI.Pages.Page;

namespace MabiTool.UI;

/// <summary>왼쪽 메뉴로 화면을 오가고, 게임·PC 상태와 알림을 보여 주는 틀.</summary>
public partial class MainWindow : Window
{
    private readonly App _app;
    private readonly DispatcherTimer _status = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _toastLife = new();
    private readonly SystemUsage _usage = new();
    private readonly Dictionary<Page, RadioButton> _tabs;
    private Page _current;

    public MainWindow(App app, DxvkService dxvk)
    {
        _app = app;
        InitializeComponent();
        // 화면이 작은 노트북에서는 작업 표시줄을 뺀 크기에 맞춘다.
        (Width, Height) = (Math.Min(Width, SystemParameters.WorkArea.Width), Math.Min(Height, SystemParameters.WorkArea.Height));
        _current = Home;

        Blackbox.Initialize(app, ShowMessage);
        Dxvk.Initialize(app.Settings, dxvk, ShowMessage);
        Network.Initialize(ShowMessage);
        Priority.Initialize(app.Settings, app.Priority, ShowMessage);
        SettingsView.Initialize(app, ShowMessage, Blackbox, DescribeState);
        Home.Initialize(app, Blackbox, Dxvk, Network, Priority);
        Home.Opened += Open;

        _tabs = new()
        {
            [Home] = HomeTab, [Blackbox] = BlackboxTab, [Network] = NetworkTab,
            [Dxvk] = DxvkTab, [Priority] = PriorityTab, [SettingsView] = SettingsTab,
        };
        foreach (var (page, tab) in _tabs) tab.Checked += (_, _) => Show(page);
        HomeTab.IsChecked = true;

        Appearance.Changed += () => Appearance.ApplyTo(this);
        SourceInitialized += (_, _) => Appearance.ApplyTo(this);
        // Windows의 밝게/어둡게 설정이 바뀌면 따라간다.
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category == UserPreferenceCategory.General && app.Settings.Theme == "System")
                Dispatcher.BeginInvoke(() => Appearance.Apply(app.Settings));
        };

        NoticeList.ItemsSource = Notices.Items;
        Notices.Items.CollectionChanged += (_, e) =>
        {
            NoNotices.Visibility = Notices.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (e.Action == NotifyCollectionChangedAction.Add && !NoticePopup.IsOpen) UnreadDot.Visibility = Visibility.Visible;
        };
        _status.Tick += (_, _) => RefreshStatus();
        _toastLife.Tick += (_, _) => HideToast();
        Fairy.MouseLeftButtonDown += (_, _) => Hop();

        IsVisibleChanged += (_, _) => UpdateActivity();
        StateChanged += (_, _) => UpdateActivity();
        PreviewKeyDown += OnKey;
        MouseDown += (_, e) => { if (e.ChangedButton == MouseButton.XButton1) Open(Home); };
    }

    private bool _active;

    /// <summary>보이지 않거나 최소화된 동안에는 화면 갱신을 모두 멈춘다.</summary>
    private void UpdateActivity()
    {
        var active = IsVisible && WindowState != WindowState.Minimized;
        if (active == _active) return;
        _active = active;
        if (active)
        {
            _usage.Cpu(); // 창이 숨어 있던 동안의 평균이 나오지 않게 기준을 새로 잡는다.
            _current.Activate();
            RefreshStatus();
            _status.Start();
        }
        else
        {
            _status.Stop();
            _current.Deactivate();
        }
    }

    // ── 화면 이동 ─────────────────────────────────

    private void Open(Page page) => _tabs[page].IsChecked = true;

    private void Show(Page page)
    {
        var changed = page != _current;
        if (changed)
        {
            if (_active) _current.Deactivate();
            _current.Visibility = Visibility.Collapsed;
        }
        _current = page;
        page.Visibility = Visibility.Visible;
        PageTitle.Text = page.Title;
        PageIcon.Kind = page.IconKind;
        PageIcon.Visibility = page.IconKind is null ? Visibility.Collapsed : Visibility.Visible;
        HeaderActions.Content = page.HeaderActions;
        if (_active)
        {
            page.Activate();
            RefreshStatus();
        }
        if (!changed || !SystemParameters.ClientAreaAnimation) return;
        PageHost.BeginAnimation(OpacityProperty, Animate(0, 1, 180));
        PageSlide.BeginAnimation(TranslateTransform.YProperty, Animate(14, 0, 240));
    }

    private static DoubleAnimation Animate(double from, double to, int milliseconds) =>
        new(from, to, TimeSpan.FromMilliseconds(milliseconds)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (_current.HandleKey(e)) e.Handled = true;
        else if (e.Key == Key.Escape && _current != Home && Keyboard.FocusedElement is not (ComboBoxItem or ComboBox { IsDropDownOpen: true }))
        {
            Open(Home);
            e.Handled = true;
        }
    }

    private void Settings_Click(object sender, RoutedEventArgs e) => Open(SettingsView);

    // ── 상태 ────────────────────────────────────

    private void RefreshStatus()
    {
        var running = Game.IsRunning;
        GameBadge.Show(running ? FeatureLevel.On : FeatureLevel.Off, running ? "마비노기 실행 중" : "마비노기 꺼짐");

        var (text, level) = _current.Header;
        (Subtitle.Visibility, SubtitleBadge.Visibility) = level is null ? (Visibility.Visible, Visibility.Collapsed) : (Visibility.Collapsed, Visibility.Visible);
        if (level is { } shown) SubtitleBadge.Show(shown, text);
        else Subtitle.Text = text;

        if (_usage.Cpu() is { } cpu) CpuText.Text = $"CPU {cpu}%";
        MemoryText.Text = $"RAM {SystemUsage.Memory().Used / (double)(1L << 30):F1}GB";
        Say(Greeting(running));
    }

    private string Greeting(bool running)
    {
        if (!Blackbox.PendingSave.IsCompleted) return "영상을 저장하고 있어요!";
        if (_app.Recorder.State == RecorderState.Error) return "녹화에 문제가 생겼어요";
        if (_app.NewRelease is not null) return "MabiTool 새 버전이\n나왔어요!";
        if (Dxvk.IsUpdateAvailable) return "DXVK 새 버전이\n나왔어요!";
        if (!running) return _app.Settings.RecordingEnabled || _app.Settings.PriorityEnabled ? "마비노기를\n기다리고 있어요" : "오늘도 에린에서\n만나요!";
        if (new Page[] { Dxvk, Network, Priority }.All(p => p.Summary.Level == FeatureLevel.On)) return "에린 최적화 완료!";
        return _app.Recorder.IsRecording ? "열심히 녹화하고\n있어요!" : "즐거운 모험 되세요!";
    }

    private void Say(string text)
    {
        if (BubbleText.Text == text) return;
        BubbleText.Text = text;
        if (!SystemParameters.ClientAreaAnimation) return;
        var pop = new DoubleAnimation(0.6, 1, TimeSpan.FromMilliseconds(320)) { EasingFunction = new BackEase { Amplitude = 0.6, EasingMode = EasingMode.EaseOut } };
        BubblePop.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        BubblePop.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
        Hop();
    }

    /// <summary>요정이 두 번 폴짝 뛴다.</summary>
    private void Hop()
    {
        if (!SystemParameters.ClientAreaAnimation) return;
        FairyHop.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, -7, TimeSpan.FromMilliseconds(130))
        {
            AutoReverse = true, RepeatBehavior = new RepeatBehavior(2), FillBehavior = FillBehavior.Stop,
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
        });
    }

    private string DescribeState() => string.Join(Environment.NewLine, new Page[] { Blackbox, Dxvk, Network, Priority }
        .Select(p => $"{p.Title}: {p.Summary.State} / {p.Summary.Detail.ReplaceLineEndings(" / ")}")
        .Prepend($"마비노기: {(Game.IsRunning ? $"실행 중 ({Game.StartTime:HH:mm:ss} 시작)" : "꺼짐")}"));

    // ── 알림 ────────────────────────────────────

    /// <summary>위쪽에 잠깐 보여 준다. "⚠"로 시작하면 문제로 보고 소식에도 남긴다.</summary>
    public void ShowMessage(string message)
    {
        var problem = message.StartsWith('⚠');
        var text = message.TrimStart('⚠', ' ');
        if (text.Length == 0)
        {
            HideToast();
            return;
        }
        if (problem) Notices.Add(FeatureLevel.Error, text);

        MessageText.Text = text;
        ToastIcon.Kind = problem ? "circle-alert" : "sparkles";
        ToastIcon.SetResourceReference(UI.Icon.ForegroundProperty, problem ? "DangerBrush" : "AccentTextBrush");
        if (Toast.Visibility != Visibility.Visible)
        {
            Toast.Visibility = Visibility.Visible;
            if (SystemParameters.ClientAreaAnimation)
            {
                Toast.BeginAnimation(OpacityProperty, Animate(0, 1, 160));
                ToastSlide.BeginAnimation(TranslateTransform.YProperty, Animate(-18, 0, 260));
            }
        }
        _toastLife.Interval = TimeSpan.FromSeconds(problem ? 9 : 5);
        _toastLife.Stop();
        _toastLife.Start();
    }

    private void HideToast()
    {
        _toastLife.Stop();
        Toast.Visibility = Visibility.Collapsed;
    }

    private void Toast_Click(object sender, MouseButtonEventArgs e) => HideToast();

    private void Bell_Click(object sender, RoutedEventArgs e) => NoticePopup.IsOpen = true;

    private void Notices_Opened(object? sender, EventArgs e)
    {
        UnreadDot.Visibility = Visibility.Collapsed;
        BellButton.IsHitTestVisible = false; // 열린 상태에서 종을 누르면 닫히기만 하고 다시 열리지 않게 한다.
    }

    private void Notices_Closed(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(() => BellButton.IsHitTestVisible = true, DispatcherPriority.Background);

    // ── 저장과 종료 ───────────────────────────────

    public Task<string> QuickSaveAsync() => Blackbox.QuickSaveAsync();

    /// <summary>진행 중인 클립 저장. 없으면 완료된 작업.</summary>
    public Task PendingSave => Blackbox.PendingSave;

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_app.IsExiting) return;
        e.Cancel = true; // 완전히 종료할 때도 되돌리기가 끝난 뒤에 닫는다.
        if (_app.Settings.CloseToTray) Hide();
        else _ = _app.ExitAsync();
    }

    public void BeginExit(string message)
    {
        ((UIElement)Content).IsEnabled = false;
        ShowMessage(message);
        _toastLife.Stop();
    }

    public void CancelExit()
    {
        ((UIElement)Content).IsEnabled = true;
        ShowMessage("종료를 취소했습니다.");
    }
}
