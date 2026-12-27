namespace WaveStudio.ViewModels.Services;

public enum ToastSeverity
{
    Info,
    Success,
    Warning,
    Error
}

public sealed record ToastMessage(
    Guid Id,
    ToastSeverity Severity,
    string Title,
    string? Details,
    DateTimeOffset CreatedAtUtc);

public interface IToastService
{
    event EventHandler<ToastMessage>? ToastPublished;

    void ShowInfo(string title, string? details = null);
    void ShowSuccess(string title, string? details = null);
    void ShowWarning(string title, string? details = null);
    void ShowError(string title, string? details = null);
}
