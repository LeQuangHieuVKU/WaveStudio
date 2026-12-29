using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace WaveStudio.App.Controls;

public partial class ColorSwatchPicker : UserControl
{
    public static readonly DependencyProperty HexColorProperty = DependencyProperty.Register(
        nameof(HexColor),
        typeof(string),
        typeof(ColorSwatchPicker),
        new FrameworkPropertyMetadata("#3B82F6", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnHexColorChanged));

    public static readonly DependencyProperty SelectedBrushProperty = DependencyProperty.Register(
        nameof(SelectedBrush),
        typeof(Brush),
        typeof(ColorSwatchPicker),
        new PropertyMetadata(new SolidColorBrush(Color.FromRgb(0x3B, 0x82, 0xF6))));

    public ColorSwatchPicker()
    {
        InitializeComponent();
        UpdateBrushFromHex(HexColor);
    }

    public IReadOnlyList<string> PresetHexColors { get; } =
    [
        "#3B82F6", "#60A5FA", "#0EA5A4", "#10B981",
        "#F59E0B", "#EF4444", "#EC4899", "#8B5CF6",
        "#FFFFFF", "#EAECEF", "#9CA3AF", "#111827"
    ];

    public event EventHandler<string>? ColorCommitted;

    public string HexColor
    {
        get => (string)GetValue(HexColorProperty);
        set => SetValue(HexColorProperty, value);
    }

    public Brush SelectedBrush
    {
        get => (Brush)GetValue(SelectedBrushProperty);
        private set => SetValue(SelectedBrushProperty, value);
    }

    private static void OnHexColorChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ColorSwatchPicker picker && e.NewValue is string hex)
        {
            picker.UpdateBrushFromHex(hex);
        }
    }

    private void UpdateBrushFromHex(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex))
        {
            return;
        }

        try
        {
            object? converted = ColorConverter.ConvertFromString(hex.Trim());
            if (converted is Color color)
            {
                SolidColorBrush brush = new(color);
                brush.Freeze();
                SelectedBrush = brush;
            }
        }
        catch (FormatException)
        {
            // Keep previous valid brush while user is typing.
        }
    }

    private void OnPresetSwatchClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string hex })
        {
            HexColor = hex;
            SwatchToggle.IsChecked = false;
            ColorCommitted?.Invoke(this, hex);
        }
    }

    private void OnHexTextBoxLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        ColorCommitted?.Invoke(this, HexColor);
    }

    private void OnHexTextBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ColorCommitted?.Invoke(this, HexColor);
        }
    }
}
