using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace MabiTool.UI;

/// <summary>대시보드에서 기능 하나의 상태를 보여 주고 바로 켜고 끄는 카드.</summary>
public partial class FeatureCard : UserControl
{
    private readonly Style _plainButton;

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(nameof(Title), typeof(string), typeof(FeatureCard));
    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(nameof(Icon), typeof(string), typeof(FeatureCard));
    public static readonly DependencyProperty PictureProperty = DependencyProperty.Register(nameof(Picture), typeof(string), typeof(FeatureCard));
    public static readonly DependencyProperty SwitchHintProperty = DependencyProperty.Register(nameof(SwitchHint), typeof(string), typeof(FeatureCard));

    public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string Icon { get => (string)GetValue(IconProperty); set => SetValue(IconProperty, value); }
    /// <summary>가운데 크게 보일 아이콘.</summary>
    public string Picture { get => (string)GetValue(PictureProperty); set => SetValue(PictureProperty, value); }
    public string SwitchHint { get => (string)GetValue(SwitchHintProperty); set => SetValue(SwitchHintProperty, value); }

    /// <summary>사용자가 스위치를 눌렀을 때 원하는 상태.</summary>
    public event Action<bool>? Switched;
    public event Action? ActionRequested;
    public event Action? DetailsRequested;

    public FeatureCard()
    {
        InitializeComponent();
        _plainButton = (Style)FindResource(typeof(Button));
        Loaded += (_, _) => AutomationProperties.SetName(Switch, Title);
    }

    public void Show(FeatureSummary summary, bool isOn, bool canSwitch, string caption)
    {
        // 켜기에 실패했거나 다른 화면에서 바꾼 것도 여기서 실제 상태로 맞춰진다.
        Switch.IsChecked = isOn;
        Switch.IsEnabled = canSwitch;
        CaptionText.Text = caption;
        Badge.Show(summary.Level, summary.State);
        var lines = summary.Detail.Split('\n', 2);
        DetailText.Text = lines[0];
        NoteText.Text = lines.Length > 1 ? lines[1] : "";
        DetailText.ToolTip = summary.Detail;
    }

    public void ShowAction(string text, bool isPrimary = false, bool isEnabled = true)
    {
        ActionButton.Content = text;
        ActionButton.IsEnabled = isEnabled;
        ActionButton.Style = isPrimary ? (Style)FindResource("PrimaryButton") : _plainButton;
    }

    private void Switch_Click(object sender, RoutedEventArgs e) => Switched?.Invoke(Switch.IsChecked == true);
    private void Action_Click(object sender, RoutedEventArgs e) => ActionRequested?.Invoke();
    private void Picture_Click(object sender, RoutedEventArgs e) => DetailsRequested?.Invoke();
}
