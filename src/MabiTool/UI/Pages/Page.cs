using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MabiTool.Core;

namespace MabiTool.UI.Pages;

public class Page : UserControl
{
    public string Title { get; set; } = "";

    /// <summary>제목 앞에 붙일 아이콘.</summary>
    public string? IconKind { get; set; }

    /// <summary>제목 아래의 한 줄 설명.</summary>
    public string Description { get; set; } = "";

    /// <summary>제목 아래에 보일 글과, 상태라면 그 단계. 1초마다 불리므로 가벼워야 한다.</summary>
    public virtual (string Text, FeatureLevel? Level) Header => (Description, null);

    /// <summary>위쪽 오른편에 넣을 버튼.</summary>
    public UIElement? HeaderActions { get; set; }

    /// <summary>현재 상태. 1초마다 불리므로 가벼워야 한다. Detail의 둘째 줄부터는 보조 설명이다.</summary>
    public virtual FeatureSummary Summary => new(FeatureLevel.Off, "", "");

    /// <summary>화면에 보이기 시작할 때.</summary>
    public virtual void Activate() { }

    /// <summary>다른 화면으로 가거나 창이 숨을 때.</summary>
    public virtual void Deactivate() { }

    /// <returns>처리했으면 true.</returns>
    public virtual bool HandleKey(KeyEventArgs e) => false;

    protected static async Task Run(Action<string> report, Func<Task> action)
    {
        try { await action(); }
        catch (Exception e)
        {
            // 잘못된 입력이나 "게임을 끄세요" 같은 안내는 오류로 세지 않는다.
            if (e is InvalidOperationException) Log.Warn(e.ToString());
            else Log.Error("화면 작업", e);
            report($"⚠ {e.Message}");
        }
    }

    protected static string FormatSize(long bytes) => bytes >= 100L << 20 ? $"{bytes / (double)(1L << 30):F1}GB" : $"{bytes >> 20}MB";

    internal static string Format(TimeSpan span) => span.TotalHours >= 1
        ? span.Minutes == 0 ? $"{(int)span.TotalHours}시간" : $"{(int)span.TotalHours}시간 {span.Minutes}분"
        : span.TotalMinutes >= 1 ? $"{span.Minutes}분 {span.Seconds}초" : $"{Math.Max(0, span.Seconds)}초";
}
