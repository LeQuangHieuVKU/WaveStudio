using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace WaveStudio.App.Controls;

/// <summary>
/// ToggleButton whose IsChecked state is driven solely by a OneWay ViewModel binding
/// updated via its Command, preventing WPF's default OnToggle() from setting a local
/// value that permanently breaks the OneWay binding.
/// </summary>
public sealed class CommandDrivenToggleButton : ToggleButton
{
    protected override void OnToggle()
    {
        // Intentionally no-op: the bound Command updates the ViewModel property.
    }
}

/// <summary>
/// RadioButton whose IsChecked state is driven solely by a OneWay ViewModel binding
/// updated via its Command, preventing WPF's default OnToggle() from overwriting the
/// OneWay binding with a local value (e.g., when a mode reverts after closing Export
/// or changes via menu/keyboard shortcut).
/// </summary>
public sealed class CommandDrivenRadioButton : RadioButton
{
    protected override void OnToggle()
    {
        // Intentionally no-op: the bound Command updates the ViewModel property.
    }
}
