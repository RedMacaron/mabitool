using System.Windows;
using System.Windows.Controls;

namespace MabiTool.UI;

public enum FeatureLevel
{
    /// <summary>꺼져 있음</summary>
    Off,
    /// <summary>켜져 있고 정상</summary>
    On,
    /// <summary>켜져 있지만 대기 중이거나 확인이 필요함</summary>
    Attention,
    Error,
}

/// <param name="State">짧은 상태.</param>
/// <param name="Detail">보조 설명.</param>
public sealed record FeatureSummary(FeatureLevel Level, string State, string Detail);

/// <summary>색 점과 짧은 글로 상태를 보여 주는 알약 모양 표시.</summary>
public sealed class StatusBadge : Control
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(StatusBadge), new PropertyMetadata(""));
    public static readonly DependencyProperty LevelProperty = DependencyProperty.Register(nameof(Level), typeof(FeatureLevel), typeof(StatusBadge), new PropertyMetadata(FeatureLevel.Off));
    public static readonly DependencyProperty IsPlainProperty = DependencyProperty.Register(nameof(IsPlain), typeof(bool), typeof(StatusBadge), new PropertyMetadata(false));

    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public FeatureLevel Level { get => (FeatureLevel)GetValue(LevelProperty); set => SetValue(LevelProperty, value); }
    /// <summary>바탕 없이 점과 글자만 보일지.</summary>
    public bool IsPlain { get => (bool)GetValue(IsPlainProperty); set => SetValue(IsPlainProperty, value); }

    public void Show(FeatureLevel level, string text) => (Level, Text) = (level, text);
}
