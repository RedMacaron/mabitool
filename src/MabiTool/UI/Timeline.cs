using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using MabiTool.Recording;

namespace MabiTool.UI;

/// <summary>
/// 녹화된 시간대를 보여 주는 막대. 클릭·드래그로 이동, 휠로 확대, Shift+휠이나 오른쪽 드래그로 좌우 이동.
/// 선택 구간의 양 끝은 끌어서 조절할 수 있다.
/// </summary>
public sealed class Timeline : FrameworkElement
{
    private enum Drag { None, Seek, SelectionStart, SelectionEnd, Pan }

    private const double LabelHeight = 26, HandleWidth = 8, Radius = 9;
    private static readonly TimeSpan MinimumSpan = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan[] Steps =
    [
        TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30),
        TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(30),
        TimeSpan.FromHours(1), TimeSpan.FromHours(3), TimeSpan.FromHours(12), TimeSpan.FromDays(1), TimeSpan.FromDays(7),
    ];

    private static readonly Color Lilac = Color.FromRgb(0xB9, 0x8C, 0xE6), Rose = Color.FromRgb(0xFF, 0x9F, 0xB2);
    private static readonly Brush Selection = CreateSelection(), Handle = Frozen(Lilac);

    private (DateTimeOffset Start, DateTimeOffset End)[] _recorded = [];
    private Drag _drag;
    private double _panX;

    public DateTimeOffset ViewStart { get; private set; } = DateTimeOffset.Now.AddHours(-1);
    public DateTimeOffset ViewEnd { get; private set; } = DateTimeOffset.Now;
    public DateTimeOffset? Playhead { get; private set; }
    public DateTimeOffset? SelectionStart { get; private set; }
    public DateTimeOffset? SelectionEnd { get; private set; }

    public event Action<DateTimeOffset>? SeekRequested;
    public event Action? SelectionChanged;

    public Timeline()
    {
        Height = 70;
        Cursor = Cursors.Hand;
        Appearance.Changed += InvalidateVisual;
    }

    public void SetChunks(IReadOnlyList<RingChunk> chunks)
    {
        var merged = new List<(DateTimeOffset Start, DateTimeOffset End)>();
        foreach (var chunk in chunks)
        {
            if (merged.Count > 0 && chunk.StartTime - merged[^1].End < TimeSpan.FromMilliseconds(500))
                merged[^1] = (merged[^1].Start, chunk.EndTime);
            else merged.Add((chunk.StartTime, chunk.EndTime));
        }
        // 보기 영역이 최신 끝에 닿아 있었으면 새 녹화를 따라간다.
        var previousEnd = _recorded.Length > 0 ? _recorded[^1].End : (DateTimeOffset?)null;
        _recorded = [.. merged];
        if (previousEnd is { } old && merged.Count > 0 && merged[^1].End > old && old <= ViewEnd && _drag == Drag.None)
        {
            var shift = merged[^1].End - old;
            (ViewStart, ViewEnd) = (ViewStart + shift, ViewEnd + shift);
        }
        InvalidateVisual();
    }

    public void SetPlayhead(DateTimeOffset? time)
    {
        Playhead = time;
        // 재생하다 화면 밖으로 나가면 따라간다.
        if (time is { } t && _drag == Drag.None && (t < ViewStart || t > ViewEnd)) ShowSpan(ViewEnd - ViewStart, t);
        InvalidateVisual();
    }

    public void SetSelection(DateTimeOffset? start, DateTimeOffset? end)
    {
        (SelectionStart, SelectionEnd) = start > end ? (end, start) : (start, end);
        SelectionChanged?.Invoke();
        InvalidateVisual();
    }

    public void ShowAll()
    {
        if (_recorded.Length == 0) return;
        var margin = (_recorded[^1].End - _recorded[0].Start) * 0.01 + TimeSpan.FromSeconds(2);
        SetView(_recorded[0].Start - margin, _recorded[^1].End + margin);
    }

    public void ShowSpan(TimeSpan span, DateTimeOffset center) => SetView(center - span / 2, center + span / 2);

    private void SetView(DateTimeOffset start, DateTimeOffset end)
    {
        if (end - start < MinimumSpan)
        {
            var middle = start + (end - start) / 2;
            (start, end) = (middle - MinimumSpan / 2, middle + MinimumSpan / 2);
        }
        (ViewStart, ViewEnd) = (start, end);
        InvalidateVisual();
    }

    private double X(DateTimeOffset time) => (time - ViewStart) / (ViewEnd - ViewStart) * ActualWidth;
    private DateTimeOffset Time(double x) => ViewStart + (ViewEnd - ViewStart) * (x / Math.Max(1, ActualWidth));

    protected override void OnRender(DrawingContext drawing)
    {
        var bar = new Rect(0, LabelHeight, ActualWidth, Math.Max(0, ActualHeight - LabelHeight - 4));
        drawing.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        drawing.DrawRoundedRectangle(Themed("TileBrush"), new Pen(Themed("CardBorderBrush"), 1.2), bar, Radius, Radius);
        drawing.PushClip(new RectangleGeometry(bar, Radius, Radius));
        var recorded = Themed("AccentFaintBrush");

        foreach (var (start, end) in _recorded)
        {
            if (end < ViewStart || start > ViewEnd) continue;
            var left = X(start);
            drawing.DrawRectangle(recorded, null, new Rect(left, bar.Top, Math.Max(1, X(end) - left), bar.Height));
        }

        drawing.Pop();

        drawing.PushClip(new RectangleGeometry(new Rect(RenderSize)));
        if (SelectionStart is { } from && SelectionEnd is { } to)
            drawing.DrawRoundedRectangle(Selection, new Pen(Handle, 1.6), new Rect(X(from), bar.Top, Math.Max(1, X(to) - X(from)), bar.Height), Radius, Radius);
        DrawTicks(drawing, bar);
        if (SelectionStart is { } a) DrawHandle(drawing, bar, X(a));
        if (SelectionEnd is { } b) DrawHandle(drawing, bar, X(b));
        if (Playhead is { } head) drawing.DrawRoundedRectangle(Themed("PlayheadBrush"), null, new Rect(X(head) - 1.75, bar.Top - 5, 3.5, bar.Height + 9), 1.75, 1.75);
        drawing.Pop();
    }

    private static void DrawHandle(DrawingContext drawing, Rect bar, double x) =>
        drawing.DrawRoundedRectangle(Handle, null, new Rect(x - 2.5, bar.Top + bar.Height * 0.25, 5, bar.Height * 0.5), 2.5, 2.5);

    private void DrawTicks(DrawingContext drawing, Rect bar)
    {
        var span = ViewEnd - ViewStart;
        var step = Steps.FirstOrDefault(s => ActualWidth * (s / span) >= 100, Steps[^1]);
        var format = step < TimeSpan.FromMinutes(1) ? "HH:mm:ss" : step < TimeSpan.FromDays(1) ? "HH:mm" : "M/d";
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var label = Themed("MutedBrush");
        var line = Themed("FieldBorderBrush");
        var font = new Typeface(TextElement.GetFontFamily(this), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        var local = ViewStart.LocalDateTime;
        var first = local.Date + step * Math.Ceiling(local.TimeOfDay / step);
        // 글자 사이의 작은 눈금
        for (var time = first - step; time <= ViewEnd.LocalDateTime; time += step / 5)
            drawing.DrawRectangle(line, null, new Rect(X(new DateTimeOffset(time)), bar.Top + bar.Height * 0.36, 1.2, bar.Height * 0.28));
        for (var time = first; time <= ViewEnd.LocalDateTime; time += step)
        {
            var x = X(new DateTimeOffset(time));
            drawing.DrawRectangle(line, null, new Rect(x - 0.4, bar.Top + bar.Height * 0.24, 2, bar.Height * 0.52));
            // 날짜가 바뀌는 지점에는 날짜를 쓴다.
            var text = new FormattedText(time.ToString(time.TimeOfDay == TimeSpan.Zero ? "M/d" : format, CultureInfo.InvariantCulture),
                CultureInfo.CurrentCulture, FlowDirection.LeftToRight, font, 12.5, label, dpi);
            drawing.DrawText(text, new Point(Math.Clamp(x - text.Width / 2, 0, Math.Max(0, ActualWidth - text.Width)), 2));
        }
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        var x = e.GetPosition(this).X;
        if (e.ChangedButton == MouseButton.Left)
        {
            _drag = Near(SelectionStart, x) ? Drag.SelectionStart : Near(SelectionEnd, x) ? Drag.SelectionEnd : Drag.Seek;
            if (_drag == Drag.Seek) SeekRequested?.Invoke(Time(x));
        }
        else if (e.ChangedButton == MouseButton.Right) (_drag, _panX) = (Drag.Pan, x);
        else return;
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var x = e.GetPosition(this).X;
        switch (_drag)
        {
            case Drag.None:
                Cursor = Near(SelectionStart, x) || Near(SelectionEnd, x) ? Cursors.SizeWE : Cursors.Hand;
                break;
            case Drag.Seek:
                SeekRequested?.Invoke(Time(Math.Clamp(x, 0, ActualWidth)));
                break;
            case Drag.SelectionStart:
                var start = Time(Math.Clamp(x, 0, ActualWidth));
                if (SelectionEnd is null || start < SelectionEnd) MoveSelection(start, SelectionEnd, start);
                break;
            case Drag.SelectionEnd:
                var end = Time(Math.Clamp(x, 0, ActualWidth));
                if (SelectionStart is null || end > SelectionStart) MoveSelection(SelectionStart, end, end);
                break;
            case Drag.Pan:
                var shift = (ViewEnd - ViewStart) * ((_panX - x) / Math.Max(1, ActualWidth));
                _panX = x;
                SetView(ViewStart + shift, ViewEnd + shift);
                break;
        }
    }

    /// <summary>구간 끝을 끌 때 그 지점의 화면을 함께 보여 준다.</summary>
    private void MoveSelection(DateTimeOffset? start, DateTimeOffset? end, DateTimeOffset preview)
    {
        SetSelection(start, end);
        SeekRequested?.Invoke(preview);
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        _drag = Drag.None;
        ReleaseMouseCapture();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e) => _drag = Drag.None;

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        var span = ViewEnd - ViewStart;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            var shift = span * (e.Delta > 0 ? -0.15 : 0.15);
            SetView(ViewStart + shift, ViewEnd + shift);
        }
        else
        {
            var factor = e.Delta > 0 ? 0.75 : 1 / 0.75;
            if (span * factor > TimeSpan.FromDays(14)) return;
            var ratio = e.GetPosition(this).X / Math.Max(1, ActualWidth);
            var anchor = ViewStart + span * ratio;
            SetView(anchor - span * factor * ratio, anchor + span * factor * (1 - ratio));
        }
        e.Handled = true;
    }

    private bool Near(DateTimeOffset? time, double x) => time is { } t && Math.Abs(X(t) - x) <= HandleWidth;

    private Brush Themed(string key) => TryFindResource(key) as Brush ?? Brushes.Gray;

    /// <summary>양 끝은 보라, 가운데는 분홍인 반투명 구간 색.</summary>
    private static LinearGradientBrush CreateSelection()
    {
        static Color Clear(Color color) => Color.FromArgb(0x78, color.R, color.G, color.B);
        var brush = new LinearGradientBrush([new(Clear(Lilac), 0), new(Clear(Rose), 0.35), new(Clear(Rose), 0.65), new(Clear(Lilac), 1)], 0);
        brush.Freeze();
        return brush;
    }

    private static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
