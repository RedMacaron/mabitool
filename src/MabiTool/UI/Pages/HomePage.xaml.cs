using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using MabiTool.Core;
using MabiTool.Recording;

namespace MabiTool.UI.Pages;

/// <summary>기능별 상태를 한눈에 보여 주고 바로 켜고 끄는 첫 화면.</summary>
public partial class HomePage : Page
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly RingPreview _preview = new();
    private App _app = null!;
    private BlackboxPage _blackbox = null!;
    private DxvkPage _dxvk = null!;
    private NetworkPage _network = null!;
    private PriorityPage _priority = null!;
    private RingChunk? _previewed;
    private bool _loadingPreview;
    private double _kept; // 보관 시간이 찬 비율

    /// <summary>상세 화면을 열어 달라고 할 때.</summary>
    public event Action<Page>? Opened;

    public HomePage()
    {
        InitializeComponent();
        _timer.Tick += (_, _) => Refresh();
    }

    public void Initialize(App app, BlackboxPage blackbox, DxvkPage dxvk, NetworkPage network, PriorityPage priority)
    {
        (_app, _blackbox, _dxvk, _network, _priority) = (app, blackbox, dxvk, network, priority);

        DxvkCard.Switched += on => { _dxvk.SetAutoApply(on); Refresh(); };
        DxvkCard.ActionRequested += () => Follow(_dxvk.UpdateOrCheckAsync());
        DxvkCard.DetailsRequested += () => Opened?.Invoke(_dxvk);
        NetworkCard.Switched += on => Follow(_network.SetAsync(on));
        NetworkCard.ActionRequested += () => Opened?.Invoke(_network);
        NetworkCard.DetailsRequested += () => Opened?.Invoke(_network);
        PriorityCard.Switched += on => { _priority.SetEnabled(on); Refresh(); };
        PriorityCard.ActionRequested += () => Opened?.Invoke(_priority);
        PriorityCard.DetailsRequested += () => Opened?.Invoke(_priority);
        NetworkCard.ShowAction("세부 설정");
        PriorityCard.ShowAction("대상 관리");
    }

    public override (string Text, FeatureLevel? Level) Header => (Description, Game.IsRunning ? FeatureLevel.On : FeatureLevel.Off);

    public override void Activate()
    {
        Refresh();
        _timer.Start();
    }

    public override void Deactivate() => _timer.Stop();

    /// <summary>시작한 직후와 끝난 뒤의 상태를 바로 보여 준다.</summary>
    private async void Follow(Task action)
    {
        Refresh();
        await action;
        Refresh();
    }

    private void Refresh()
    {
        RefreshRecorder();
        DxvkCard.Show(_dxvk.Summary, _app.Settings.DxvkAutoApply, true, _app.Settings.DxvkAutoApply ? "자동 업데이트 켜짐" : "자동 업데이트 꺼짐");
        DxvkCard.ShowAction(_dxvk.IsBusy ? "잠시만요…" : _dxvk.IsUpdateAvailable ? "최신으로 업데이트" : "새 버전 확인", _dxvk.IsUpdateAvailable, !_dxvk.IsBusy);
        NetworkCard.Show(_network.Summary, _network.IsOn, _network.CanChange, "FastPing");
        PriorityCard.Show(_priority.Summary, _app.Settings.PriorityEnabled, true, "마비노기 먼저 처리");
    }

    // ── 블랙박스 ──────────────────────────────────

    private void RefreshRecorder()
    {
        var (recorder, settings) = (_app.Recorder, _app.Settings);
        var summary = _blackbox.Summary;
        StateBadge.Show(summary.Level == FeatureLevel.On ? FeatureLevel.Error : summary.Level, summary.State); // 녹화 중은 빨간 점이 익숙하다.
        RecordingDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, recorder.IsRecording ? "DangerBrush" : "MutedBrush");

        RecordButton.Content = settings.RecordingEnabled ? "녹화 중지" : "녹화 시작";
        Ui.SetIcon(RecordButton, settings.RecordingEnabled ? "square" : "circle");
        Ui.SetIconFilled(RecordButton, true);
        SaveButton.IsEnabled = _blackbox.CanSave;
        SaveButton.ToolTip = $"최근 {settings.ClipSeconds}초 저장 (Ctrl+Shift+F10)";

        var chips = recorder.Current is { } current
            ? new[] { current.Resolution, $"{current.Fps}fps", $"드롭 {current.Dropped}" }
            : recorder.State == RecorderState.Off ? [] : [recorder.Status];
        ShowChips([.. chips, _blackbox.KeptText]);

        var kept = _blackbox.Kept;
        KeptText.Text = kept.TotalHours >= 1 ? $"{(int)kept.TotalHours}:{kept:mm\\:ss}" : kept.ToString("mm\\:ss");
        _kept = Math.Clamp(kept / TimeSpan.FromMinutes(settings.RingMinutes), 0, 1);
        KeptBar.ToolTip = $"최대 {Format(TimeSpan.FromMinutes(settings.RingMinutes))} 가운데 {_kept:P0}";
        PlaceKept();
        RefreshPreview();
    }

    private void ShowChips(string[] texts)
    {
        if (Chips.Children.Count != texts.Length)
        {
            Chips.Children.Clear();
            foreach (var _ in texts)
            {
                var chip = new Border { Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(0, 0, 9, 9), CornerRadius = new CornerRadius(9), Child = new TextBlock { FontSize = 14 } };
                chip.SetResourceReference(StyleProperty, "Tile");
                Chips.Children.Add(chip);
            }
        }
        for (var i = 0; i < texts.Length; i++) ((TextBlock)((Border)Chips.Children[i]).Child).Text = texts[i];
    }

    private void KeptBar_SizeChanged(object sender, SizeChangedEventArgs e) => PlaceKept();

    private void PlaceKept()
    {
        KeptFill.Width = KeptBar.ActualWidth * _kept;
        KeptKnob.Margin = new Thickness((KeptBar.ActualWidth - KeptKnob.Width) * _kept, 0, 0, 0);
    }

    /// <summary>새 조각이 완성됐을 때만 작은 화면과 파형을 다시 읽는다.</summary>
    private async void RefreshPreview()
    {
        var ring = _app.Recorder.Ring;
        var last = ring.VideoChunks().LastOrDefault();
        EmptyText.Visibility = last is null ? Visibility.Visible : Visibility.Collapsed;
        if (last == _previewed || _loadingPreview) return;
        (_previewed, _loadingPreview) = (last, true);
        try
        {
            if (last is null)
            {
                (Thumbnail.ImageSource, NoThumbnail.Visibility) = (null, Visibility.Visible);
                Sound.Show([]);
                return;
            }
            var (levels, image) = await Task.Run(() => (_preview.Levels(ring), RingPreview.Thumbnail(last, 288)));
            Sound.Show(levels);
            if (image is null) return;
            RenderOptions.SetBitmapScalingMode(Thumbnail, BitmapScalingMode.HighQuality);
            (Thumbnail.ImageSource, NoThumbnail.Visibility) = (image, Visibility.Collapsed);
        }
        catch (Exception e)
        {
            // 읽는 사이 오래된 조각이 지워질 수 있다. 다음 조각에서 다시 시도한다.
            Log.Warn($"대시보드 미리보기: {e.Message}");
        }
        finally { _loadingPreview = false; }
    }

    private void Record_Click(object sender, RoutedEventArgs e)
    {
        _blackbox.SetRecording(!_app.Settings.RecordingEnabled);
        Refresh();
    }

    private void Save_Click(object sender, RoutedEventArgs e) => Follow(_blackbox.QuickSaveAsync());
    private void Clips_Click(object sender, RoutedEventArgs e) => _blackbox.OpenClips();
    private void Details_Click(object sender, RoutedEventArgs e) => Opened?.Invoke(_blackbox);
}
