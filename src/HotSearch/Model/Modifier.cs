namespace HotSearch;

/// <summary>
/// A search modifier, the part after the colon in a parameter name. A resource type used as a modifier, such as
/// <c>subject:Patient</c>, is not in this list: it is part of a typed value.
/// </summary>
public enum Modifier
{
    /// <summary><c>:missing</c>, matches resources that have or do not have a value.</summary>
    Missing,

    /// <summary><c>:exact</c>, a string that matches in full and in case.</summary>
    Exact,

    /// <summary><c>:contains</c>, a string or URI that has the value anywhere.</summary>
    Contains,

    /// <summary><c>:text</c>, a match on the text of the value.</summary>
    Text,

    /// <summary><c>:not</c>, a token that does not match.</summary>
    Not,

    /// <summary><c>:above</c>, matches the code or URL and what is above it.</summary>
    Above,

    /// <summary><c>:below</c>, matches the code or URL and what is below it.</summary>
    Below,

    /// <summary><c>:in</c>, a code in a value set.</summary>
    In,

    /// <summary><c>:not-in</c>, a code that is not in a value set.</summary>
    NotIn,

    /// <summary><c>:of-type</c>, an identifier of a given type.</summary>
    OfType,

    /// <summary><c>:identifier</c>, the identifier of the referred resource.</summary>
    Identifier,

    /// <summary><c>:code-text</c>, a match on the text of a code (R5).</summary>
    CodeText,

    /// <summary><c>:text-advanced</c>, a full-text match (R5).</summary>
    TextAdvanced,
}
