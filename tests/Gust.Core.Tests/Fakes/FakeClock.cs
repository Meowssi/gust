using Gust.Core.Time;

namespace Gust.Core.Tests.Fakes;

public sealed class FakeClock : IClock
{
    public TimeSpan Now { get; private set; } = TimeSpan.FromHours(1);
    public DateTimeOffset UtcNow { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public void Advance(TimeSpan by)
    {
        Now += by;
        UtcNow += by;
    }
}
