namespace HotSearch;

/// <summary>
/// A request for counts or averages over groups of records, as in <c>how many patients by gender</c>. Only SQL
/// output can answer it.
/// </summary>
/// <param name="Groups">What to group by, in order. It can be empty for a single row of measures.</param>
/// <param name="Measures">What to compute for each group, in order.</param>
/// <param name="Top">The number of groups to keep, largest first. Null keeps all of them.</param>
public sealed record Breakdown(ValueList<Grouping> Groups, ValueList<Measure> Measures, int? Top);

/// <summary>One thing to group by.</summary>
/// <param name="Code">The search parameter whose values make the groups.</param>
/// <param name="Part">The part of a date to group by. Null when the parameter is not a date or the whole value is used.</param>
/// <param name="System">The code system to group codes by. Null means every system.</param>
public sealed record Grouping(string Code, DatePart? Part, string? System);

/// <summary>One number to compute for each group.</summary>
/// <param name="Kind">What to compute.</param>
/// <param name="Code">The search parameter whose values are measured. Null for <see cref="MeasureKind.Count"/>.</param>
/// <param name="UnitSystem">The system of a unit that the sentence names. Null when none is named.</param>
/// <param name="Unit">The unit that the sentence names. Null when none is named. Alone it matches the code or the unit text.</param>
public sealed record Measure(MeasureKind Kind, string? Code, string? UnitSystem = null, string? Unit = null);

/// <summary>The part of a date that a group is made from.</summary>
public enum DatePart
{
    /// <summary>The year.</summary>
    Year,

    /// <summary>The year and month.</summary>
    Month,

    /// <summary>The whole day.</summary>
    Day,
}

/// <summary>What a measure computes.</summary>
public enum MeasureKind
{
    /// <summary>The number of records.</summary>
    Count,

    /// <summary>The mean of the values.</summary>
    Average,

    /// <summary>The lowest value.</summary>
    Smallest,

    /// <summary>The highest value.</summary>
    Largest,
}
