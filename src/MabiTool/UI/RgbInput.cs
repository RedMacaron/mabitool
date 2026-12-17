using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace MabiTool.UI;

/// <summary>색을 R, G, B(0~255)나 16진수(#RRGGBB)로 입력하거나, 색 견본을 눌러 팔레트에서 고르는 칸. 값들은 서로 맞춰진다. 입력을 잠깐 멈추면 <see cref="ColorEntered"/>가 일어난다.</summary>
public sealed class RgbInput : StackPanel
{
    private readonly DispatcherTimer _delay = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private readonly TextBox[] _boxes;
    private readonly TextBox _hex;
    private readonly Button _preview;
    private Popup? _popup;
    private ColorPicker? _picker;
    private Color _color;
    private bool _updating;

    /// <summary>사용자가 새 색을 입력했을 때. <see cref="Color"/>를 코드로 바꿀 때는 일어나지 않는다.</summary>
    public event Action<Color>? ColorEntered;

    /// <summary>팔레트에 미리 준비해 둘 색(#RRGGBB)을 쉼표로 이은 것.</summary>
    public string Presets { get; set; } = "";

    public RgbInput()
    {
        Orientation = Orientation.Horizontal;
        _preview = new Button { Margin = new Thickness(0, 0, 10, 0), ToolTip = "눌러서 팔레트 열기", VerticalAlignment = VerticalAlignment.Center };
        _preview.SetResourceReference(StyleProperty, "Swatch");
        System.Windows.Automation.AutomationProperties.SetName(_preview, "팔레트 열기");
        _preview.Click += (_, _) => OpenPalette();
        Children.Add(_preview);
        _boxes = [AddBox("R", 46, 3, char.IsAsciiDigit), AddBox("G", 46, 3, char.IsAsciiDigit), AddBox("B", 46, 3, char.IsAsciiDigit)];
        _hex = AddBox("16진수", 84, 7, c => char.IsAsciiHexDigit(c) || c == '#');
        _delay.Tick += (_, _) => Commit();
        Show(Colors.Black);
    }

    public Color Color
    {
        get => _color;
        // 같은 색이면 그대로 두어 입력 중인 글자를 건드리지 않는다.
        set { if (value != _color) Show(value); }
    }

    private void OpenPalette()
    {
        if (_popup is null)
        {
            _picker = new ColorPicker(Presets.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(p => (Color)ColorConverter.ConvertFromString(p)));
            _picker.Picking += color =>
            {
                WriteRgb(color);
                WriteHex(color);
                _preview.Background = new SolidColorBrush(color);
                // 끄는 동안 매번 테마를 다시 그리면 느리므로, 멈추거나 놓았을 때 적용한다.
                _delay.Stop();
                _delay.Start();
            };
            _picker.Picked += Commit;
            var frame = new Border
            {
                Child = _picker, Padding = new Thickness(16), Margin = new Thickness(12), CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(1.2),
                Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 12, ShadowDepth = 2, Opacity = 0.3 },
            };
            frame.SetResourceReference(Border.BackgroundProperty, "CardBrush");
            frame.SetResourceReference(Border.BorderBrushProperty, "CardBorderBrush");
            _popup = new Popup
            {
                Child = frame, PlacementTarget = _preview, Placement = PlacementMode.Bottom, HorizontalOffset = -12, VerticalOffset = -6,
                StaysOpen = false, AllowsTransparency = true,
            };
            // 열린 상태에서 견본을 누르면 닫히기만 하고 다시 열리지 않게 한다.
            _popup.Opened += (_, _) => _preview.IsHitTestVisible = false;
            _popup.Closed += (_, _) =>
            {
                Commit();
                Dispatcher.BeginInvoke(() => _preview.IsHitTestVisible = true, DispatcherPriority.Background);
            };
        }
        _picker!.Color = ReadRgb() ?? _color;
        _popup.IsOpen = true;
    }

    /// <returns>열려 있던 팔레트를 닫았으면 true.</returns>
    public bool ClosePalette()
    {
        if (_popup is not { IsOpen: true }) return false;
        _popup.IsOpen = false;
        return true;
    }

    private TextBox AddBox(string name, double width, int maxLength, Func<char, bool> allowed)
    {
        // 16진수 칸은 #으로 시작해 이름표 없이도 알아볼 수 있다.
        var label = new TextBlock { Text = name == "16진수" ? "" : name, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, name == "16진수" ? 0 : 5, 0) };
        label.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        Children.Add(label);
        var box = new TextBox
        {
            Width = width, Height = 34, Padding = new Thickness(0), MaxLength = maxLength, Margin = new Thickness(0, 0, name == "16진수" ? 0 : 9, 0),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        System.Windows.Automation.AutomationProperties.SetName(box, name);
        if (name == "16진수") box.ToolTip = "16진수 색 코드 (#RRGGBB)";
        InputMethod.SetIsInputMethodEnabled(box, false);
        box.PreviewTextInput += (_, e) => e.Handled = !e.Text.All(allowed);
        box.GotKeyboardFocus += (_, _) => box.SelectAll();
        box.LostKeyboardFocus += (_, _) => { Commit(); Show(_color); }; // 비었거나 255를 넘은 칸을 바로잡는다.
        box.TextChanged += (_, _) =>
        {
            if (_updating) return;
            _delay.Stop();
            _delay.Start();
            if ((box == _hex ? ReadHex() : ReadRgb()) is not { } color) return;
            // 입력 중인 칸은 그대로 두고 다른 쪽 표기를 맞춘다.
            if (box == _hex) WriteRgb(color);
            else WriteHex(color);
            _preview.Background = new SolidColorBrush(color);
            if (_picker is not null) _picker.Color = color;
        };
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) Commit(); };
        Children.Add(box);
        return box;
    }

    private Color? ReadHex() =>
        _hex.Text.Trim().TrimStart('#') is { Length: 6 } text && int.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value)
            ? Color.FromRgb((byte)(value >> 16), (byte)(value >> 8), (byte)value) : null;

    private Color? ReadRgb()
    {
        Span<byte> values = stackalloc byte[3];
        for (var i = 0; i < 3; i++)
        {
            if (!int.TryParse(_boxes[i].Text, out var value) || value < 0) return null;
            values[i] = (byte)Math.Min(value, 255);
        }
        return Color.FromRgb(values[0], values[1], values[2]);
    }

    private void Commit()
    {
        _delay.Stop();
        if (ReadRgb() is not { } color || color == _color) return;
        _color = color;
        ColorEntered?.Invoke(color);
    }

    private void Show(Color color)
    {
        _delay.Stop();
        _color = color;
        WriteRgb(color);
        WriteHex(color);
        _preview.Background = new SolidColorBrush(color);
    }

    private void WriteRgb(Color color)
    {
        _updating = true;
        (_boxes[0].Text, _boxes[1].Text, _boxes[2].Text) = (color.R.ToString(), color.G.ToString(), color.B.ToString());
        _updating = false;
    }

    private void WriteHex(Color color)
    {
        _updating = true;
        _hex.Text = Appearance.ToText(color);
        _updating = false;
    }
}
