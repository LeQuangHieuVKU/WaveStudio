using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace WaveStudio.App.Controls;

/// <summary>
/// Paired label + horizontal Slider + ScrubbableNumberBox that emits live PreviewValueChanged
/// during drags and a single ValueCommitted on drag completion / Enter / focus-lost
/// so Undo history records exactly 1 command per edit.
/// </summary>
public partial class LabeledScrubSlider : UserControl
{
    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(
        nameof(Label), typeof(string), typeof(LabeledScrubSlider), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(LabeledScrubSlider),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    public static readonly DependencyProperty MinimumProperty = DependencyProperty.Register(
        nameof(Minimum), typeof(double), typeof(LabeledScrubSlider), new PropertyMetadata(0.0));

    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(
        nameof(Maximum), typeof(double), typeof(LabeledScrubSlider), new PropertyMetadata(100.0));

    public static readonly DependencyProperty StepProperty = DependencyProperty.Register(
        nameof(Step), typeof(double), typeof(LabeledScrubSlider), new PropertyMetadata(1.0));

    public static readonly DependencyProperty DecimalPlacesProperty = DependencyProperty.Register(
        nameof(DecimalPlaces), typeof(int), typeof(LabeledScrubSlider), new PropertyMetadata(1));

    public static readonly DependencyProperty UnitSuffixProperty = DependencyProperty.Register(
        nameof(UnitSuffix), typeof(string), typeof(LabeledScrubSlider), new PropertyMetadata(string.Empty));

    private bool _isSliderDragging;
    private double _sliderDragStartValue;
    private double _lastCommittedValue;

    public LabeledScrubSlider()
    {
        InitializeComponent();
        Loaded += (_, _) => _lastCommittedValue = Value;
    }

    public string Label
    {
        get => (string)GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public double Minimum
    {
        get => (double)GetValue(MinimumProperty);
        set => SetValue(MinimumProperty, value);
    }

    public double Maximum
    {
        get => (double)GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    public double Step
    {
        get => (double)GetValue(StepProperty);
        set => SetValue(StepProperty, value);
    }

    public int DecimalPlaces
    {
        get => (int)GetValue(DecimalPlacesProperty);
        set => SetValue(DecimalPlacesProperty, value);
    }

    public string UnitSuffix
    {
        get => (string)GetValue(UnitSuffixProperty);
        set => SetValue(UnitSuffixProperty, value);
    }

    public event EventHandler<double>? PreviewValueChanged;
    public event EventHandler<double>? ValueCommitted;

    private void OnSliderDragStarted(object sender, DragStartedEventArgs e)
    {
        _isSliderDragging = true;
        _sliderDragStartValue = Value;
    }

    private void OnSliderDragCompleted(object sender, DragCompletedEventArgs e)
    {
        _isSliderDragging = false;
        if (Math.Abs(Value - _sliderDragStartValue) > 1e-6)
        {
            EmitCommitted(Value);
        }
    }

    private void OnSliderMouseUp(object sender, MouseButtonEventArgs e)
    {
        // Handles click-to-point jumps on the slider track without dragging the thumb.
        if (!_isSliderDragging && Math.Abs(Value - _lastCommittedValue) > 1e-6)
        {
            EmitCommitted(Value);
        }
    }

    private void OnSliderValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (IsLoaded)
        {
            PreviewValueChanged?.Invoke(this, e.NewValue);
        }
    }

    private void OnNumberBoxValueCommitted(object? sender, double committed)
    {
        EmitCommitted(committed);
    }

    private void EmitCommitted(double committed)
    {
        _lastCommittedValue = committed;
        ValueCommitted?.Invoke(this, committed);
    }
}
