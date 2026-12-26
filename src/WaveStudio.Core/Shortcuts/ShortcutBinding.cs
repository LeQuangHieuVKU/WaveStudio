namespace WaveStudio.Core.Shortcuts;

[Flags]
public enum KeyModifiers
{
    None = 0,
    Control = 1,
    Shift = 2,
    Alt = 4
}

public enum ShortcutScope
{
    Global,
    Editor,
    Timeline,
    Preview
}

public readonly record struct ShortcutGesture : IEquatable<ShortcutGesture>
{
    public string Key { get; }
    public KeyModifiers Modifiers { get; }

    public ShortcutGesture(string key, KeyModifiers modifiers = KeyModifiers.None)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        Key = NormalizeKey(key);
        Modifiers = modifiers;
    }

    public bool Equals(ShortcutGesture other) =>
        Modifiers == other.Modifiers &&
        string.Equals(Key, other.Key, StringComparison.OrdinalIgnoreCase);

    public override int GetHashCode() =>
        HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(Key), Modifiers);

    public string ToDisplayString()
    {
        List<string> parts = [];
        if (Modifiers.HasFlag(KeyModifiers.Control))
        {
            parts.Add("Ctrl");
        }

        if (Modifiers.HasFlag(KeyModifiers.Shift))
        {
            parts.Add("Shift");
        }

        if (Modifiers.HasFlag(KeyModifiers.Alt))
        {
            parts.Add("Alt");
        }

        parts.Add(Key);
        return string.Join("+", parts);
    }

    public override string ToString() => ToDisplayString();

    public static bool TryParse(string text, out ShortcutGesture gesture)
    {
        gesture = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string[] tokens = text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0)
        {
            return false;
        }

        KeyModifiers modifiers = KeyModifiers.None;
        string? key = null;

        for (int i = 0; i < tokens.Length; i++)
        {
            string token = tokens[i];
            if (i < tokens.Length - 1)
            {
                if (token.Equals("Ctrl", StringComparison.OrdinalIgnoreCase) ||
                    token.Equals("Control", StringComparison.OrdinalIgnoreCase))
                {
                    modifiers |= KeyModifiers.Control;
                }
                else if (token.Equals("Shift", StringComparison.OrdinalIgnoreCase))
                {
                    modifiers |= KeyModifiers.Shift;
                }
                else if (token.Equals("Alt", StringComparison.OrdinalIgnoreCase))
                {
                    modifiers |= KeyModifiers.Alt;
                }
                else
                {
                    return false;
                }
            }
            else
            {
                key = token;
            }
        }

        if (string.IsNullOrWhiteSpace(key))
        {
            return false;
        }

        gesture = new ShortcutGesture(key, modifiers);
        return true;
    }

    private static string NormalizeKey(string key)
    {
        string trimmed = key.Trim();
        return trimmed.Length == 1 ? trimmed.ToUpperInvariant() : trimmed;
    }
}

public static class ShortcutActionIds
{
    public const string ProjectNew = "Project.New";
    public const string ProjectOpen = "Project.Open";
    public const string ProjectSave = "Project.Save";
    public const string EditUndo = "Edit.Undo";
    public const string EditRedo = "Edit.Redo";
    public const string TransportPlayPause = "Transport.PlayPause";
    public const string TimelineDeleteClip = "Timeline.DeleteClip";
    public const string TimelineDuplicateClip = "Timeline.DuplicateClip";
    public const string TimelineZoom = "Timeline.Zoom";
    public const string TransportGoToStart = "Transport.GoToStart";
    public const string PreviewFitCanvas = "Preview.FitCanvas";
    public const string WorkspaceResetLayout = "Workspace.ResetLayout";
}

public sealed record ShortcutBinding(
    string ActionId,
    ShortcutGesture Gesture,
    ShortcutScope Scope,
    bool AllowInTextInput = false,
    bool CommitsFocusedField = false,
    bool IsUserCustomizable = true,
    string? DisplayName = null);

public sealed record ShortcutResolution(
    ShortcutBinding Binding,
    bool ShouldCommitFocusedField);
