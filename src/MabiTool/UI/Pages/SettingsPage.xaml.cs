using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using MabiTool.Core;
using Microsoft.Win32;

namespace MabiTool.UI.Pages;

/// <param name="Value">설정에 저장하는 색. null이면 기본 분홍색.</param>
public sealed record AccentChoice(string Name, string? Value, Brush Brush);

/// <param name="Source">설정에 저장하는 글꼴 이름. null이면 함께 들어 있는 Pretendard.</param>
public sealed record FontChoice(string Name, string? Source, FontFamily Family);

public partial class SettingsPage : Page
{
    private static readonly (string Name, string Value)[] Accents =
    [
        ("파랑", "#2F80ED"), ("청록", "#1FB5AD"), ("초록", "#34B978"), ("연두", "#86C440"),
        ("노랑", "#F2BE2C"), ("주황", "#F98F3C"), ("빨강", "#F2474F"), ("보라", "#A864EA"),
    ];

    private App _app = null!;
    private Action<string> _report = null!;
    private BlackboxPage _blackbox = null!;
    private Func<string> _describeState = null!;
    private readonly List<Action> _numbers = [];
    private bool _loading = true;

    private Settings Settings => _app.Settings;

    public SettingsPage() => InitializeComponent();

    public void Initialize(App app, Action<string> report, BlackboxPage blackbox, Func<string> describeState)
    {
        (_app, _report, _blackbox, _describeState) = (app, report, blackbox, describeState);

        var standard = new AccentChoice("분홍 (기본)", null, new SolidColorBrush(Appearance.Accent(new Settings())));
        AccentList.ItemsSource = Accents
            .Select(a => new AccentChoice(a.Name, a.Value, (Brush)new BrushConverter().ConvertFromString(a.Value)!))
            .Prepend(standard).ToArray();
        ShowAppearance();
        Appearance.Changed += ShowAppearance;
        app.UpdateChecked += ShowUpdate; // 이 화면을 보고 있을 때 자동으로 찾아도 버튼이 바뀌게 한다.

        AddNumber(RingMinutesBox, "보관 시간", 1, 10080, () => Settings.RingMinutes, v => Settings.RingMinutes = v);
        AddNumber(RingCapacityBox, "최대 용량", 1, 100000, () => Settings.RingCapacityGb, v => Settings.RingCapacityGb = v);
        AddNumber(BitrateBox, "비트레이트", 1, 200, () => Settings.BitrateMbps, v => Settings.BitrateMbps = v);
        AddNumber(FpsBox, "프레임", 10, 240, () => Settings.Fps, v => Settings.Fps = v);
        AddNumber(ClipSecondsBox, "빠른 저장 길이", 5, 3600, () => Settings.ClipSeconds, v => Settings.ClipSeconds = v);
        VersionText.Text = $"MabiTool v{typeof(App).Assembly.GetName().Version!.ToString(3)} ({Diagnostics.BuildTime():yyyy-MM-dd} 빌드)";
    }

    public override async void Activate()
    {
        ShowSettings();
        if (FontBox.ItemsSource is null) await Run(_report, LoadFontsAsync);
    }

    public override void Deactivate() => Keyboard.ClearFocus(); // 입력하던 숫자를 반영하고 떠난다.

    public override bool HandleKey(KeyEventArgs e) => e.Key == Key.Escape && (BackgroundInput.ClosePalette() || AccentInput.ClosePalette());

    // ── 화면 ────────────────────────────────────

    /// <summary>화면 글자가 모두 한글이므로 한글을 지원하는 글꼴만 보여 준다.</summary>
    private async Task LoadFontsAsync()
    {
        var names = await Task.Run(() => Fonts.SystemFontFamilies
            .Where(SupportsHangul)
            .Select(f => (Name: DisplayName(f), f.Source))
            .OrderBy(f => f.Name, StringComparer.CurrentCulture).ToArray());
        var standard = new FontChoice("Pretendard (기본)", null, Appearance.DefaultFont);
        var fonts = names.Select(f => new FontChoice(f.Name, f.Source, new FontFamily(f.Source))).Prepend(standard).ToArray();

        _loading = true;
        FontBox.ItemsSource = fonts;
        FontBox.SelectedItem = fonts.FirstOrDefault(f => f.Source == Settings.FontFamily) ?? standard;
        FontBox.IsEnabled = true;
        _loading = false;
    }

    private static bool SupportsHangul(FontFamily family)
    {
        try
        {
            return family.GetTypefaces().FirstOrDefault()?.TryGetGlyphTypeface(out var glyphs) == true
                && glyphs.CharacterToGlyphMap.ContainsKey('가');
        }
        catch (Exception e) when (e is System.IO.IOException or ArgumentException or NotSupportedException or UnauthorizedAccessException)
        {
            return false; // 손상되었거나 읽을 수 없는 글꼴
        }
    }

