using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WaveStudio.Core.Common;
using WaveStudio.Core.Timeline;

namespace WaveStudio.ViewModels.Dialogs;

public sealed record FullTrackAdjustmentRow(
    string TrackName,
    string ClipName,
    string ChangeText,
    bool HasWarning,
    string? WarningMessage);

public sealed partial class ReplaceAudioDialogViewModel : ObservableObject
{
    public ReplaceAudioDialogViewModel(ReplaceAudioPlan plan)
    {
        Plan = plan ?? throw new ArgumentNullException(nameof(plan));

        Adjustments = plan.FullTrackAdjustments
            .Select(a => new FullTrackAdjustmentRow(
                TrackName: a.TrackName,
                ClipName: a.ClipName,
                ChangeText: $"{TimeUs.Format(a.OldDurationUs)} -> {TimeUs.Format(a.NewDurationUs)}",
                HasWarning: a.StartsAfterNewAudioEnd,
                WarningMessage: a.WarningMessage))
            .ToArray();
    }

    public ReplaceAudioPlan Plan { get; }
    public string NewAudioName => Plan.NewAudioAsset.DisplayName;
    public string OldDurationDisplay => TimeUs.Format(Plan.OldDurationUs);
    public string NewDurationDisplay => TimeUs.Format(Plan.NewDurationUs);

    public string WorkAreaChangeSummary =>
        $"Work Area: {TimeUs.Format(Plan.OldWorkAreaStartUs)} - {TimeUs.Format(Plan.OldWorkAreaEndUs)}  ->  " +
        $"{TimeUs.Format(Plan.NewWorkAreaStartUs)} - {TimeUs.Format(Plan.NewWorkAreaEndUs)}";

    public IReadOnlyList<FullTrackAdjustmentRow> Adjustments { get; }
    public bool HasAdjustments => Adjustments.Count > 0;
    public bool HasWarnings => Plan.HasWarnings;

    public string UntouchedFixedSummary => Plan.UntouchedFixedDurationClipCount == 1
        ? "1 Fixed-Duration / manual clip (including timed effects, intros, outros) will remain untouched."
        : $"{Plan.UntouchedFixedDurationClipCount} Fixed-Duration / manual clips (including timed effects, intros, outros) will remain untouched.";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOptionASelected))]
    [NotifyPropertyChangedFor(nameof(IsOptionBSelected))]
    private ReplaceAudioMode _selectedMode = ReplaceAudioMode.AutoAdjustFullTrackAndWorkArea;

    public bool IsOptionASelected
    {
        get => SelectedMode == ReplaceAudioMode.AutoAdjustFullTrackAndWorkArea;
        set
        {
            if (value)
            {
                SelectedMode = ReplaceAudioMode.AutoAdjustFullTrackAndWorkArea;
            }
        }
    }

    public bool IsOptionBSelected
    {
        get => SelectedMode == ReplaceAudioMode.KeepExistingTimings;
        set
        {
            if (value)
            {
                SelectedMode = ReplaceAudioMode.KeepExistingTimings;
            }
        }
    }

    public bool IsConfirmed { get; private set; }

    public event EventHandler<bool>? RequestClose;

    [RelayCommand]
    private void Confirm()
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
