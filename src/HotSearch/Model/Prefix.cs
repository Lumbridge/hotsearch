namespace HotSearch;

/// <summary>A comparison prefix on a number, date or quantity value, such as the <c>gt</c> in <c>gt5</c>.</summary>
public enum Prefix
{
    /// <summary><c>eq</c>, equal.</summary>
    Eq,

    /// <summary><c>ne</c>, not equal.</summary>
    Ne,

    /// <summary><c>gt</c>, greater than.</summary>
    Gt,

    /// <summary><c>lt</c>, less than.</summary>
    Lt,

    /// <summary><c>ge</c>, greater than or equal.</summary>
    Ge,

    /// <summary><c>le</c>, less than or equal.</summary>
    Le,

    /// <summary><c>sa</c>, starts after.</summary>
    Sa,

    /// <summary><c>eb</c>, ends before.</summary>
    Eb,

    /// <summary><c>ap</c>, approximately.</summary>
    Ap,
}
