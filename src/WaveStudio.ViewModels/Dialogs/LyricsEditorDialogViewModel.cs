using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WaveStudio.Core.Common;
using WaveStudio.Core.Lyrics;
using WaveStudio.ViewModels.Services;

namespace WaveStudio.ViewModels.Dialogs;

public sealed partial class EditableLyricCue : ObservableObject
{
    public EditableLyricCue(long startUs, long endUs, string text)
    {
        _startUs = Math.Max(0, startUs);
        _endUs = Math.Max(_startUs + 200_000, endUs);
        _text = text;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StartDisplay))]
    private long _startUs;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EndDisplay))]
    private long _endUs;

    [ObservableProperty]
    private string _text;

    public string StartDisplay => TimeUs.Format(StartUs);
    public string EndDisplay => TimeUs.Format(EndUs);

    public LyricCue ToCue() => new(StartUs, Math.Max(StartUs + 200_000, EndUs), Text.Trim());
}

public sealed partial class LyricsEditorDialogViewModel : ObservableObject
{
    private readonly Func<long> _getPlayheadUs;
    private readonly IFilePickerService? _filePicker;

    public LyricsEditorDialogViewModel(
        IEnumerable<LyricCue> initialCues,
        Func<long> getPlayheadUs,
        IFilePickerService? filePicker = null,
        string trackName = "Lyrics")
    {
        _getPlayheadUs = getPlayheadUs ?? (() => 0L);
        _filePicker = filePicker;
        _trackName = string.IsNullOrWhiteSpace(trackName) ? "Lyrics" : trackName;

        foreach (LyricCue cue in initialCues.OrderBy(c => c.StartUs))
        {
            Cues.Add(new EditableLyricCue(cue.StartUs, cue.EndUs, cue.Text));
        }

        _selectedCue = Cues.FirstOrDefault();
    }

    public ObservableCollection<EditableLyricCue> Cues { get; } = [];

    [ObservableProperty] private string _trackName;
    [ObservableProperty] private EditableLyricCue? _selectedCue;
    [ObservableProperty] private string _statusNote = "Add lines, import .lrc/.srt, or stamp the current playhead to time-sync.";

    public bool IsConfirmed { get; private set; }
    public event EventHandler<bool>? RequestClose;

    public IReadOnlyList<LyricCue> BuildResultCues() =>
        Cues.Where(c => !string.IsNullOrWhiteSpace(c.Text))
            .OrderBy(c => c.StartUs)
            .Select(c => c.ToCue())
            .ToList();

    [RelayCommand]
    private void AddLine()
    {
        long start = Cues.Count > 0 ? Cues[^1].EndUs : Math.Max(0, _getPlayheadUs());
        EditableLyricCue cue = new(start, start + 3_000_000, "New lyric line");
        Cues.Add(cue);
        SelectedCue = cue;
        StatusNote = $"Added line at {cue.StartDisplay}.";
    }

    [RelayCommand]
    private void RemoveSelectedLine()
    {
        if (SelectedCue is null) return;
        int idx = Cues.IndexOf(SelectedCue);
        Cues.Remove(SelectedCue);
        SelectedCue = Cues.Count > 0 ? Cues[Math.Clamp(idx, 0, Cues.Count - 1)] : null;
    }

    [RelayCommand]
    private void StampPlayhead()
    {
        if (SelectedCue is null) return;
        long now = Math.Max(0, _getPlayheadUs());
        int idx = Cues.IndexOf(SelectedCue);
        SelectedCue.StartUs = now;
        if (SelectedCue.EndUs <= now + 200_000)
        {
            SelectedCue.EndUs = now + 3_000_000;
        }
        if (idx > 0 && Cues[idx - 1].StartUs < now)
        {
            Cues[idx - 1].EndUs = Math.Max(Cues[idx - 1].StartUs + 200_000, now);
        }
        StatusNote = $"Stamped start to {SelectedCue.StartDisplay}.";
        if (idx + 1 < Cues.Count)
        {
            SelectedCue = Cues[idx + 1];
        }
    }

    [RelayCommand]
    private void ImportFile()
    {
        if (_filePicker is null) return;
        string? file = _filePicker.PickFile("Import Lyrics (.lrc, .srt)", "Lyrics Files (*.lrc;*.srt)|*.lrc;*.srt|All Files (*.*)|*.*");
        if (string.IsNullOrWhiteSpace(file) || !File.Exists(file)) return;

        IReadOnlyList<LyricCue> parsed = LyricsParser.Parse(file, File.ReadAllText(file));
        if (parsed.Count == 0)
        {
            StatusNote = "No valid timed lines found in selected file.";
            return;
        }

        Cues.Clear();
        foreach (LyricCue cue in parsed)
        {
            Cues.Add(new EditableLyricCue(cue.StartUs, cue.EndUs, cue.Text));
        }

        SelectedCue = Cues.FirstOrDefault();
        TrackName = $"Lyrics - {Path.GetFileNameWithoutExtension(file)}";
        StatusNote = $"Loaded {parsed.Count} lines from {Path.GetFileName(file)}.";
    }

    [RelayCommand]
    private void ExportSrt()
    {
        if (_filePicker is null) return;
        IReadOnlyList<LyricCue> cues = BuildResultCues();
        if (cues.Count == 0)
        {
            StatusNote = "Nothing to export.";
            return;
        }

        string? outPath = _filePicker.PickSaveFile("Export SRT Subtitles", "SubRip (*.srt)|*.srt", $"{TrackName}.srt");
        if (string.IsNullOrWhiteSpace(outPath)) return;

        File.WriteAllText(outPath, LyricsParser.ExportToSrt(cues));
        StatusNote = $"Exported {cues.Count} cues to {Path.GetFileName(outPath)}.";
    }

    [RelayCommand]
    private void Apply()
    {
        IsConfirmed = true;
        RequestClose?.Invoke(this, true);
    }

    [RelayCommand]
    private void Cancel()
    {
        IsConfirmed = false;
        RequestClose?.Invoke(this, false);
    }
}
