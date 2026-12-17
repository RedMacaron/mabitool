using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using MabiTool.Core;
using MabiTool.Priority;

namespace MabiTool.UI.Pages;

/// <summary>표의 한 줄. 이름은 바뀌지 않고 나머지는 1초마다 갱신한다.</summary>
public sealed class ProgramRow(string name) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public string Name { get; } = name;
    public ImageSource? Picture { get; private set; }
    public bool Included { get; private set; }
    /// <summary>상태를 나타내는 아이콘 이름.</summary>
    public string? StatusIcon { get; private set; }
    public string Status { get; private set; } = "";
    public string Action { get; private set; } = "";

    public void Update(PriorityProgram program, PriorityState state, ImageSource? picture)
    {
        var (icon, status, action) = program switch
        {
            { Excluded: true } => ("star", program.Total == 0 ? "제외됨 (꺼져 있음)" : "제외됨", "우선순위 유지 (제외)"),
            { Lowered: > 0 } => ("arrow-down", "낮춤", "우선순위 낮춤"),
            _ when state == PriorityState.Active => ("lock", "바꿀 수 없음", "시스템 기본값"),
            _ => ("circle", "대기", state == PriorityState.Waiting ? "게임을 켜면 낮춤" : "켜면 낮춤"),
        };
        var after = (picture ?? Picture, !program.Excluded, icon, status, action);
        if (after == (Picture, Included, StatusIcon, Status, Action)) return;
        (Picture, Included, StatusIcon, Status, Action) = after;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }
}

public partial class PriorityPage : Page
{
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly ObservableCollection<ProgramRow> _rows = [];
    private readonly Dictionary<string, ProgramRow> _known = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ImageSource?> _pictures = new(StringComparer.OrdinalIgnoreCase);
    private Settings _settings = null!;
    private PriorityService _service = null!;
    private Action<string> _report = null!;
    private IReadOnlyList<PriorityProgram> _programs = [];
    private bool _loading;

    public PriorityPage()
    {
        InitializeComponent();
        ProgramList.ItemsSource = _rows;
        _refresh.Tick += async (_, _) => await RefreshAsync();
        ShowPrograms();
    }

    public void Initialize(Settings settings, PriorityService service, Action<string> report) => (_settings, _service, _report) = (settings, service, report);

    public override FeatureSummary Summary => _service.State switch
    {
        PriorityState.Active => new FeatureSummary(FeatureLevel.On, "적용 중", $"{_service.LoweredPrograms}개 프로그램 우선순위 낮춤\nCPU가 바쁠 때 마비노기를 먼저 처리"),
        PriorityState.Waiting => new FeatureSummary(FeatureLevel.Attention, "대기 중", "마비노기 실행 대기 중\n게임을 켜면 자동으로 적용합니다."),
        _ => new FeatureSummary(FeatureLevel.Off, "꺼짐", "다른 프로그램을 그대로 둡니다."),
    };

    public override async void Activate()
    {
        _refresh.Start();
        await RefreshAsync();
    }

    public override void Deactivate() => _refresh.Stop();

    public void SetEnabled(bool enabled)
    {
        _settings.PriorityEnabled = enabled;
        _settings.Save();
        _service.Refresh();
    }

    private async Task RefreshAsync()
    {
        EnabledToggle.IsChecked = _settings.PriorityEnabled;
        StateBadge.Show(Summary.Level, _service.State switch
        {
            PriorityState.Active => $"적용 중 · {_service.LoweredPrograms}개 프로그램의 우선순위를 낮췄습니다.",
            PriorityState.Waiting => "대기 중 · 마비노기를 켜면 자동으로 적용합니다.",
            _ => "꺼짐 · 다른 프로그램의 우선순위를 그대로 둡니다.",
        });
        if (_loading) return;
        _loading = true;
        try
        {
            var known = _pictures.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var (programs, pictures) = await Task.Run(() =>
            {
                var programs = _service.ListPrograms();
                return (programs, programs.Select(p => p.Path).OfType<string>().Where(p => !known.Contains(p)).Select(p => (p, LoadPicture(p))).ToArray());
            });
            foreach (var (path, picture) in pictures) _pictures[path] = picture;
            _programs = programs;
            ShowPrograms();
        }
        catch (Exception e)
        {
            Log.Error("우선순위 목록", e);
            StateBadge.Show(FeatureLevel.Error, e.Message);
        }
        finally { _loading = false; }
    }

