using WaveStudio.Core.Commands;
using WaveStudio.Core.Models;

namespace WaveStudio.ViewModels.Commands;

public sealed class UpdateCanvasSettingsCommand : IUndoableCommand
{
    private readonly Project _project;
    private readonly CanvasPreset _oldPreset;
    private readonly int _oldFps;
    private readonly CanvasPreset _newPreset;
    private readonly int _newFps;
    private readonly Action? _onChanged;

    public UpdateCanvasSettingsCommand(
        Project project,
        CanvasPreset newPreset,
        int newFps,
        Action? onChanged = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (newFps is not (30 or 60))
        {
            throw new ArgumentOutOfRangeException(nameof(newFps), newFps, "MVP canvas FPS must be 30 or 60.");
        }

        _project = project;
        _oldPreset = project.Canvas.AspectPreset;
        _oldFps = project.Canvas.Fps;
        _newPreset = newPreset;
        _newFps = newFps;
        _onChanged = onChanged;

        Description = _oldPreset != _newPreset
            ? $"Change Canvas Preset to {FormatPreset(_newPreset)}"
            : $"Change Canvas FPS to {_newFps}";
    }

    public string Description { get; }

    public void Execute()
    {
        _project.SwitchCanvasPreset(_newPreset);
        _project.Canvas.Fps = _newFps;
        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
        _onChanged?.Invoke();
    }

    public void Undo()
    {
        _project.SwitchCanvasPreset(_oldPreset);
        _project.Canvas.Fps = _oldFps;
        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
        _onChanged?.Invoke();
    }

    private static string FormatPreset(CanvasPreset preset) => preset switch
    {
        CanvasPreset.Landscape16x9 => "16:9",
        CanvasPreset.Portrait9x16 => "9:16",
        CanvasPreset.Square1x1 => "1:1",
        _ => preset.ToString()
    };
}

public sealed class RenameProjectCommand : IUndoableCommand
{
    private readonly Project _project;
    private readonly string _oldName;
    private readonly string _newName;
    private readonly Action? _onChanged;

    public RenameProjectCommand(Project project, string newName, Action? onChanged = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentException.ThrowIfNullOrWhiteSpace(newName);

        _project = project;
        _oldName = project.Name;
        _newName = newName.Trim();
        _onChanged = onChanged;
        Description = $"Rename Project to '{_newName}'";
    }

    public string Description { get; }

    public void Execute()
    {
        _project.Name = _newName;
        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
        _onChanged?.Invoke();
    }

    public void Undo()
    {
        _project.Name = _oldName;
        _project.UpdatedAtUtc = DateTimeOffset.UtcNow;
        _onChanged?.Invoke();
    }
}
