using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MabiTool.Core;
using MabiTool.Recording;

namespace MabiTool.UI.Pages;

public partial class BlackboxPage : Page
{
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromSeconds(1) };
    private App _app = null!;
    private Action<string> _report = null!;
    private DateTimeOffset? _lastPosition;
    private bool _active, _saving, _viewInitialized;

    private Settings Settings => _app.Settings;

    public BlackboxPage()
    {
        InitializeComponent();
        Player.Changed += UpdatePosition;
        Timeline.SeekRequested += time => Player.Seek(time);
        Timeline.SelectionChanged += UpdateSelection;
        _refresh.Tick += (_, _) => Refresh();
    }

    public void Initialize(App app, Action<string> report)
    {
        (_app, _report) = (app, report);
        AttachRecorder();
    }

    public override FeatureSummary Summary
    {
        get
        {
            var recorder = _app.Recorder;
            var (level, state) = recorder.State switch
            {
                RecorderState.Recording => (FeatureLevel.On, "녹화 중"),
                RecorderState.Waiting => (FeatureLevel.Attention, "대기 중"),
                RecorderState.Error => (FeatureLevel.Error, "오류"),
                _ => (FeatureLevel.Off, "꺼짐"),
            };
            return new FeatureSummary(level, state, recorder.State == RecorderState.Off ? KeptText : $"{recorder.Status}\n{KeptText}");
        }
    }

    public override (string Text, FeatureLevel? Level) Header
    {
        get
        {
            var recorder = _app.Recorder;
            var state = recorder.Current is { } c ? $"녹화 중 · {c.Resolution} · {c.Fps}fps · 드롭 {c.Dropped}"
                : recorder.State == RecorderState.Off ? "녹화 꺼짐" : recorder.Status;
            return ($"{state}   |   {KeptText}", Summary.Level);
        }
    }

    /// <summary>보관 중인 영상의 길이.</summary>
    public TimeSpan Kept => TimeSpan.FromTicks(_app.Recorder.Ring.VideoChunks().Sum(c => c.End - c.Start));

    public string KeptText => Kept is var kept && kept == TimeSpan.Zero ? "보관 중인 영상 없음"
        : $"보관 중: {Format(kept)} ({FormatSize(_app.Recorder.Ring.TotalBytes)})";

    public bool CanSave => !_saving && (_app.Recorder.IsRecording || _app.Recorder.Ring.VideoChunks().Length > 0);

    public override void Activate()
    {
        _active = true;
        Refresh();
        _refresh.Start();
    }

    public override void Deactivate()
    {
        _active = false;
        _refresh.Stop();
        _lastPosition = Player.Position;
        Player.Close(); // 보이지 않는 동안 녹화 파일을 잡고 있지 않는다.
    }

    /// <summary>저장 위치를 바꾸기 전에 파일을 놓는다.</summary>
    public void DetachRecorder() => Player.Ring = null;

    public void AttachRecorder()
    {
        Player.Ring = _app.Recorder.Ring;
        (_viewInitialized, _lastPosition) = (false, null);
        Timeline.SetSelection(null, null);
    }

    private void Refresh()
    {
        var chunks = _app.Recorder.Ring.VideoChunks();
        RecordButton.Content = Settings.RecordingEnabled ? "녹화 중지" : "녹화 시작"; // 대시보드에서도 바꿀 수 있다.
        Ui.SetIcon(RecordButton, Settings.RecordingEnabled ? "square" : "circle");
        EmptyText.Visibility = chunks.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Overlay.Visibility = chunks.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        QuickSaveButton.IsEnabled = CanSave;
        QuickSaveButton.Content = $"최근 {Settings.ClipSeconds}초 저장";
        Timeline.SetChunks(chunks);
        if (chunks.Length == 0) return;
        if (!_viewInitialized)
        {
            _viewInitialized = true;
            Timeline.ShowAll();
        }
        if (Player.Position is null && _active) Player.Seek(_lastPosition ?? chunks[^1].StartTime);
    }

    private void UpdatePosition()
    {
        Timeline.SetPlayhead(Player.Position);
        PlayButton.Content = Player.IsPlaying ? "일시정지" : "재생";
        Ui.SetIcon(PlayButton, Player.IsPlaying ? "pause" : "play");
        OverlayIcon.Kind = Player.IsPlaying ? "pause" : "play";
        // 재생하는 동안에는 마우스를 올렸을 때만 보인다.
        OverlayButton.Opacity = !Player.IsPlaying || PlayerArea.IsMouseOver ? 1 : 0;
        if (Player.Position is not { } p) return;
        var day = p.LocalDateTime.Date == DateTime.Today ? "" : $"{p.LocalDateTime:M월 d일} ";
        PositionText.Text = $"{day}{p.LocalDateTime:HH:mm:ss} ({Format(DateTimeOffset.Now - p)} 전)"
            + (_app.Recorder.Ring.VideoChunks().LastOrDefault() is { } last ? $" / {last.EndTime.LocalDateTime:HH:mm:ss}" : "");
    }

    private void UpdateSelection()
    {
        var (start, end) = (Timeline.SelectionStart, Timeline.SelectionEnd);
        SaveButton.IsEnabled = !_saving && start is not null && end is not null;
        SelectionText.Text = (start, end) switch
        {
            ({ } a, { } b) => $"{a.LocalDateTime:HH:mm:ss} ~ {b.LocalDateTime:HH:mm:ss}  ({Format(b - a)})",
            ({ } a, null) => $"{a.LocalDateTime:HH:mm:ss}부터 · 끝 지점을 정하세요",
            (null, { } b) => $"{b.LocalDateTime:HH:mm:ss}까지 · 시작 지점을 정하세요",
            _ => "저장할 구간을 선택한 후 [구간 저장]",
        };
    }

    private void Record_Click(object sender, RoutedEventArgs e)
    {
        SetRecording(!Settings.RecordingEnabled);
        Refresh();
    }

    public void SetRecording(bool enabled)
    {
        Settings.RecordingEnabled = enabled;
        Settings.Save();
        _app.Recorder.Refresh();
    }

    private void TogglePlay()
    {
        if (Player.IsPlaying) Player.Pause();
        else Player.Play();
    }

    private void Step(double seconds)
    {
        if (Player.Position is { } position) Player.Seek(position.AddSeconds(seconds));
    }

    private void MarkStart()
    {
        if (Player.Position is not { } p) return;
        Timeline.SetSelection(p, Timeline.SelectionEnd > p ? Timeline.SelectionEnd : null);
    }

    private void MarkEnd()
    {
        if (Player.Position is not { } p) return;
        Timeline.SetSelection(Timeline.SelectionStart < p ? Timeline.SelectionStart : null, p);
    }

    public override bool HandleKey(KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None) return false;
        // 한글 입력 상태에서는 글자 키가 IME로 가므로 원래 키를 본다.
        switch (e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key)
        {
            case Key.Space: TogglePlay(); break;
            case Key.Left: Step(-5); break;
            case Key.Right: Step(5); break;
            case Key.I: MarkStart(); break;
            case Key.O: MarkEnd(); break;
            default: return false;
        }
        return true;
    }

    private void Play_Click(object sender, RoutedEventArgs e) => TogglePlay();
    private void Step_Click(object sender, RoutedEventArgs e) => Step(double.Parse((string)((Button)sender).Tag));
    private void MarkStart_Click(object sender, RoutedEventArgs e) => MarkStart();
    private void MarkEnd_Click(object sender, RoutedEventArgs e) => MarkEnd();
    private void ClearSelection_Click(object sender, RoutedEventArgs e) => Timeline.SetSelection(null, null);

    private void Player_Click(object sender, MouseButtonEventArgs e) => TogglePlay();
    private void Player_SizeChanged(object sender, SizeChangedEventArgs e) => PlayerArea.Clip = new RectangleGeometry(new Rect(e.NewSize), 12, 12);
    private void Player_Hover(object sender, MouseEventArgs e) => UpdatePosition();

    private void View_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (ViewBox.SelectedItem is not ComboBoxItem item || Timeline is null || !_viewInitialized) return;
        var minutes = int.Parse((string)item.Tag);
        if (minutes == 0) Timeline.ShowAll();
        else Timeline.ShowSpan(TimeSpan.FromMinutes(minutes), Player.Position ?? DateTimeOffset.Now);
    }

    private void Speed_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (Player is not null && SpeedBox.SelectedItem is ComboBoxItem item) Player.Speed = double.Parse((string)item.Tag);
    }

    private async void Latest_Click(object sender, RoutedEventArgs e) => await Run(_report, async () =>
    {
        await _app.Recorder.FlushAsync();
        Refresh();
        if (_app.Recorder.Ring.VideoChunks().LastOrDefault() is { } last) Player.Seek(last.EndTime.AddSeconds(-5));
    });

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (Timeline.SelectionStart is { } start && Timeline.SelectionEnd is { } end) await SaveAsync(start, end);
    }

    private async void QuickSave_Click(object sender, RoutedEventArgs e) => await QuickSaveAsync();

    /// <returns>사용자에게 보여 줄 결과.</returns>
    public Task<string> QuickSaveAsync()
    {
        // 게임이 꺼져 있어도 마지막 녹화를 기준으로 저장할 수 있게 한다.
        var end = _app.Recorder.IsRecording ? DateTimeOffset.Now
            : _app.Recorder.Ring.VideoChunks().LastOrDefault()?.EndTime ?? DateTimeOffset.Now;
        return SaveAsync(end.AddSeconds(-Settings.ClipSeconds), end);
    }

    /// <summary>진행 중인 저장. 도중에 종료하면 파일이 깨지므로 기다릴 때 쓴다.</summary>
    public Task PendingSave { get; private set; } = Task.CompletedTask;

    private Task<string> SaveAsync(DateTimeOffset start, DateTimeOffset end)
    {
        if (_saving) return Task.FromResult("이미 저장하는 중입니다.");
        var save = SaveCoreAsync(start, end);
        PendingSave = save;
        return save;
    }

    private async Task<string> SaveCoreAsync(DateTimeOffset start, DateTimeOffset end)
    {
        _saving = true;
        UpdateSelection();
        QuickSaveButton.IsEnabled = false;
        var result = "";
        try
        {
            await Run(m => result = m, async () =>
            {
                var progress = new Progress<double>(p => { if (_saving) _report($"저장 중… {p:P0}"); });
                var files = await _app.Recorder.SaveAsync(start, end, progress);
                result = $"저장했습니다: {string.Join(", ", files.Select(Path.GetFileName))}";
                Notices.Add(FeatureLevel.On, $"클립 {result}");
            });
        }
        finally
        {
            _saving = false;
            UpdateSelection();
            QuickSaveButton.IsEnabled = CanSave;
        }
        _report(result);
        return result;
    }

    private void OpenClips_Click(object sender, RoutedEventArgs e) => OpenClips();

    public void OpenClips() =>
        Process.Start(new ProcessStartInfo(Directory.CreateDirectory(Settings.ClipDirectory).FullName) { UseShellExecute = true });
}
