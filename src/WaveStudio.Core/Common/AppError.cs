namespace WaveStudio.Core.Common;

public enum ErrorCategory
{
    UserRecoverable,
    MediaMissing,
    HardwareUnavailable,
    ExternalToolError,
    DataCorruption,
    InternalBug
}

public sealed record AppError(
    ErrorCategory Category,
    string Code,
    string Message,
    string? Details = null,
    string? Remediation = null)
{
    public static AppError UserRecoverable(string code, string message, string? details = null, string? remediation = null) =>
        new(ErrorCategory.UserRecoverable, code, message, details, remediation);

    public static AppError MediaMissing(string code, string message, string? details = null, string? remediation = null) =>
        new(ErrorCategory.MediaMissing, code, message, details, remediation);

    public static AppError HardwareUnavailable(string code, string message, string? details = null, string? remediation = null) =>
        new(ErrorCategory.HardwareUnavailable, code, message, details, remediation);

    public static AppError ExternalToolError(string code, string message, string? details = null, string? remediation = null) =>
        new(ErrorCategory.ExternalToolError, code, message, details, remediation);

    public static AppError DataCorruption(string code, string message, string? details = null, string? remediation = null) =>
        new(ErrorCategory.DataCorruption, code, message, details, remediation);

    public static AppError InternalBug(string code, string message, string? details = null, string? remediation = null) =>
        new(ErrorCategory.InternalBug, code, message, details, remediation);
}
