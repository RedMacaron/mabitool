using System.Windows;
using System.Windows.Media;

namespace MabiTool.UI;

/// <summary>소리 크기를 가운데 정렬한 막대로 그린다.</summary>
public sealed class Waveform : FrameworkElement
{
    private double[] _levels = [];

    public Waveform() => Appearance.Changed += InvalidateVisual;

    public void Show(double[] levels)
    {
        if (levels.AsSpan().SequenceEqual(_levels)) return;
        _levels = levels;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawing)
    {
        if (_levels.Length == 0 || TryFindResource("AccentLineBrush") is not Brush brush) return;
        var step = ActualWidth / _levels.Length;
        var width = Math.Min(3, step * 0.55);
        for (var i = 0; i < _levels.Length; i++)
        {
            var height = Math.Max(width, _levels[i] * ActualHeight);
            drawing.DrawRoundedRectangle(brush, null, new Rect(i * step + (step - width) / 2, (ActualHeight - height) / 2, width, height), width / 2, width / 2);
        }
    }
}

/// <summary>최근 핑을 선으로 그린다. 응답이 없던 곳은 끊어서 보여 준다.</summary>
public sealed class PingGraph : FrameworkElement
{
    private const int Capacity = 60;
    private const double Edge = 6;
    private readonly List<double?> _values = [];

    public PingGraph() => Appearance.Changed += InvalidateVisual;

    public void Add(double? value)
    {
        _values.Add(value);
        if (_values.Count > Capacity) _values.RemoveAt(0);
        InvalidateVisual();
    }

    public void Clear()
    {
        _values.Clear();
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawing)
    {
        if (TryFindResource("SuccessBrush") is not SolidColorBrush line || TryFindResource("LineBrush") is not Brush grid) return;
        var bottom = ActualHeight - 1;
        var dashed = new Pen(grid, 1) { DashStyle = new DashStyle([4, 4], 0) };
        for (var i = 1; i <= 5; i++) drawing.DrawLine(dashed, new Point(ActualWidth * i / 6, 0), new Point(ActualWidth * i / 6, bottom));
        drawing.DrawLine(new Pen(grid, 1.2), new Point(0, bottom), new Point(ActualWidth, bottom));

        // 1~2ms의 흔들림이 크게 튀어 보이지 않도록 세로 폭은 적어도 30ms로 잡는다.
        var top = Math.Max(30, _values.Max() * 1.25 ?? 30);
        Point At(int i) => new(
            (ActualWidth - Edge) * (Capacity - _values.Count + i) / (Capacity - 1),
            bottom - 2 - (bottom - Edge) * (_values[i]!.Value / top));

        var pen = new Pen(line, 2.4) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        var fill = new LinearGradientBrush(Color.FromArgb(70, line.Color.R, line.Color.G, line.Color.B), Color.FromArgb(0, line.Color.R, line.Color.G, line.Color.B), 90);
        for (var start = 0; start < _values.Count; start++)
        {
            if (_values[start] is null) continue;
            var end = start;
            while (end + 1 < _values.Count && _values[end + 1] is not null) end++;
            var points = Enumerable.Range(start, end - start + 1).Select(At).ToArray();
            var area = new StreamGeometry();
            using (var context = area.Open())
            {
                context.BeginFigure(new Point(points[0].X, bottom), true, true);
                context.PolyLineTo([.. points, new Point(points[^1].X, bottom)], false, false);
            }
            drawing.DrawGeometry(fill, null, area);
            var path = new StreamGeometry();
            using (var context = path.Open())
            {
                context.BeginFigure(points[0], false, false);
                context.PolyLineTo(points, true, true);
            }
            drawing.DrawGeometry(null, pen, path);
            start = end;
        }
        if (_values.Count > 0 && _values[^1] is not null) drawing.DrawEllipse(line, null, At(_values.Count - 1), 4, 4);
    }
}