    /// <summary>탭과 검색에 맞는 줄만, 이미 있는 줄은 그대로 두고 맞춘다. 고른 줄과 스크롤 위치가 유지된다.</summary>
    private void ShowPrograms()
    {
        AllTab.Content = $"전체 ({_programs.Count})";
        LoweredTab.Content = $"우선순위 낮춤 ({_programs.Count(p => p.Lowered > 0)})";
        ExcludedTab.Content = $"제외 ({_programs.Count(p => p.Excluded)})";

        var search = SearchBox.Text.Trim();
        var shown = _programs
            .Where(p => LoweredTab.IsChecked == true ? p.Lowered > 0 : ExcludedTab.IsChecked != true || p.Excluded)
            .Where(p => p.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase)).ToArray();
        for (var i = 0; i < shown.Length; i++)
        {
            var program = shown[i];
            if (!_known.TryGetValue(program.Name, out var row)) _known[program.Name] = row = new ProgramRow(program.Name);
            row.Update(program, _service.State, program.Path is null ? null : _pictures.GetValueOrDefault(program.Path));
            var at = _rows.IndexOf(row);
            if (at < 0) _rows.Insert(i, row);
            else if (at != i) _rows.Move(at, i);
        }
        while (_rows.Count > shown.Length) _rows.RemoveAt(shown.Length);
        EmptyText.Visibility = shown.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ExcludeButton.IsEnabled = ProgramList.SelectedItems.Count > 0;
    }

    private static ImageSource? LoadPicture(string path)
    {
        try
        {
            using var icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
            if (icon is null) return null;
            var image = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        catch (Exception e) when (e is System.IO.IOException or ArgumentException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return null; // 그림이 없어도 목록은 보여 준다.
        }
    }

    private async Task SetExcludedAsync(bool excluded, params string[] names)
    {
        _service.SetExcluded(excluded, names);
        await RefreshAsync();
    }

    private async void Enabled_Click(object sender, RoutedEventArgs e)
    {
        SetEnabled(EnabledToggle.IsChecked == true);
        await RefreshAsync();
    }

    private async void Program_Click(object sender, RoutedEventArgs e)
    {
        var box = (CheckBox)sender;
        var row = (ProgramRow)box.DataContext;
        await SetExcludedAsync(row.Included, row.Name);
    }

    private async void IncludeAll_Click(object sender, RoutedEventArgs e)
    {
        var names = _rows.Where(r => !r.Included).Select(r => r.Name).ToArray();
        if (names.Length == 0) return;
        await SetExcludedAsync(false, names);
        _report($"{names.Length}개를 다시 낮춥니다: {string.Join(", ", names)}");
    }

    private async void Exclude_Click(object sender, RoutedEventArgs e)
    {
        var names = ProgramList.SelectedItems.Cast<ProgramRow>().Where(r => r.Included).Select(r => r.Name).ToArray();
        ProgramList.UnselectAll();
        if (names.Length == 0) return;
        await SetExcludedAsync(true, names);
        _report($"{names.Length}개를 제외했습니다: {string.Join(", ", names)}");
    }

    private void Selection_Changed(object sender, SelectionChangedEventArgs e) => ExcludeButton.IsEnabled = ProgramList.SelectedItems.Count > 0;
    private void Filter_Changed(object sender, RoutedEventArgs e) { if (IsInitialized) ShowPrograms(); }
    private void Search_Changed(object sender, TextChangedEventArgs e) { if (IsInitialized) ShowPrograms(); }
    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();
}
