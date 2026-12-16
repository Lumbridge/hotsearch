namespace HotSearch.Demo.Tests;

/// <summary>A clock that always gives 2026-12-15T09:00Z, in UTC.</summary>
internal sealed class FixedClock : TimeProvider
{
    public static FixedClock Default { get; } = new();

    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

    public override DateTimeOffset GetUtcNow() => new(2026, 12, 15, 9, 0, 0, TimeSpan.Zero);
}
