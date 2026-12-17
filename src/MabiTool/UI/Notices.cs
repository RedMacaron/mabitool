using System.Collections.ObjectModel;
using System.Windows;

namespace MabiTool.UI;

public sealed record Notice(DateTime Time, FeatureLevel Level, string Text)
{
    public string TimeText => Time.ToString("HH:mm");
}

/// <summary>종 버튼에 쌓이는 최근 소식. 도구를 켜 둔 동안만 유지한다.</summary>
internal static class Notices
{
    private const int Capacity = 30;

    public static ObservableCollection<Notice> Items { get; } = [];

    /// <summary>어느 스레드에서나 부를 수 있다.</summary>
    public static void Add(FeatureLevel level, string text) => Application.Current.Dispatcher.BeginInvoke(() =>
    {
        Items.Insert(0, new Notice(DateTime.Now, level, text));
        if (Items.Count > Capacity) Items.RemoveAt(Capacity);
    });
}