    private static string DisplayName(FontFamily family) =>
        family.FamilyNames.TryGetValue(XmlLanguage.GetLanguage(CultureInfo.CurrentUICulture.IetfLanguageTag), out var name)
        || family.FamilyNames.TryGetValue(XmlLanguage.GetLanguage("ko-KR"), out name) ? name : family.Source;

    /// <summary>테마와 색 항목을 지금 적용된 값으로 맞춘다.</summary>
    private void ShowAppearance()
    {
        _loading = true;
        foreach (RadioButton button in ThemePanel.Children) button.IsChecked = (string)button.Tag == Settings.Theme;
        BackgroundInput.Color = Appearance.Background;
        // 직접 입력한 색이 목록에 없으면 아무것도 고르지 않은 상태가 된다.
        AccentList.SelectedItem = AccentList.Items.Cast<AccentChoice>().FirstOrDefault(a => a.Value == Settings.AccentColor);
        AccentInput.Color = Appearance.Accent(Settings);
        _loading = false;
    }

    private void ApplyAppearance()
    {
        Settings.Save();
        Appearance.Apply(Settings);
    }

    private void Theme_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        Settings.Theme = (string)((RadioButton)sender).Tag;
        // 처음 고르면 지금 보이는 배경색에서 시작한다.
        if (Settings.Theme == "Custom") Settings.BackgroundColor ??= Appearance.ToText(Appearance.Background);
        ApplyAppearance();
    }

    private void Background_Entered(Color color)
    {
        (Settings.Theme, Settings.BackgroundColor) = ("Custom", Appearance.ToText(color));
        ApplyAppearance();
    }

    private void Accent_Entered(Color color)
    {
        Settings.AccentColor = Appearance.ToText(color);
        ApplyAppearance();
    }

    private void Accent_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || AccentList.SelectedItem is not AccentChoice accent) return;
        Settings.AccentColor = accent.Value;
        ApplyAppearance();
    }

    private void Font_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || FontBox.SelectedItem is not FontChoice font) return;
        Settings.FontFamily = font.Source;
        ApplyAppearance();
    }

    private void Exit_Changed(object sender, RoutedEventArgs e)
    {
        Settings.CloseToTray = CloseToTrayOption.IsChecked == true;
        Settings.ReleaseFastPingOnExit = ReleaseFastPingToggle.IsChecked == true;
        Settings.Save();
    }

    // ── 녹화와 일반: 입력을 마치면 바로 반영한다 ────────────────────

    private void ShowSettings()
    {
        (CloseToTrayOption.IsChecked, CloseToExitOption.IsChecked) = (Settings.CloseToTray, !Settings.CloseToTray);
        ReleaseFastPingToggle.IsChecked = Settings.ReleaseFastPingOnExit;
        GameDirectoryBox.Text = Settings.GameDirectory;
        RecordingDirectoryBox.Text = Settings.RecordingDirectory;
        foreach (var show in _numbers) show();
        AutoStartToggle.IsChecked = AutoStart.IsEnabled;
        NotifyDropsToggle.IsChecked = Settings.NotifyDrops;
        LastErrorText.Text = Log.LastError is { } error ? $"마지막 오류 ({error.Time:M월 d일 HH:mm}): {error.Message}" : "켠 뒤로 기록된 오류가 없습니다.";
        LastErrorText.ToolTip = LastErrorText.Text;
        ShowUpdate();
        ShowCapacity();
    }

    private void ShowCapacity()
    {
        var gigabytes = (Settings.BitrateMbps * 1_000_000.0 / 8 + 192_000) * 60 * Settings.RingMinutes / (1L << 30);
        CapacityHint.Text = $"{Format(TimeSpan.FromMinutes(Settings.RingMinutes))} 보관에 약 {gigabytes:F0}GB";
        CapacityHint.ToolTip = "시간이나 용량 한도를 넘으면 오래된 것부터 지우고, 드라이브 여유 공간은 5GB 이상 남깁니다.";
        CapacityHint.SetResourceReference(TextBlock.ForegroundProperty, gigabytes > Settings.RingCapacityGb ? "WarningBrush" : "MutedBrush");
    }

    /// <summary>숫자 칸 하나. Enter를 누르거나 칸을 떠날 때 확인하고 저장한다.</summary>
    private void AddNumber(TextBox box, string name, int minimum, int maximum, Func<int> get, Action<int> set)
    {
        void Show() => box.Text = get().ToString();
        void Commit()
        {
            if (box.Text == get().ToString()) return;
            if (int.TryParse(box.Text, out var value) && value >= minimum && value <= maximum)
            {
                set(value);
                Settings.Save();
                _app.Recorder.Refresh();
                ShowCapacity();
                _report($"{name}: {value}{Ui.GetUnit(box)} (저장했습니다)");
            }
            else _report($"{name}: {minimum}~{maximum} 사이의 숫자를 넣어 주세요.");
            Show();
        }
        _numbers.Add(Show);
        box.MaxLength = 6;
        System.Windows.Automation.AutomationProperties.SetName(box, name);
        InputMethod.SetIsInputMethodEnabled(box, false);
        box.PreviewTextInput += (_, e) => e.Handled = !e.Text.All(char.IsAsciiDigit);
        box.LostKeyboardFocus += (_, _) => Commit();
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) Commit(); };
    }

    private void GameDirectory_Click(object sender, RoutedEventArgs e)
    {
        if (PickFolder(Settings.GameDirectory) is not { } folder) return;
        Settings.GameDirectory = folder;
        Settings.Save();
        ShowSettings();
    }

    private async void RecordingDirectory_Click(object sender, RoutedEventArgs e) => await Run(_report, async () =>
    {
        if (PickFolder(Settings.RecordingDirectory) is not { } folder) return;
        if (!_blackbox.PendingSave.IsCompleted) throw new InvalidOperationException("영상을 저장하는 중입니다. 끝난 뒤에 바꿔 주세요.");
        RecordingDirectoryButton.IsEnabled = false;
        try
        {
            Settings.RecordingDirectory = folder;
            Settings.Save();
            _blackbox.DetachRecorder();
            await _app.RestartRecorderAsync();
            _blackbox.AttachRecorder();
        }
        finally { RecordingDirectoryButton.IsEnabled = true; }
        ShowSettings();
        _report($"이제 {folder}에 녹화합니다. 전에 녹화한 파일은 이전 폴더에 그대로 있습니다.");
    });

    /// <returns>다른 폴더를 골랐으면 그 경로.</returns>
    private static string? PickFolder(string current)
    {
        var dialog = new OpenFolderDialog { InitialDirectory = current };
        return dialog.ShowDialog() == true && dialog.FolderName != current ? dialog.FolderName : null;
    }

    private void AutoStart_Click(object sender, RoutedEventArgs e) => AutoStart.IsEnabled = AutoStartToggle.IsChecked == true;

    private void NotifyDrops_Click(object sender, RoutedEventArgs e)
    {
        Settings.NotifyDrops = NotifyDropsToggle.IsChecked == true;
        Settings.Save();
    }

    // ── 업데이트 ────────────────────────────────────

    private void ShowUpdate() => UpdateButton.Content = _app.NewRelease is { } release ? $"{release.Version} 업데이트" : "업데이트 확인";

    private async void Update_Click(object sender, RoutedEventArgs e) => await UpdateAsync(async () =>
    {
        if (_app.NewRelease is not { } release)
        {
            _report("새 버전을 확인하는 중…");
            _report(await _app.CheckForUpdateAsync() is { } found ? $"새 버전({found.Version})이 있습니다. 한 번 더 누르면 업데이트합니다." : "최신 버전입니다.");
            return false;
        }
        await _app.Updater.DownloadAsync(release, new Progress<double>(p => _report($"업데이트를 받는 중… {p:P0}")));
        return true;
    });

    private async void UpdateFromFile_Click(object sender, RoutedEventArgs e) => await UpdateAsync(async () =>
    {
        var dialog = new OpenFileDialog { Title = "업데이트할 MabiTool.zip 선택", Filter = "MabiTool 배포판|*.zip" };
        if (dialog.ShowDialog() != true) return false;
        _report("파일을 확인하는 중…");
        var version = await _app.Updater.PrepareAsync(dialog.FileName);
        return version >= Updater.Current || MessageBox.Show($"고른 파일은 지금({Updater.Current})보다 이전 버전({version})입니다. 바꿀까요?", "MabiTool",
            MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
    });

    /// <param name="prepare">교체할 준비가 끝나면 true.</param>
    private async Task UpdateAsync(Func<Task<bool>> prepare)
    {
        (UpdateButton.IsEnabled, UpdateFromFileButton.IsEnabled) = (false, false);
        await Run(_report, async () => { if (await prepare()) await _app.RestartForUpdateAsync(); });
        (UpdateButton.IsEnabled, UpdateFromFileButton.IsEnabled) = (true, true);
        ShowUpdate();
    }

    // ── 로그 ──────────────────────────────────────

    private async void SaveDiagnostics_Click(object sender, RoutedEventArgs e) => await Run(_report, async () =>
    {
        var dialog = new SaveFileDialog
        {
            FileName = $"MabiTool-진단-{DateTime.Now:yyyyMMdd-HHmmss}.zip", Filter = "zip 파일|*.zip",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        };
        if (dialog.ShowDialog() != true) return;
        var state = _describeState();
        await Task.Run(() => Diagnostics.Save(dialog.FileName, Settings, state));
        _report($"진단 파일을 저장했습니다: {dialog.FileName}");
    });

    private void OpenLog_Click(object sender, RoutedEventArgs e) => Open(Log.FilePath);
    private void OpenLogFolder_Click(object sender, RoutedEventArgs e) => Open(Settings.DataDirectory);

    private static void Open(string path) =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
}
