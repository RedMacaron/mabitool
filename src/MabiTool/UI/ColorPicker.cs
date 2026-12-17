using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace MabiTool.UI;

/// <summary>채도·명도 사각형과 색상 띠에서 끌어서 색을 고르는 팔레트.</summary>
internal sealed class ColorPicker : StackPanel
{
    private const double SquareWidth = 267, SquareHeight = 160, StripHeight = 18, ThumbSize = 16;

    private readonly Border _square;
    private readonly Ellipse _squareThumb, _hueThumb;
    private double _hue, _saturation, _value; // 0~360, 0~1, 0~1
    private Color _color;

    /// <summary>끄는 동안 계속 일어난다.</summary>
    public event Action<Color>? Picking;
    /// <summary>마우스를 놓거나 준비된 색을 눌렀을 때.</summary>
    public event Action? Picked;

    public ColorPicker(IEnumerable<Color> presets)
    {
        Width = SquareWidth;
        _squareThumb = CreateThumb();
        _hueThumb = CreateThumb();
        _square = new Border { CornerRadius = new CornerRadius(6) };
        Children.Add(CreateArea(SquareHeight, _squareThumb, p => (_saturation, _value) = (p.X, 1 - p.Y),
            _square,
            new Border { CornerRadius = new CornerRadius(6), Background = new LinearGradientBrush(Colors.White, Color.FromArgb(0, 255, 255, 255), 0) },
            new Border { CornerRadius = new CornerRadius(6), Background = new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Colors.Black, 90) }));

        var rainbow = new GradientStopCollection(Enumerable.Range(0, 7).Select(i => new GradientStop(FromHsv(i * 60 % 360, 1, 1), i / 6.0)));
        var strip = CreateArea(StripHeight, _hueThumb, p => _hue = Math.Min(p.X * 360, 359.9),
            new Border { CornerRadius = new CornerRadius(StripHeight / 2), Background = new LinearGradientBrush(rainbow, 0) });
        strip.Margin = new Thickness(0, 12, 0, 0);
        Children.Add(strip);

        var swatches = new WrapPanel { Margin = new Thickness(0, 12, -6, -6) };
        foreach (var preset in presets) swatches.Children.Add(CreateSwatch(preset));
        if (swatches.Children.Count > 0) Children.Add(swatches);
        Place();
    }

    public Color Color
    {
        get => _color;
        set
        {
            if (value == _color) return; // 회색에서는 색상 값을 알 수 없으므로, 같은 색이면 고르던 위치를 유지한다.
            _color = value;
            (_hue, _saturation, _value) = ToHsv(value, _hue);
            Place();
        }
    }

    /// <param name="move">사각형 안의 위치(0~1)를 받아 값을 바꾼다.</param>
    private Grid CreateArea(double height, Ellipse thumb, Action<Point> move, params UIElement[] layers)
    {
        var canvas = new Canvas { Children = { thumb } };
        var area = new Grid { Height = height, Width = SquareWidth, Cursor = Cursors.Cross, Background = Brushes.Transparent };
        foreach (var layer in layers) area.Children.Add(layer);
        area.Children.Add(canvas);

        void Move(MouseEventArgs e)
        {
            var point = e.GetPosition(area);
            Pick(new Point(Math.Clamp(point.X / SquareWidth, 0, 1), Math.Clamp(point.Y / height, 0, 1)), move);
        }
        area.MouseLeftButtonDown += (_, e) =>
        {
            area.CaptureMouse();
            Move(e);
            e.Handled = true;
        };
        area.MouseMove += (_, e) => { if (area.IsMouseCaptured) Move(e); };
        area.MouseLeftButtonUp += (_, e) =>
        {
            if (!area.IsMouseCaptured) return;
            area.ReleaseMouseCapture();
            Picked?.Invoke();
            e.Handled = true;
        };
        return area;
    }

    private void Pick(Point position, Action<Point> move)
    {
        move(position);
        _color = FromHsv(_hue, _saturation, _value);
        Place();
        Picking?.Invoke(_color);
    }

    private Button CreateSwatch(Color color)
    {
        var button = new Button { Style = (Style)Application.Current.FindResource("Swatch"), Background = new SolidColorBrush(color), Margin = new Thickness(0, 0, 6, 6) };
        System.Windows.Automation.AutomationProperties.SetName(button, Appearance.ToText(color));
        button.ToolTip = Appearance.ToText(color);
        button.Click += (_, _) =>
        {
            Color = color;
            Picking?.Invoke(color);
            Picked?.Invoke();
        };
        return button;
    }

    private static Ellipse CreateThumb() => new()
    {
        Width = ThumbSize, Height = ThumbSize, Stroke = Brushes.White, StrokeThickness = 2.5, IsHitTestVisible = false,
        Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 4, ShadowDepth = 0, Opacity = 0.7 },
    };

    private void Place()
    {
        _square.Background = _hueThumb.Fill = new SolidColorBrush(FromHsv(_hue, 1, 1));
        _squareThumb.Fill = new SolidColorBrush(_color);
        Canvas.SetLeft(_squareThumb, _saturation * SquareWidth - ThumbSize / 2);
        Canvas.SetTop(_squareThumb, (1 - _value) * SquareHeight - ThumbSize / 2);
        Canvas.SetLeft(_hueThumb, _hue / 360 * SquareWidth - ThumbSize / 2);
        Canvas.SetTop(_hueThumb, (StripHeight - ThumbSize) / 2);
    }

    internal static Color FromHsv(double hue, double saturation, double value)
    {
        byte Channel(double offset)
        {
            var k = (offset + hue / 60) % 6;
            return (byte)Math.Round(255 * (value - value * saturation * Math.Clamp(Math.Min(k, 4 - k), 0, 1)));
        }
        return Color.FromRgb(Channel(5), Channel(3), Channel(1));
    }

    /// <param name="fallbackHue">무채색일 때 쓸 색상.</param>
    internal static (double Hue, double Saturation, double Value) ToHsv(Color color, double fallbackHue)
    {
        double r = color.R / 255.0, g = color.G / 255.0, b = color.B / 255.0;
        var max = Math.Max(r, Math.Max(g, b));
        var range = max - Math.Min(r, Math.Min(g, b));
        if (range == 0) return (fallbackHue, 0, max);
        var hue = max == r ? (g - b) / range : max == g ? (b - r) / range + 2 : (r - g) / range + 4;
        return ((hue * 60 + 360) % 360, range / max, max);
    }
}
