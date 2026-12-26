namespace WaveStudio.Core.Common;

public readonly record struct TimeUs(long Value) : IComparable<TimeUs>
{
    public const long MicrosecondsPerMillisecond = 1_000L;
    public const long MicrosecondsPerSecond = 1_000_000L;

    public static TimeUs Zero => new(0);

    public static TimeUs FromSeconds(double seconds) =>
        new((long)Math.Round(seconds * MicrosecondsPerSecond, MidpointRounding.AwayFromZero));

    public static TimeUs FromMilliseconds(double milliseconds) =>
        new((long)Math.Round(milliseconds * MicrosecondsPerMillisecond, MidpointRounding.AwayFromZero));

    public static TimeUs FromFrame(long frameIndex, int fps) => new(FrameToUs(frameIndex, fps));

    public double ToSeconds() => Value / (double)MicrosecondsPerSecond;

    public double ToMilliseconds() => Value / (double)MicrosecondsPerMillisecond;

    public long ToFrame(int fps) => UsToFrame(Value, fps);

    public TimeUs Clamp(TimeUs min, TimeUs max) =>
        Value < min.Value ? min : (Value > max.Value ? max : this);

    public string FormatTimecode() => Format(Value);

    public int CompareTo(TimeUs other) => Value.CompareTo(other.Value);

    public static long FrameToUs(long frameIndex, int fps)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(fps);
        return (frameIndex * MicrosecondsPerSecond) / fps;
    }

    public static long UsToFrame(long timeUs, int fps)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(fps);
        return (timeUs * fps) / MicrosecondsPerSecond;
    }

    public static string Format(long timeUs)
    {
        bool negative = timeUs < 0;
        long absUs = negative ? -timeUs : timeUs;
        long totalMs = absUs / MicrosecondsPerMillisecond;
        long ms = totalMs % 1_000;
        long totalSec = totalMs / 1_000;
        long sec = totalSec % 60;
        long totalMin = totalSec / 60;
        long min = totalMin % 60;
        long hours = totalMin / 60;

        string prefix = negative ? "-" : string.Empty;
        return hours > 0
            ? $"{prefix}{hours:D2}:{min:D2}:{sec:D2}.{ms:D3}"
            : $"{prefix}{min:D2}:{sec:D2}.{ms:D3}";
    }

    public static TimeUs operator +(TimeUs left, TimeUs right) => new(checked(left.Value + right.Value));
    public static TimeUs operator -(TimeUs left, TimeUs right) => new(checked(left.Value - right.Value));
    public static bool operator <(TimeUs left, TimeUs right) => left.Value < right.Value;
    public static bool operator <=(TimeUs left, TimeUs right) => left.Value <= right.Value;
    public static bool operator >(TimeUs left, TimeUs right) => left.Value > right.Value;
    public static bool operator >=(TimeUs left, TimeUs right) => left.Value >= right.Value;
}
