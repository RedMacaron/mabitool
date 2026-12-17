using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using MabiTool.Core;
using Microsoft.Win32;

namespace MabiTool.UI;

/// <summary>배경색 하나와 강조색 하나에서 화면 전체의 색을 만들어 실행 중에 바꾼다.</summary>
internal static partial class Appearance
{
    private static readonly Color LightBase = Rgb(0xFDE7EC), DarkBase = Rgb(0x2B2028), DefaultAccent = Rgb(0xEA005E);
    /// <summary>함께 들어 있는 Pretendard.</summary>
    public static readonly FontFamily DefaultFont = new(new Uri("pack://application:,,,/MabiTool;component/Assets/Fonts/"), "./#Pretendard");

    private static Color _surface;

    public static event Action? Changed;

    /// <summary>지금 쓰는 배경색.</summary>
    public static Color Background { get; private set; }

    public static bool IsDark { get; private set; }

    /// <summary>지금 쓰는 강조색.</summary>
    public static Color Accent(Settings settings) => Parse(settings.AccentColor) ?? DefaultAccent;

    public static string ToText(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    public static void Apply(Settings settings)
    {
        var custom = settings.Theme == "Custom" ? Parse(settings.BackgroundColor) : null;
        IsDark = settings.Theme switch
        {
            "Dark" => true,
            "System" => SystemUsesDark(),
            // 직접 고른 배경색에서는 글자가 잘 보이는 쪽을 쓴다.
            "Custom" when custom is { } color => Luminance(color) < 0.179,
            _ => false,
        };
        Background = custom ?? (IsDark ? DarkBase : LightBase);
        SetColors(Background, Accent(settings), custom is not null);
        Application.Current.Resources["AppFontFamily"] = settings.FontFamily is { Length: > 0 } font ? new FontFamily(font) : DefaultFont;
        Changed?.Invoke();
    }

    private static void SetColors(Color background, Color accent, bool custom)
    {
        var (white, black) = (Colors.White, Colors.Black);
        Color card, tile, text;
        if (IsDark)
        {
            _surface = Mix(background, black, 0.18);
            card = Mix(background, white, 0.045);
            tile = Mix(background, white, 0.10);
            text = Mix(white, background, 0.07);
            var edge = Mix(background, white, 0.19);
            Gradient("WindowBrush", Mix(background, white, 0.03), Mix(background, black, 0.12));
            Solid("CardBorderBrush", edge);
            Solid("TileBorderBrush", Mix(background, white, 0.26));
            Solid("FieldBrush", Mix(background, black, 0.22));
            Solid("FieldBorderBrush", Mix(background, white, 0.30));
            Solid("ShadowBrush", black, 0.22);
            Solid("SuccessBrush", Rgb(0x57D68D));
            Solid("SwitchOnBrush", Rgb(0x3FBF78));
            Solid("WarningBrush", Rgb(0xF0B24B));
            Solid("DangerBrush", Rgb(0xFF6B78));
            Solid("SwitchOffBrush", Mix(background, white, 0.30));
        }
        else
        {
            _surface = Mix(background, white, 0.84);
            card = Mix(background, white, 0.88);
            tile = Mix(background, white, 0.30);
            text = Mix(Rgb(0x231A1F), background, 0.04);
            // 테두리는 배경과 같은 계열에서 한 단계 진한 색.
            var (hue, saturation, _) = ColorPicker.ToHsv(background, 345);
            var strong = ColorPicker.FromHsv(hue, saturation < 0.03 ? 0.08 : 0.55, 0.80);
            Gradient("WindowBrush", custom ? Mix(background, white, 0.62) : Rgb(0xFFF1EA), custom ? background : Rgb(0xFCE1EA));
            Solid("CardBorderBrush", Mix(Mix(background, white, 0.2), strong, 0.26));
            Solid("TileBorderBrush", Mix(Mix(background, white, 0.2), strong, 0.38));
            Solid("FieldBrush", Mix(background, white, 0.95));
            Solid("FieldBorderBrush", Mix(background, strong, 0.48));
            Solid("ShadowBrush", strong, 0.16);
            Solid("SuccessBrush", Rgb(0x2E9E5F));
            Solid("SwitchOnBrush", Rgb(0x5CCB8D));
            Solid("WarningBrush", Rgb(0xB9770E));
            Solid("DangerBrush", Rgb(0xD92D3A));
            Solid("SwitchOffBrush", Mix(Mix(background, strong, 0.25), Rgb(0x888888), 0.25));
        }

        Solid("SurfaceBrush", _surface);
        Solid("CardBrush", card);
        Solid("TileBrush", tile);
        Solid("TextBrush", text);
        Solid("MutedBrush", Readable(Mix(text, card, 0.36), card, 4.5));
        Solid("LineBrush", Mix(card, ((SolidColorBrush)Application.Current.Resources["CardBorderBrush"]).Color, 0.75));
        Solid("HoverBrush", IsDark ? white : accent, IsDark ? 0.07 : 0.07);
        Solid("SuccessSoftBrush", ((SolidColorBrush)Application.Current.Resources["SwitchOnBrush"]).Color, IsDark ? 0.18 : 0.20);
        Solid("WarningSoftBrush", Rgb(0xF0B24B), IsDark ? 0.18 : 0.24);
        Solid("DangerSoftBrush", Rgb(0xFF6B78), IsDark ? 0.18 : 0.16);
        Solid("OffSoftBrush", text, 0.08);

        var light = IsDark ? white : black;
        Solid("AccentBrush", accent);
        Solid("AccentHoverBrush", Mix(accent, light, 0.10));
        Solid("AccentPressedBrush", Mix(accent, light, 0.22));
        Solid("OnAccentBrush", Contrast(accent, white) >= 3 ? white : Rgb(0x231A1F));
        Solid("AccentTextBrush", Readable(Mix(accent, light, 0.06), card, 4.5)); // 카드 위의 강조색 글자와 아이콘
        Solid("AccentSoftBrush", Mix(card, accent, IsDark ? 0.22 : 0.13));
        Solid("AccentSoftHoverBrush", Mix(card, accent, IsDark ? 0.30 : 0.20));
        // 파형, 반짝이처럼 은은한 강조. 어두운 화면에서는 묻히지 않게 밝힌다.
        var gentle = IsDark ? Mix(accent, white, 0.3) : accent;
        Solid("AccentLineBrush", Mix(card, gentle, IsDark ? 0.68 : 0.42));
        Solid("AccentFaintBrush", Mix(card, gentle, IsDark ? 0.34 : 0.24));
        Solid("PlayheadBrush", IsDark ? Mix(accent, white, 0.25) : accent);

        // 고른 메뉴: 강조색에서 살구색으로 번진다.
        var peach = Rgb(0xFFDDBB);
        var active = new LinearGradientBrush(Mix(_surface, accent, IsDark ? 0.34 : 0.20), Mix(_surface, peach, IsDark ? 0.16 : 0.75), 0);
        active.Freeze();
        Application.Current.Resources["NavActiveBrush"] = active;
        Gradient("WidgetBrush", Mix(_surface, peach, IsDark ? 0.05 : 0.30), Mix(_surface, accent, IsDark ? 0.12 : 0.08));
    }

    /// <summary>제목 표시줄을 사이드바와 같은 색으로 이어지게 한다.</summary>
    public static void ApplyTo(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;
        var caption = _surface.R | _surface.G << 8 | _surface.B << 16; // COLORREF
        var (text, dark) = IsDark ? (0x00FFFFFF, 1) : (0x00000000, 0);
        DwmSetWindowAttribute(handle, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, in dark, sizeof(int));
        DwmSetWindowAttribute(handle, 35 /* DWMWA_CAPTION_COLOR */, in caption, sizeof(int));
        DwmSetWindowAttribute(handle, 36 /* DWMWA_TEXT_COLOR */, in text, sizeof(int));
    }

    private static bool SystemUsesDark() => Registry.GetValue(
        @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;

    private static void Solid(string key, Color color, double opacity = 1)
    {
        var brush = new SolidColorBrush(color) { Opacity = opacity };
        brush.Freeze();
        Application.Current.Resources[key] = brush;
    }

    private static void Gradient(string key, Color from, Color to)
    {
        var brush = new LinearGradientBrush(from, to, new Point(0, 0), new Point(1, 1));
        brush.Freeze();
        Application.Current.Resources[key] = brush;
    }

    private static Color Mix(Color from, Color to, double amount) => Color.FromRgb(
        (byte)Math.Round(from.R + (to.R - from.R) * amount),
        (byte)Math.Round(from.G + (to.G - from.G) * amount),
        (byte)Math.Round(from.B + (to.B - from.B) * amount));

    /// <summary>WCAG 상대 휘도.</summary>
    private static double Luminance(Color color) => 0.2126 * color.ScR + 0.7152 * color.ScG + 0.0722 * color.ScB;

    private static double Contrast(Color a, Color b)
    {
        var (x, y) = (Luminance(a), Luminance(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    /// <summary>명암비가 모자라면 읽힐 때까지 진하게(어두운 화면에서는 밝게) 한다.</summary>
    private static Color Readable(Color color, Color on, double contrast)
    {
        for (var i = 0; i < 20 && Contrast(color, on) < contrast; i++) color = Mix(color, IsDark ? Colors.White : Colors.Black, 0.1);
        return color;
    }

    private static Color Rgb(int value) => Color.FromRgb((byte)(value >> 16), (byte)(value >> 8), (byte)value);

    private static Color? Parse(string? text)
    {
        if (text is null) return null;
        try { return (Color)ColorConverter.ConvertFromString(text); }
        catch (FormatException) { return null; }
    }

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmSetWindowAttribute(IntPtr window, int attribute, in int value, int size);
}
