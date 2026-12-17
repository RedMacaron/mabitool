using System.Net.NetworkInformation;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Threading;
using MabiTool.Core;
using MabiTool.Network;

namespace MabiTool.UI.Pages;

public partial class NetworkPage : Page
{
    private readonly DispatcherTimer _pingTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly PingMonitor _ping = new();
    private FastPingStatus? _status;
    private Action<string> _report = null!;
    private string _pingedTarget = "";
    private bool _changing, _pinging;

    public NetworkPage()
    {
        InitializeComponent();
        _pingTimer.Tick += async (_, _) => await PingAsync();
    }

    public void Initialize(Action<string> report)
    {
        _report = report;
        Refresh();
        NetworkChange.NetworkAddressChanged += (_, _) => Dispatcher.BeginInvoke(Refresh);
    }

    public bool IsOn => _status is { IsApplied: true };
    public bool CanChange => _status is not null && !_changing;

    public override FeatureSummary Summary =>
        _changing ? new FeatureSummary(FeatureLevel.Attention, "변경 중", "인터넷이 잠시 끊깁니다.")
        : _status is null ? new FeatureSummary(FeatureLevel.Error, "연결 없음", "인터넷에 연결된 어댑터가 없습니다.")
        : new FeatureSummary(IsOn ? FeatureLevel.On : FeatureLevel.Off, IsOn ? "켜짐" : "꺼짐",
            $"{_status.Adapter}\nTcpAckFrequency={Short(_status.AckFrequency)} · TCPNoDelay={Short(_status.NoDelay)}");

    private static string Short(int? value) => value?.ToString() ?? "기본";

    public override async void Activate()
    {
        Refresh();
        _pingTimer.Start();
        await PingAsync();
    }

    public override void Deactivate() => _pingTimer.Stop();

    private void Refresh()
    {
        if (!_changing) _status = FastPing.GetStatus();
        var (level, text) = _changing ? (FeatureLevel.Attention, "변경 중… 인터넷이 잠시 끊깁니다")
            : _status is null ? (FeatureLevel.Error, "인터넷에 연결되어 있지 않음")
            : IsOn ? (FeatureLevel.On, "최적화 적용됨") : (FeatureLevel.Off, "적용되지 않음");
        StateBadge.Show(level, text);
        Toggle.IsChecked = IsOn;
        Toggle.IsEnabled = CanChange;
        AdapterTile.Content = _status?.Adapter ?? "없음";
        AckTile.Content = _status?.AckFrequency is { } ack ? $"{ack} ({(ack == 1 ? "지연 없이 즉시 응답" : "모아서 응답")})" : "Windows 기본값 (모아서 응답)";
        NoDelayTile.Content = _status?.NoDelay is { } delay ? $"{delay} ({(delay == 1 ? "패킷 즉시 전송" : "모아서 전송")})" : "Windows 기본값 (모아서 전송)";
        StateTile.Content = _changing ? "바꾸는 중" : IsOn ? "빠른 응답 유지 중" : "Windows 기본 동작";
        OnButton.IsEnabled = CanChange && !IsOn;
        OffButton.IsEnabled = CanChange && (_status!.AckFrequency is not null || _status.NoDelay is not null);
    }

    public async Task SetAsync(bool enable)
    {
        if (_changing) return;
        if (Game.IsRunning) // 관리자 권한 창까지 띄우고 나서 거절하지 않는다.
        {
            Refresh();
            _report("⚠ 적용하는 동안 인터넷이 잠시 끊깁니다. 게임을 종료한 뒤 시도해 주세요.");
            return;
        }
        _changing = true;
        Refresh();
        _report("패스트핑 설정을 바꾸는 중입니다. 인터넷이 잠시 끊깁니다.");
        var result = enable ? "패스트핑을 켰습니다." : "패스트핑을 껐습니다.";
        await Run(m => result = m, () => FastPing.SetAsync(enable));
        _changing = false;
        Refresh();
        _report(result);
    }

    // ── 핑 ──────────────────────────────────────

    private async Task PingAsync()
    {
        if (_pinging) return;
        _pinging = true;
        try
        {
            var sample = await _ping.MeasureAsync();
            if (sample.Target != _pingedTarget) Graph.Clear(); // 재는 곳이 바뀌면 이어 그리지 않는다.
            _pingedTarget = sample.Target;
            Graph.Add(sample.Milliseconds);
            PingValue.Text = sample.Milliseconds is { } value ? Math.Max(1, Math.Round(value)).ToString("F0") : "–";
            var (state, brush) = sample.Milliseconds switch
            {
                null => ("응답 없음", "DangerBrush"),
                < 30 => ("매우 양호", "SuccessBrush"),
                < 60 => ("양호", "SuccessBrush"),
                < 110 => ("보통", "WarningBrush"),
                _ => ("느림", "DangerBrush"),
            };
            PingState.Text = state;
            PingState.SetResourceReference(TextElement.ForegroundProperty, brush);
            PingText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, brush);
            PingTarget.Text = $"측정 대상: {sample.Target}";
            PingTarget.ToolTip = sample.Target.Contains("경로") ? "게임 서버가 핑에 답하지 않아, 서버로 가는 길에서 답하는 가장 먼 지점까지 잰 값입니다. 실제 게임 서버까지는 조금 더 걸립니다." : null;
        }
        finally { _pinging = false; }
    }

    private async void Toggle_Click(object sender, RoutedEventArgs e) => await SetAsync(Toggle.IsChecked == true);
    private async void On_Click(object sender, RoutedEventArgs e) => await SetAsync(true);
    private async void Off_Click(object sender, RoutedEventArgs e) => await SetAsync(false);
    private void Refresh_Click(object sender, RoutedEventArgs e) => Refresh();
}
