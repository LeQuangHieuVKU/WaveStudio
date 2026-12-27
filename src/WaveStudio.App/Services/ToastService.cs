using WaveStudio.ViewModels.Services;

namespace WaveStudio.App.Services;

public sealed class ToastService : IToastService
{
    public event EventHandler<ToastMessage>? ToastPublished;

    public void ShowInfo(string title, string? details = null) =>
        Publish(ToastSeverity.Info, title, details);

    public void ShowSuccess(string title, string? details = null) =>
        Publish(ToastSeverity.Success, title, details);

    public void ShowWarning(string title, string? details = null) =>
        Publish(ToastSeverity.Warning, title, details);

    public void ShowError(string title, string? details = null) =>
        Publish(ToastSeverity.Error, title, details);

    private void Publish(ToastSeverity severity, string title, string? details)
    {
        ToastPublished?.Invoke(
            this,
            new ToastMessage(Guid.NewGuid(), severity, title, details, DateTimeOffset.UtcNow));
    }
}
