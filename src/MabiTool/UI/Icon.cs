using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace MabiTool.UI;

/// <summary>Lucide 선 아이콘. 색은 주변 글자색을 따른다.</summary>
public sealed class Icon : FrameworkElement
{
    private static readonly Dictionary<string, Geometry> Cache = [];

    public static readonly DependencyProperty KindProperty =
        DependencyProperty.Register(nameof(Kind), typeof(string), typeof(Icon), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty IsFilledProperty =
        DependencyProperty.Register(nameof(IsFilled), typeof(bool), typeof(Icon), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ForegroundProperty =
        TextElement.ForegroundProperty.AddOwner(typeof(Icon), new FrameworkPropertyMetadata(Brushes.Black, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary><see cref="IconData"/>에 있는 이름.</summary>
    public string? Kind { get => (string?)GetValue(KindProperty); set => SetValue(KindProperty, value); }
    /// <summary>안쪽까지 칠할지.</summary>
    public bool IsFilled { get => (bool)GetValue(IsFilledProperty); set => SetValue(IsFilledProperty, value); }
    public Brush Foreground { get => (Brush)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    static Icon()
    {
        // 생성자에서 값을 넣으면 템플릿에서 정한 크기보다 우선하므로 기본값을 바꾼다.
        WidthProperty.OverrideMetadata(typeof(Icon), new FrameworkPropertyMetadata(18.0));
        HeightProperty.OverrideMetadata(typeof(Icon), new FrameworkPropertyMetadata(18.0));
        IsHitTestVisibleProperty.OverrideMetadata(typeof(Icon), new UIPropertyMetadata(false));
        VerticalAlignmentProperty.OverrideMetadata(typeof(Icon), new FrameworkPropertyMetadata(VerticalAlignment.Center));
    }

    protected override void OnRender(DrawingContext drawing)
    {
        if (Kind is not { Length: > 0 } kind) return;
        if (!Cache.TryGetValue(kind, out var geometry))
        {
            geometry = Geometry.Parse(IconData.Paths[kind]);
            geometry.Freeze();
            Cache[kind] = geometry;
        }
        var scale = Math.Min(ActualWidth, ActualHeight) / 24;
        // 크게 그릴 때 선까지 똑같이 굵어지면 둔해 보이므로 조금 가늘게 한다.
        var pen = new Pen(Foreground, scale > 1.4 ? 1.6 : 2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        drawing.PushTransform(new TranslateTransform((ActualWidth - 24 * scale) / 2, (ActualHeight - 24 * scale) / 2));
        drawing.PushTransform(new ScaleTransform(scale, scale));
        drawing.DrawGeometry(IsFilled ? Foreground : null, pen, geometry);
        drawing.Pop();
        drawing.Pop();
    }
}

/// <summary>스타일에서 쓰는 덧붙임 속성.</summary>
public static class Ui
{
    /// <summary>버튼 글자 앞에 붙일 아이콘 이름.</summary>
    public static readonly DependencyProperty IconProperty = DependencyProperty.RegisterAttached("Icon", typeof(string), typeof(Ui));
    public static string? GetIcon(DependencyObject o) => (string?)o.GetValue(IconProperty);
    public static void SetIcon(DependencyObject o, string? value) => o.SetValue(IconProperty, value);

    public static readonly DependencyProperty IconFilledProperty = DependencyProperty.RegisterAttached("IconFilled", typeof(bool), typeof(Ui));
    public static bool GetIconFilled(DependencyObject o) => (bool)o.GetValue(IconFilledProperty);
    public static void SetIconFilled(DependencyObject o, bool value) => o.SetValue(IconFilledProperty, value);

    /// <summary>입력 칸이 비었을 때 보일 안내.</summary>
    public static readonly DependencyProperty HintProperty = DependencyProperty.RegisterAttached("Hint", typeof(string), typeof(Ui));
    public static string? GetHint(DependencyObject o) => (string?)o.GetValue(HintProperty);
    public static void SetHint(DependencyObject o, string? value) => o.SetValue(HintProperty, value);

    /// <summary>입력 칸 오른쪽 끝에 붙는 단위.</summary>
    public static readonly DependencyProperty UnitProperty = DependencyProperty.RegisterAttached("Unit", typeof(string), typeof(Ui));
    public static string? GetUnit(DependencyObject o) => (string?)o.GetValue(UnitProperty);
    public static void SetUnit(DependencyObject o, string? value) => o.SetValue(UnitProperty, value);
}
