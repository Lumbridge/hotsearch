namespace HotSearch;

/// <summary>A value of a search parameter.</summary>
public abstract record SearchValue
{
    // Only the types of this library derive from it, so that the writers and the checks know every kind.
    private protected SearchValue()
    {
    }

    internal abstract void IsClosed();
}

/// <summary>A string or URI value.</summary>
/// <param name="Text">The text.</param>
public sealed record TextValue(string Text) : SearchValue
{
    internal override void IsClosed()
    {
    }
}

/// <summary>A number or date value, with an optional prefix.</summary>
/// <param name="Prefix">The comparison prefix, or null.</param>
/// <param name="Literal">The number or date as written.</param>
public sealed record OrderedValue(Prefix? Prefix, string Literal) : SearchValue
{
    internal override void IsClosed()
    {
    }
}

/// <summary>A token value.</summary>
/// <param name="System">The code system. Null: not stated. Empty: explicitly no system.</param>
/// <param name="Code">The code, or null for any code in the system.</param>
public sealed record TokenValue(string? System, string? Code) : SearchValue
{
    internal override void IsClosed()
    {
    }
}

/// <summary>An identifier of a type, for <c>:of-type</c>: <c>system|code|value</c>.</summary>
/// <param name="System">The system of the identifier type code.</param>
/// <param name="Code">The identifier type code.</param>
/// <param name="Value">The identifier value.</param>
public sealed record TypedIdentifierValue(string System, string Code, string Value) : SearchValue
{
    internal override void IsClosed()
    {
    }
}

/// <summary>A quantity value: <c>[prefix]number|system|unit</c>.</summary>
/// <param name="Prefix">The comparison prefix, or null.</param>
/// <param name="Number">The number as written.</param>
/// <param name="System">The unit system, or null.</param>
/// <param name="Unit">The unit code, or null.</param>
public sealed record QuantityValue(Prefix? Prefix, string Number, string? System, string? Unit) : SearchValue
{
    internal override void IsClosed()
    {
    }
}

/// <summary>A reference by id, with an optional type and version.</summary>
/// <param name="Type">The resource type, or null.</param>
/// <param name="Id">The resource id.</param>
/// <param name="Version">The version id, or null.</param>
public sealed record ReferenceValue(string? Type, string Id, string? Version) : SearchValue
{
    internal override void IsClosed()
    {
    }
}

/// <summary>A reference by absolute URL, with an optional version.</summary>
/// <param name="Url">The URL.</param>
/// <param name="Version">The version, or null.</param>
public sealed record UrlReferenceValue(string Url, string? Version) : SearchValue
{
    internal override void IsClosed()
    {
    }
}

/// <summary>A composite value, whose parts are joined with <c>$</c>.</summary>
/// <param name="Parts">The parts.</param>
public sealed record CompositeValue(ValueList<SearchValue> Parts) : SearchValue
{
    internal override void IsClosed()
    {
    }
}

/// <summary>A position for the <c>near</c> parameter.</summary>
/// <param name="Latitude">The latitude as written.</param>
/// <param name="Longitude">The longitude as written.</param>
/// <param name="Distance">The distance, or null.</param>
/// <param name="Units">The distance units, or null.</param>
public sealed record NearValue(string Latitude, string Longitude, string? Distance, string? Units) : SearchValue
{
    internal override void IsClosed()
    {
    }
}

/// <summary>A <c>true</c> or <c>false</c> value, such as for <c>:missing</c>.</summary>
/// <param name="Value">The value.</param>
public sealed record BooleanValue(bool Value) : SearchValue
{
    internal override void IsClosed()
    {
    }
}
