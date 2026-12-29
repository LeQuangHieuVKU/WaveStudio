using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace WaveStudio.App.Controls;

/// <summary>
/// Studio-grade numeric input supporting horizontal click-drag scrubbing,
/// Shift for 0.1x fine precision, double-click direct text editing, and unit suffix.
/// </summary>
public sealed class ScrubbableNumberBox : Control
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value),
        typeof(double),
        typeof(ScrubbableNumberBox),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnValueChanged, CoerceValue));

    public static readonly DependencyProperty MinimumProperty = DependencyProperty.Register(
        nameof(Minimum),
        typeof(double),
        typeof(ScrubbableNumberBox),
        new PropertyMetadata(double.MinValue));

    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(
        nameof(Maximum),
        typeof(double),
        typeof(ScrubbableNumberBox),
        new PropertyMetadata(double.MaxValue));

    public static readonly DependencyProperty StepProperty = DependencyProperty.Register(
        nameof(Step),
        typeof(double),
        typeof(ScrubbableNumberBox),
        new PropertyMetadata(1.0));

    public static readonly DependencyProperty DecimalPlacesProperty = DependencyProperty.Register(
        nameof(DecimalPlaces),
        typeof(int),
        typeof(ScrubbableNumberBox),
        new PropertyMetadata(1));

    public static readonly DependencyProperty UnitSuffixProperty = DependencyProperty.Register(
        nameof(UnitSuffix),
        typeof(string),
        typeof(ScrubbableNumberBox),
        new PropertyMetadata(string.Empty, OnDisplayPropertyChanged));

    private readonly Border _border;
    private readonly TextBlock _displayText;
    private readonly TextBox _editBox;

    private bool _isDragging;
    private bool _isEditing;
    private Point _dragStartPoint;
    private double _dragStartValue;

    public ScrubbableNumberBox()
    {
        MinWidth = 68;
        MinHeight = 26;
        Cursor = Cursors.SizeWE;
        SnapsToDevicePixels = true;

        _displayText = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(8, 0, 8, 0),
            IsHitTestVisible = false
        };
        _displayText.SetResourceReference(StyleProperty, "Type.MonoSmall");
        _displayText.SetResourceReference(TextBlock.ForegroundProperty, "Text.Primary");

        _editBox = new TextBox
        {
            Visibility = Visibility.Collapsed,
            BorderThickness = new Thickness(0),
            Background = System.Windows.Media.Brushes.Transparent,
            HorizontalContentAlignment = HorizontalAlignment.Right,
            VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(6, 0, 6, 0)
        };
        _editBox.KeyDown += OnEditKeyDown;
        _editBox.LostKeyboardFocus += OnEditLostFocus;

        Grid host = new();
        host.Children.Add(_displayText);
        host.Children.Add(_editBox);

        _border = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Child = host,
            SnapsToDevicePixels = true
        };
        _border.SetResourceReference(Border.BackgroundProperty, "Surface.Input");
        _border.SetResourceReference(Border.BorderBrushProperty, "Border.Default");

        Template = CreateHostTemplate(_border);
        UpdateDisplayText();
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

    public event EventHandler<double>? ValueCommitted;

    private static ControlTemplate CreateHostTemplate(UIElement content)
    {
        ControlTemplate template = new(typeof(ScrubbableNumberBox));
        FrameworkElementFactory presenter = new(typeof(ContentPresenter));
        presenter.SetValue(ContentPresenter.ContentProperty, content);
        template.VisualTree = presenter;
        return template;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (_isEditing)
        {
            return;
        }

        if (e.ClickCount >= 2)
        {
            EnterEditMode();
            e.Handled = true;
            return;
        }

        _isDragging = true;
        _dragStartPoint = e.GetPosition(this);
        _dragStartValue = Value;
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_isDragging)
        {
            return;
        }

        Point current = e.GetPosition(this);
        double deltaPx = current.X - _dragStartPoint.X;
        double multiplier = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 0.1 : 1.0;
        double next = _dragStartValue + (deltaPx * Step * multiplier * 0.25);
        Value = Math.Round(Math.Clamp(next, Minimum, Maximum), Math.Clamp(DecimalPlaces, 0, 4));
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_isDragging)
        {
            _isDragging = false;
            ReleaseMouseCapture();
            if (Math.Abs(Value - _dragStartValue) > 1e-6)
            {
                ValueCommitted?.Invoke(this, Value);
            }

            e.Handled = true;
        }
    }

    private void EnterEditMode()
    {
        _isEditing = true;
        _isDragging = false;
        ReleaseMouseCapture();
        Cursor = Cursors.IBeam;

        _editBox.Text = Value.ToString($"F{Math.Clamp(DecimalPlaces, 0, 4)}", CultureInfo.InvariantCulture);
        _displayText.Visibility = Visibility.Collapsed;
        _editBox.Visibility = Visibility.Visible;
        _border.SetResourceReference(Border.BorderBrushProperty, "Border.Focus");

        _editBox.Focus();
        _editBox.SelectAll();
    }

    private void ExitEditMode(bool commit)
    {
        if (!_isEditing)
        {
            return;
        }

        double previous = Value;
        if (commit && double.TryParse(_editBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed))
        {
            Value = Math.Clamp(parsed, Minimum, Maximum);
        }

        _isEditing = false;
        Cursor = Cursors.SizeWE;
        _editBox.Visibility = Visibility.Collapsed;
        _displayText.Visibility = Visibility.Visible;
        _border.SetResourceReference(Border.BorderBrushProperty, "Border.Default");
        UpdateDisplayText();

        if (commit && Math.Abs(Value - previous) > 1e-6)
        {
            ValueCommitted?.Invoke(this, Value);
        }
    }

    private void OnEditKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ExitEditMode(commit: true);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            ExitEditMode(commit: false);
            e.Handled = true;
        }
    }

    private void OnEditLostFocus(object sender, KeyboardFocusChangedEventArgs e) =>
        ExitEditMode(commit: true);

    private static object CoerceValue(DependencyObject d, object baseValue)
    {
        ScrubbableNumberBox control = (ScrubbableNumberBox)d;
        double val = (double)baseValue;
        return Math.Clamp(val, control.Minimum, control.Maximum);
    }

    private static void OnValueChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((ScrubbableNumberBox)d).UpdateDisplayText();

    private static void OnDisplayPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((ScrubbableNumberBox)d).UpdateDisplayText();

    private void UpdateDisplayText()
    {
        string formatted = Value.ToString($"F{Math.Clamp(DecimalPlaces, 0, 4)}", CultureInfo.InvariantCulture);
        _displayText.Text = string.IsNullOrWhiteSpace(UnitSuffix)
            ? formatted
            : $"{formatted} {UnitSuffix}";
    }
}
