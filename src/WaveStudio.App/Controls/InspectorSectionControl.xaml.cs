using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;

namespace WaveStudio.App.Controls;

[ContentProperty(nameof(SectionContent))]
public partial class InspectorSectionControl : UserControl
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(InspectorSectionControl), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty IsExpandedProperty = DependencyProperty.Register(
        nameof(IsExpanded), typeof(bool), typeof(InspectorSectionControl),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnExpandedChanged));

    public static readonly DependencyProperty ResetCommandProperty = DependencyProperty.Register(
        nameof(ResetCommand), typeof(ICommand), typeof(InspectorSectionControl),
        new PropertyMetadata(null, OnResetCommandChanged));

    public static readonly DependencyProperty SectionContentProperty = DependencyProperty.Register(
        nameof(SectionContent), typeof(object), typeof(InspectorSectionControl), new PropertyMetadata(null));

    public static readonly DependencyProperty BodyVisibilityProperty = DependencyProperty.Register(
        nameof(BodyVisibility), typeof(Visibility), typeof(InspectorSectionControl), new PropertyMetadata(Visibility.Visible));

    public static readonly DependencyProperty ResetVisibilityProperty = DependencyProperty.Register(
        nameof(ResetVisibility), typeof(Visibility), typeof(InspectorSectionControl), new PropertyMetadata(Visibility.Collapsed));

    public InspectorSectionControl()
    {
        InitializeComponent();
    }

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public bool IsExpanded
    {
        get => (bool)GetValue(IsExpandedProperty);
        set => SetValue(IsExpandedProperty, value);
    }

    public ICommand? ResetCommand
    {
        get => (ICommand?)GetValue(ResetCommandProperty);
        set => SetValue(ResetCommandProperty, value);
    }

    public object? SectionContent
    {
        get => GetValue(SectionContentProperty);
        set => SetValue(SectionContentProperty, value);
    }

    public Visibility BodyVisibility
    {
        get => (Visibility)GetValue(BodyVisibilityProperty);
        private set => SetValue(BodyVisibilityProperty, value);
    }

    public Visibility ResetVisibility
    {
        get => (Visibility)GetValue(ResetVisibilityProperty);
        private set => SetValue(ResetVisibilityProperty, value);
    }

    private static void OnExpandedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is InspectorSectionControl ctrl)
        {
            ctrl.BodyVisibility = e.NewValue is true ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private static void OnResetCommandChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is InspectorSectionControl ctrl)
        {
            ctrl.ResetVisibility = e.NewValue is ICommand ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
