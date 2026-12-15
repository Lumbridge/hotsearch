namespace HotSearch.Query;

/// <summary>The query spelling of modifiers and prefixes, in both directions.</summary>
internal static class SyntaxNames
{
    private static readonly (Modifier Modifier, string Name)[] Modifiers =
    [
        (Modifier.Missing, "missing"),
        (Modifier.Exact, "exact"),
        (Modifier.Contains, "contains"),
        (Modifier.Text, "text"),
        (Modifier.Not, "not"),
        (Modifier.Above, "above"),
        (Modifier.Below, "below"),
        (Modifier.In, "in"),
        (Modifier.NotIn, "not-in"),
        (Modifier.OfType, "of-type"),
        (Modifier.Identifier, "identifier"),
        (Modifier.CodeText, "code-text"),
        (Modifier.TextAdvanced, "text-advanced"),
    ];

    private static readonly (Prefix Prefix, string Name)[] Prefixes =
    [
        (Prefix.Eq, "eq"),
        (Prefix.Ne, "ne"),
        (Prefix.Gt, "gt"),
        (Prefix.Lt, "lt"),
        (Prefix.Ge, "ge"),
        (Prefix.Le, "le"),
        (Prefix.Sa, "sa"),
        (Prefix.Eb, "eb"),
        (Prefix.Ap, "ap"),
    ];

    public static string ModifierName(Modifier modifier)
    {
        foreach (var (m, name) in Modifiers)
        {
            if (m == modifier)
            {
                return name;
            }
        }

        throw new ArgumentOutOfRangeException(nameof(modifier), modifier, "Unknown modifier.");
    }

    /// <summary>The modifier with this name. Names are case-sensitive.</summary>
    public static Modifier? ParseModifier(string name)
    {
        foreach (var (m, n) in Modifiers)
        {
            if (n == name)
            {
                return m;
            }
        }

        return null;
    }

    public static string PrefixName(Prefix? prefix)
    {
        if (prefix is null)
        {
            return string.Empty;
        }

        foreach (var (p, name) in Prefixes)
        {
            if (p == prefix)
            {
                return name;
            }
        }

        throw new ArgumentOutOfRangeException(nameof(prefix), prefix, "Unknown prefix.");
    }

    /// <summary>The prefix with this name. Names are case-sensitive.</summary>
    public static Prefix? ParsePrefix(string name)
    {
        foreach (var (p, n) in Prefixes)
        {
            if (n == name)
            {
                return p;
            }
        }

        return null;
    }
}
