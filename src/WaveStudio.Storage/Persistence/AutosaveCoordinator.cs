using WaveStudio.Core.Abstractions;
using WaveStudio.Core.Common;
using WaveStudio.Core.Models;

namespace WaveStudio.Storage.Persistence;

public sealed class AutosaveCoordinator : IDisposable
{
    private readonly IAtomicProjectSaver _saver;
    private readonly Func<bool> _isDirtyProvider;
    private readonly Func<(string ProjectDir, Project Project)?> _activeProjectProvider;
    private readonly Lock _gate = new();
    private Timer? _timer;
    private TimeSpan _interval;
    private bool _disposed;

    public AutosaveCoordinator(
        IAtomicProjectSaver saver,
        Func<bool> isDirtyProvider,
        Func<(string ProjectDir, Project Project)?> activeProjectProvider,
        TimeSpan? interval = null)
    {
        _saver = saver ?? throw new ArgumentNullException(nameof(saver));
        _isDirtyProvider = isDirtyProvider ?? throw new ArgumentNullException(nameof(isDirtyProvider));
        _activeProjectProvider = activeProjectProvider ?? throw new ArgumentNullException(nameof(activeProjectProvider));
        _interval = interval ?? TimeSpan.FromSeconds(30);
    }

    public event EventHandler<Result<string>>? AutosaveCompleted;

    public DateTimeOffset? LastAutosaveUtc { get; private set; }

    public void Start()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _timer?.Dispose();
            _timer = new Timer(_ => TryAutosaveNow(), null, _interval, _interval);
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            _timer?.Dispose();
            _timer = null;
        }
    }

    public void UpdateInterval(TimeSpan interval)
    {
        if (interval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(interval), "Autosave interval must be positive.");
        }

        lock (_gate)
        {
            _interval = interval;
            _timer?.Change(_interval, _interval);
        }
    }

    /// <summary>
    /// Writes project.autosave.json ONLY when dirty; never touches project.json or Backups/.
    /// Returns true if an autosave write succeeded.
    /// </summary>
    public bool TryAutosaveNow()
    {
        lock (_gate)
        {
            if (_disposed || !_isDirtyProvider())
            {
                return false;
            }

            (string ProjectDir, Project Project)? active = _activeProjectProvider();
            if (active is null || string.IsNullOrWhiteSpace(active.Value.ProjectDir))
            {
                return false;
            }

            Result<string> result = _saver.SaveAutosave(active.Value.ProjectDir, active.Value.Project);
            if (result.IsSuccess)
            {
                LastAutosaveUtc = DateTimeOffset.UtcNow;
            }

            AutosaveCompleted?.Invoke(this, result);
            return result.IsSuccess;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _timer?.Dispose();
            _timer = null;
        }
    }
}
