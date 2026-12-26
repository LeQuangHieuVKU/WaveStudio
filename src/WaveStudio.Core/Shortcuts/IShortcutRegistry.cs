using WaveStudio.Core.Common;

namespace WaveStudio.Core.Shortcuts;

public interface IShortcutRegistry
{
    IReadOnlyList<ShortcutBinding> GetAllBindings();
    ShortcutBinding? GetBinding(string actionId);

    bool TryResolve(
        ShortcutGesture gesture,
        ShortcutScope scope,
        bool isTextInputFocused,
        bool isModalOpen,
        out ShortcutResolution? resolution);

    Result<int> LoadOverridesJson(string json);
    string ExportOverridesJson();
    void ResetToDefaults();
}
