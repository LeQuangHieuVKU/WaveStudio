namespace WaveStudio.Core.Common;

public readonly struct Result<T>
{
    private readonly T? _value;

    private Result(T value)
    {
        IsSuccess = true;
        _value = value;
        Error = null;
    }

    private Result(AppError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        IsSuccess = false;
        _value = default;
        Error = error;
    }

    public bool IsSuccess { get; }

    public bool IsFailure => !IsSuccess;

    public T Value => IsSuccess
        ? _value!
        : throw new InvalidOperationException($"Cannot access Value on a failed Result ({Error?.Code}: {Error?.Message}).");

    public AppError? Error { get; }

    public static Result<T> Ok(T value) => new(value);

    public static Result<T> Fail(AppError error) => new(error);

    public static Result<T> Fail(
        ErrorCategory category,
        string code,
        string message,
        string? details = null,
        string? remediation = null) =>
        new(new AppError(category, code, message, details, remediation));

    public Result<TOut> Map<TOut>(Func<T, TOut> mapper)
    {
        ArgumentNullException.ThrowIfNull(mapper);
        return IsSuccess ? Result<TOut>.Ok(mapper(_value!)) : Result<TOut>.Fail(Error!);
    }

    public Result<TOut> Bind<TOut>(Func<T, Result<TOut>> binder)
    {
        ArgumentNullException.ThrowIfNull(binder);
        return IsSuccess ? binder(_value!) : Result<TOut>.Fail(Error!);
    }

    public T GetValueOrDefault(T fallback) => IsSuccess ? _value! : fallback;
}
