using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace WaveStudio.App.Controls;

public partial class PanelHeaderControl : UserControl
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(PanelHeaderControl), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty BadgeTextProperty = DependencyProperty.Register(
        nameof(BadgeText), typeof(string), typeof(PanelHeaderControl), new PropertyMetadata(null));

    public static readonly DependencyProperty CollapseCommandProperty = DependencyProperty.Register(
        nameof(CollapseCommand), typeof(ICommand), typeof(PanelHeaderControl), new PropertyMetadata(null));

    public static readonly DependencyProperty CollapseIconDataProperty = DependencyProperty.Register(
        nameof(CollapseIconData), typeof(Geometry), typeof(PanelHeaderControl), new PropertyMetadata(null));

    public PanelHeaderControl()
    {
        InitializeComponent();
    }

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string? BadgeText
    {
        get => (string?)GetValue(BadgeTextProperty);
        set => SetValue(BadgeTextProperty, value);
    }

    public ICommand? CollapseCommand
    {
        get => (ICommand?)GetValue(CollapseCommandProperty);
        set => SetValue(CollapseCommandProperty, value);
    }

    public Geometry? CollapseIconData
    {
        get => (Geometry?)GetValue(CollapseIconDataProperty);
        set => SetValue(CollapseIconDataProperty, value);
    }

    public Visibility BadgeVisibility => string.IsNullOrWhiteSpace(BadgeText) ? Visibility.Collapsed : Visibility.Visible;
    public Visibility CollapseVisibility => CollapseCommand is null ? Visibility.Collapsed : Visibility.Visible;
}
