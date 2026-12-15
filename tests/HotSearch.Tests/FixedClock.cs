namespace HotSearch.Tests;

/// <summary>A clock that always gives one time, in a time zone of the test's choice (UTC by default).</summary>
internal sealed class FixedClock(DateTimeOffset now, TimeZoneInfo? zone = null) : TimeProvider
{
    /// <summary>The clock of the English tests: 2026-12-15T09:00Z, in UTC.</summary>
    public static FixedClock Default { get; } = new(new DateTimeOffset(2026, 12, 15, 9, 0, 0, TimeSpan.Zero));

    public override TimeZoneInfo LocalTimeZone => zone ?? TimeZoneInfo.Utc;

    public override DateTimeOffset GetUtcNow() => now.ToUniversalTime();
}
