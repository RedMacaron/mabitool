using System.Windows;
using System.Windows.Threading;
using MabiTool.Core;
using MabiTool.Dxvk;

namespace MabiTool.UI.Pages;

public partial class DxvkPage : Page
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private Settings _settings = null!;
    private DxvkService _service = null!;
    private Action<string> _report = null!;
    private DxvkInstalled? _installed;
    private string? _latest;
    private string _result = "";

    public DxvkPage()
    {
        InitializeComponent();
        _timer.Tick += (_, _) => ShowState(); // 게임을 켜고 끄는 것에 맞춰 바뀐다.
    }

    public void Initialize(Settings settings, DxvkService service, Action<string> report)
    {
        (_settings, _service, _report) = (settings, service, report);
        _ = RefreshAsync(announce: true);
    }

    public bool IsBusy { get; private set; }
    public bool IsUpdateAvailable => _latest is not null && _installed?.Version != _latest;

    public override FeatureSummary Summary
    {
        get
        {
            if (_installed is null) return IsBusy
                ? new FeatureSummary(FeatureLevel.Off, "확인 중", "설치된 버전을 확인하고 있습니다.")
                : new FeatureSummary(FeatureLevel.Off, "설치 안 됨", "게임 폴더에 DXVK 파일이 없습니다.");

            var version = $"DXVK {_installed.Version}" + (_latest is null ? "" : IsUpdateAvailable ? $" → {_latest}" : " · 최신 버전");
            var used = _service.IsUsedByGame();
            if (IsUpdateAvailable) return new FeatureSummary(FeatureLevel.Attention, "업데이트 있음", $"{version}\n게임을 끄고 업데이트할 수 있습니다.");
            return used switch
            {
                true => new FeatureSummary(FeatureLevel.On, "사용 중", $"{version}\n게임이 Vulkan으로 실행 중입니다."),
                false => new FeatureSummary(FeatureLevel.Attention, "사용 안 함", $"{version}\n게임 옵션에서 Vulkan을 켜 주세요."),
                null => new FeatureSummary(FeatureLevel.On, "준비됨", $"{version}\n게임을 켜면 사용합니다."),
            };
        }
    }

    public override void Activate()
    {
        ShowState();
        _timer.Start();
    }

    public override void Deactivate() => _timer.Stop();

    public void SetAutoApply(bool enabled)
    {
        _settings.DxvkAutoApply = enabled;
        _settings.Save();
        ShowState();
    }

    /// <summary>새 버전이 있으면 적용하고, 없으면 다시 확인한다. 결과는 알림으로 보여 준다.</summary>
    public async Task UpdateOrCheckAsync()
    {
        if (IsBusy) return;
        if (IsUpdateAvailable && Versions.Items is [DxvkRelease latest, ..]) await ApplyAsync(latest);
        else
        {
            await RefreshAsync();
            _report(_result);
        }
    }

    private void ShowState()
    {
        AutoToggle.IsChecked = _settings.DxvkAutoApply;
        var summary = Summary;
        StateBadge.Show(summary.Level, summary.State);
        InstalledTile.Content = _installed is null ? "없음" : $"DXVK {_installed.Version}";
        LatestTile.Content = _latest is null ? "확인하지 못함" : $"DXVK {_latest}";
        UsageTile.Content = _service.IsUsedByGame() switch { true => "사용 중 (Vulkan)", false => "사용하지 않음", null => "게임이 꺼져 있음" };
        ResultTile.Content = _result.TrimStart('⚠', ' ');
        UpdateButton.IsEnabled = !IsBusy && IsUpdateAvailable;
        CheckButton.IsEnabled = !IsBusy;
        ApplyButton.IsEnabled = !IsBusy && Versions.SelectedItem is not null;
    }

    /// <summary>작업 하나를 끝까지 하고 결과를 화면에 남긴다.</summary>
    private async Task WorkAsync(string progress, Func<Task> work)
    {
        IsBusy = true;
        _result = progress;
        ShowState();
        await Run(m => _result = m, work);
        IsBusy = false;
        ShowState();
    }

    /// <param name="announce">새 버전이나 자동 적용을 소식에 남길지.</param>
    private Task RefreshAsync(bool announce = false) => WorkAsync("최신 버전 확인 중…", async () =>
    {
        _installed = await Task.Run(_service.GetInstalled);
        ShowState();

        var releases = await _service.GetReleasesAsync();
        if (releases.Count == 0) throw new InvalidOperationException("릴리스 목록이 비어 있습니다.");
        _latest = releases[0].Version;
        Versions.ItemsSource = releases;
        Versions.SelectedIndex = 0;

        if (!IsUpdateAvailable) _result = "최신 버전입니다.";
        else if (_settings.DxvkAutoApply && !Game.IsRunning) await InstallAsync(releases[0]);
        else
        {
            _result = _service.WasReplaced(_installed)
                ? $"게임 패치 등으로 파일이 바뀌었습니다. (전에 적용한 버전: {_settings.DxvkAppliedVersion})"
                : $"새 버전이 있습니다: {_latest}";
            if (announce) Notices.Add(FeatureLevel.Attention, $"DXVK {_result}");
        }
    });

    private async Task ApplyAsync(DxvkRelease release)
    {
        await WorkAsync($"{release.Version} 적용 중…", () => InstallAsync(release));
        _report(_result);
    }

    private async Task InstallAsync(DxvkRelease release)
    {
        _result = $"{release.Version} 적용 중…";
        ShowState();
        await _service.ApplyAsync(release);
        _installed = await Task.Run(_service.GetInstalled);
        _result = $"버전 {release.Version} 적용을 마쳤습니다.";
        Notices.Add(FeatureLevel.On, $"DXVK {_result}");
    }

    private async void Update_Click(object sender, RoutedEventArgs e) => await UpdateOrCheckAsync();
    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (Versions.SelectedItem is DxvkRelease release) await ApplyAsync(release);
    }

    private void Auto_Click(object sender, RoutedEventArgs e) => SetAutoApply(AutoToggle.IsChecked == true);
}
