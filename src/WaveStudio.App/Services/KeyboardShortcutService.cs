using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using WaveStudio.Core.Shortcuts;
using WaveStudio.ViewModels;

namespace WaveStudio.App.Services;

public sealed class KeyboardShortcutService
{
    private readonly MainWindowViewModel _mainViewModel;

    public KeyboardShortcutService(MainWindowViewModel mainViewModel)
    {
        _mainViewModel = mainViewModel;
    }

    public void Attach(Window window)
    {
        window.PreviewKeyDown += OnPreviewKeyDown;
        window.PreviewMouseWheel += OnPreviewMouseWheel;
    }

    public void Detach(Window window)
    {
        window.PreviewKeyDown -= OnPreviewKeyDown;
        window.PreviewMouseWheel -= OnPreviewMouseWheel;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (!TryMapKeyName(key, out string keyName))
        {
            return;
        }

        KeyModifiers modifiers = MapModifiers(Keyboard.Modifiers);
        ShortcutGesture gesture = new(keyName, modifiers);
        bool isTextInputFocused = IsTextInputControl(Keyboard.FocusedElement as DependencyObject);
        ShortcutScope scope = ResolveScope(Keyboard.FocusedElement as DependencyObject);

        bool handled = _mainViewModel.TryDispatchShortcut(
            gesture,
            scope,
            isTextInputFocused,
            CommitFocusedBinding);

        if (handled)
        {
            e.Handled = true;
        }
    }

    private void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            return;
        }

        bool isTextInputFocused = IsTextInputControl(Keyboard.FocusedElement as DependencyObject);
        ShortcutGesture gesture = new("MouseWheel", KeyModifiers.Control);

        bool handled = _mainViewModel.TryDispatchShortcut(
            gesture,
            ShortcutScope.Timeline,
            isTextInputFocused,
            wheelDelta: e.Delta);

        if (handled)
        {
            e.Handled = true;
        }
    }

    public static bool IsTextInputControl(DependencyObject? focused)
    {
        if (focused is null)
        {
            return false;
        }

        if (focused is TextBoxBase or PasswordBox)
        {
            return true;
        }

        if (focused is ComboBox combo && combo.IsEditable)
        {
            return true;
        }

        return false;
    }

    public static void CommitFocusedBinding()
    {
        if (Keyboard.FocusedElement is TextBox textBox)
        {
            BindingExpression? expr = textBox.GetBindingExpression(TextBox.TextProperty);
            expr?.UpdateSource();
        }
    }

    private ShortcutScope ResolveScope(DependencyObject? focused)
    {
        if (!_mainViewModel.IsEditorActive)
        {
            return ShortcutScope.Global;
        }

        DependencyObject? current = focused;
        while (current is not null)
        {
            if (current is FrameworkElement fe && fe.Tag is string tag)
            {
                if (tag.Equals("Timeline", StringComparison.OrdinalIgnoreCase))
                {
                    return ShortcutScope.Timeline;
                }

                if (tag.Equals("Preview", StringComparison.OrdinalIgnoreCase))
                {
                    return ShortcutScope.Preview;
                }
            }

            current = LogicalTreeHelper.GetParent(current);
        }

        return ShortcutScope.Editor;
    }

    private static KeyModifiers MapModifiers(ModifierKeys mods)
    {
        KeyModifiers result = KeyModifiers.None;
        if (mods.HasFlag(ModifierKeys.Control))
        {
            result |= KeyModifiers.Control;
        }

        if (mods.HasFlag(ModifierKeys.Shift))
        {
            result |= KeyModifiers.Shift;
        }

        if (mods.HasFlag(ModifierKeys.Alt))
        {
            result |= KeyModifiers.Alt;
        }

        return result;
    }

    private static bool TryMapKeyName(Key key, out string name)
    {
        if (key is >= Key.A and <= Key.Z)
        {
            name = key.ToString();
            return true;
        }

        switch (key)
        {
            case Key.Space:
                name = "Space";
                return true;
            case Key.Delete:
                name = "Delete";
                return true;
            case Key.Home:
                name = "Home";
                return true;
            default:
                name = string.Empty;
                return false;
        }
    }
}
