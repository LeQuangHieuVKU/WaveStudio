using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WaveStudio.Core.Ai;
using WaveStudio.Core.Models;

namespace WaveStudio.ViewModels.Dialogs;

public sealed partial class AiAssistantDialogViewModel : ObservableObject
{
    private readonly Project _project;

    public AiAssistantDialogViewModel(Project project, AiAudioProfile profile)
    {
        _project = project ?? throw new ArgumentNullException(nameof(project));
        Profile = profile ?? throw new ArgumentNullException(nameof(profile));
        Proposals = LocalAiAssistant.GenerateProposals(project, profile);
        _selectedProposal = Proposals.FirstOrDefault();
        RevalidateSelected();
    }

    public AiAudioProfile Profile { get; }
    public IReadOnlyList<AiProposal> Proposals { get; }

    public string AudioSummaryText =>
        $"Local Profile: ~{Profile.EstimatedBpm:F0} BPM  |  {Profile.BeatCount} beats  |  Bass {Profile.AverageBass:P0} / Mid {Profile.AverageMid:P0} / Treble {Profile.AverageTreble:P0}";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedActions))]
    [NotifyCanExecuteChangedFor(nameof(ApproveCommand))]
    private AiProposal? _selectedProposal;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApproveCommand))]
    private bool _isSchemaValid;

    [ObservableProperty]
    private string _validationStatusText = "Schema Valid";

    public IReadOnlyList<AiProposalAction> SelectedActions => SelectedProposal?.Actions ?? [];

    public bool IsApproved { get; private set; }

    public event EventHandler<bool>? RequestClose;

    partial void OnSelectedProposalChanged(AiProposal? value) => RevalidateSelected();

    private void RevalidateSelected()
    {
        AiProposalValidationResult result = AiProposalValidator.Validate(SelectedProposal, _project);
        IsSchemaValid = result.IsValid;
        ValidationStatusText = result.IsValid
            ? "Schema Validated (Non-destructive, Single Undo)"
            : $"Validation Blocked: {string.Join("; ", result.Errors)}";
        ApproveCommand.NotifyCanExecuteChanged();
    }

    private bool CanApprove() => SelectedProposal is not null && IsSchemaValid;

    [RelayCommand(CanExecute = nameof(CanApprove))]
    private void Approve()
    {
        IsApproved = true;
        RequestClose?.Invoke(this, true);
    }

    [RelayCommand]
    private void Cancel()
    {
        IsApproved = false;
        RequestClose?.Invoke(this, false);
    }
}
