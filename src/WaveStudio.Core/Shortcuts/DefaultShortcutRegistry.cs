using System.Text.Json;
using WaveStudio.Core.Common;

namespace WaveStudio.Core.Shortcuts;

public sealed class DefaultShortcutRegistry : IShortcutRegistry
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly Dictionary<string, ShortcutBinding> _defaults;
    private readonly Dictionary<string, ShortcutBinding> _active;

    public DefaultShortcutRegistry()
    {
        _defaults = CreateDefaultBindings().ToDictionary(b => b.ActionId, StringComparer.Ordinal);
        _active = new Dictionary<string, ShortcutBinding>(_defaults, StringComparer.Ordinal);
    }

    public IReadOnlyList<ShortcutBinding> GetAllBindings() => _active.Values.ToArray();

    public ShortcutBinding? GetBinding(string actionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actionId);
        return _active.GetValueOrDefault(actionId);
    }

    public bool TryResolve(
        ShortcutGesture gesture,
        ShortcutScope scope,
        bool isTextInputFocused,
        bool isModalOpen,
        out ShortcutResolution? resolution)
    {
        resolution = null;

        // Spec Section 4.3: modal dialogs block all editor/app shortcuts; only dialog navigation applies.
        if (isModalOpen)
        {
            return false;
        }

        ShortcutBinding? bestMatch = null;
        int bestPriority = -1;

        foreach (ShortcutBinding binding in _active.Values)
        {
            if (!binding.Gesture.Equals(gesture))
            {
                continue;
            }

            int priority = GetScopeMatchPriority(binding.Scope, scope);
            if (priority < 0)
            {
                continue;
            }

            if (isTextInputFocused && !binding.AllowInTextInput)
            {
                continue;
            }

            if (priority > bestPriority)
            {
                bestPriority = priority;
                bestMatch = binding;
            }
        }

        if (bestMatch is null)
        {
            return false;
        }

        resolution = new ShortcutResolution(
            bestMatch,
            ShouldCommitFocusedField: isTextInputFocused && bestMatch.CommitsFocusedField);
        return true;
    }

    public Result<int> LoadOverridesJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            ResetToDefaults();
            return Result<int>.Ok(0);
        }

        Dictionary<string, string>? map;
        try
        {
            map = JsonSerializer.Deserialize<Dictionary<string, string>>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            return Result<int>.Fail(
                ErrorCategory.UserRecoverable,
                "SHORTCUT_OVERRIDES_INVALID_JSON",
                "Shortcut overrides JSON is malformed.",
                details: ex.Message);
        }

        if (map is null)
        {
            ResetToDefaults();
            return Result<int>.Ok(0);
        }

        Dictionary<string, ShortcutBinding> next = new(_defaults, StringComparer.Ordinal);
        int appliedCount = 0;

        foreach ((string actionId, string gestureText) in map)
        {
            if (!next.TryGetValue(actionId, out ShortcutBinding? existing))
            {
                return Result<int>.Fail(
                    ErrorCategory.UserRecoverable,
                    "SHORTCUT_ACTION_UNKNOWN",
                    $"Unknown shortcut action '{actionId}'.");
            }

            if (!existing.IsUserCustomizable)
            {
                continue;
            }

            if (!ShortcutGesture.TryParse(gestureText, out ShortcutGesture parsedGesture))
            {
                return Result<int>.Fail(
                    ErrorCategory.UserRecoverable,
                    "SHORTCUT_GESTURE_INVALID",
                    $"Invalid shortcut gesture '{gestureText}' for action '{actionId}'.");
            }

            next[actionId] = existing with { Gesture = parsedGesture };
            appliedCount++;
        }

        _active.Clear();
        foreach ((string key, ShortcutBinding binding) in next)
        {
            _active[key] = binding;
        }

        return Result<int>.Ok(appliedCount);
    }

    public string ExportOverridesJson()
    {
        SortedDictionary<string, string> overrides = new(StringComparer.Ordinal);
        foreach ((string actionId, ShortcutBinding binding) in _active)
        {
            if (_defaults.TryGetValue(actionId, out ShortcutBinding? defaultBinding) &&
                !binding.Gesture.Equals(defaultBinding.Gesture))
            {
                overrides[actionId] = binding.Gesture.ToDisplayString();
            }
        }

        return JsonSerializer.Serialize(overrides, JsonOptions);
    }

    public void ResetToDefaults()
    {
        _active.Clear();
        foreach ((string key, ShortcutBinding binding) in _defaults)
        {
            _active[key] = binding;
        }
    }

    private static int GetScopeMatchPriority(ShortcutScope bindingScope, ShortcutScope activeScope)
    {
        if (bindingScope == activeScope)
        {
            return 3;
        }

        return (bindingScope, activeScope) switch
        {
            (ShortcutScope.Editor, ShortcutScope.Timeline) => 2,
            (ShortcutScope.Editor, ShortcutScope.Preview) => 2,
            (ShortcutScope.Timeline, ShortcutScope.Editor) => 1,
            (ShortcutScope.Timeline, ShortcutScope.Preview) => 1,
            (ShortcutScope.Preview, ShortcutScope.Editor) => 1,
            (ShortcutScope.Preview, ShortcutScope.Timeline) => 1,
            (ShortcutScope.Global, _) => 0,
            _ => -1
        };
    }

    private static IReadOnlyList<ShortcutBinding> CreateDefaultBindings() =>
    [
        new(ShortcutActionIds.ProjectNew, new ShortcutGesture("N", KeyModifiers.Control), ShortcutScope.Global, AllowInTextInput: false, CommitsFocusedField: false, DisplayName: "New Project"),
        new(ShortcutActionIds.ProjectOpen, new ShortcutGesture("O", KeyModifiers.Control), ShortcutScope.Global, AllowInTextInput: false, CommitsFocusedField: false, DisplayName: "Open Project"),
        new(ShortcutActionIds.ProjectSave, new ShortcutGesture("S", KeyModifiers.Control), ShortcutScope.Global, AllowInTextInput: true, CommitsFocusedField: true, DisplayName: "Save Project"),
        new(ShortcutActionIds.EditUndo, new ShortcutGesture("Z", KeyModifiers.Control), ShortcutScope.Editor, AllowInTextInput: false, CommitsFocusedField: false, DisplayName: "Undo"),
        new(ShortcutActionIds.EditRedo, new ShortcutGesture("Y", KeyModifiers.Control), ShortcutScope.Editor, AllowInTextInput: false, CommitsFocusedField: false, DisplayName: "Redo"),
        new(ShortcutActionIds.TransportPlayPause, new ShortcutGesture("Space"), ShortcutScope.Editor, AllowInTextInput: false, CommitsFocusedField: false, DisplayName: "Play / Pause"),
        new(ShortcutActionIds.TimelineDeleteClip, new ShortcutGesture("Delete"), ShortcutScope.Timeline, AllowInTextInput: false, CommitsFocusedField: false, DisplayName: "Delete Selected Clip"),
        new(ShortcutActionIds.TimelineDuplicateClip, new ShortcutGesture("D", KeyModifiers.Control), ShortcutScope.Timeline, AllowInTextInput: false, CommitsFocusedField: false, DisplayName: "Duplicate Selected Clip"),
        new(ShortcutActionIds.TimelineZoom, new ShortcutGesture("MouseWheel", KeyModifiers.Control), ShortcutScope.Timeline, AllowInTextInput: false, CommitsFocusedField: false, IsUserCustomizable: false, DisplayName: "Zoom Timeline"),
        new(ShortcutActionIds.TransportGoToStart, new ShortcutGesture("Home"), ShortcutScope.Editor, AllowInTextInput: false, CommitsFocusedField: false, DisplayName: "Go to Start"),
        new(ShortcutActionIds.PreviewFitCanvas, new ShortcutGesture("F"), ShortcutScope.Preview, AllowInTextInput: false, CommitsFocusedField: false, DisplayName: "Fit Canvas"),
        new(ShortcutActionIds.WorkspaceResetLayout, new ShortcutGesture("R", KeyModifiers.Control | KeyModifiers.Shift), ShortcutScope.Editor, AllowInTextInput: false, CommitsFocusedField: false, DisplayName: "Reset Workspace Layout")
    ];
}
