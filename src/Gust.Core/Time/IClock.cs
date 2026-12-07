using System.Runtime.InteropServices;

namespace Gust.Core.Time;

public interface IClock
{
    TimeSpan Now { get; }
    DateTimeOffset UtcNow { get; }
}

/// <summary>
/// Now comes from (exported by kernelbase.dll, not kernel32.dll) QueryUnbiasedInterruptTimePrecise, which does not count time the PC
/// spends asleep or hibernated, so ages never jump across a sleep. Never use Stopwatch.
/// </summary>
public sealed class SystemClock : IClock
{
    [DllImport("kernelbase.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryUnbiasedInterruptTimePrecise(out ulong unbiasedInterruptTimePrecise);

    public TimeSpan Now
    {
        get
        {
            if (!QueryUnbiasedInterruptTimePrecise(out var ticks))
                throw new InvalidOperationException("QueryUnbiasedInterruptTimePrecise failed.");
            return TimeSpan.FromTicks(checked((long)ticks)); // 100 ns units == TimeSpan ticks
        }
    }

    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}
