using HotSearch.Definitions;

namespace HotSearch.Query;

/// <summary>A parameter name that was read: its path, code and modifier, and the definition of the code.</summary>
/// <param name="Steps">The chains and reverse chains.</param>
/// <param name="Code">The parameter code.</param>
/// <param name="Modifier">The modifier, or null.</param>
/// <param name="TypeModifier">A resource type written as a modifier, such as Patient in <c>subject:Patient</c>, or null.</param>
/// <param name="Definition">The definition of the code, on the type the path reaches.</param>
internal sealed record ReadName(
    ValueList<PathStep> Steps, string Code, Modifier? Modifier, string? TypeModifier, ParameterDefinition Definition);

/// <summary>Why a name could not be read.</summary>
internal sealed record NameProblem(Severity Severity, string Code, string Text, IReadOnlyList<string> Suggestions);

/// <summary>
/// Reads a parameter name: chains (<c>code[:Type].</c>) and reverse chains (<c>_has:Type:reference:</c>) in any order,
/// then the last code with its modifier. Only R5 describes a reverse chain after a chain, but it is read in every version
/// (R149).
/// </summary>
internal static class NameReader
{
    private const string Has = "_has:";

    /// <summary>Reads a name. The scope types are where the name starts; empty means any type.</summary>
    public static (ReadName? Name, NameProblem? Problem) Read(string name, IReadOnlyList<string> scopeTypes, FhirDefinitions definitions)
    {
        var steps = new List<PathStep>();
        var types = scopeTypes;
        var start = 0;
        while (true)
        {
            if (string.CompareOrdinal(name, start, Has, 0, Has.Length) == 0)
            {
                var typeEnd = End(name, ':', start + Has.Length);
                var referenceEnd = End(name, ':', typeEnd + 1);
                if (referenceEnd + 1 >= name.Length || typeEnd == start + Has.Length || referenceEnd == typeEnd + 1)
                {
                    return Bad("A reverse chain is _has:Type:reference:parameter.");
                }

                var (source, reference) = (name[(start + Has.Length)..typeEnd], name[(typeEnd + 1)..referenceEnd]);
                if (!SearchPaths.IsType(source, definitions))
                {
                    return UnknownType(source, definitions);
                }

                if (definitions.Find(source, reference) is null)
                {
                    return UnknownParameter(reference, [source], definitions);
                }

                steps.Add(new HasStep(source, reference));
                types = [source];
                start = referenceEnd + 1;
                continue;
            }

            var dot = End(name, '.', start);
            if (dot == name.Length)
            {
                break;
            }

            if (!TrySplit(name[start..dot], out var code, out var suffix))
            {
                return Bad("A chain is reference[:Type].parameter, with nothing empty.");
            }

            if (Differs(types, code, steps, definitions) is { } unclear)
            {
                return (null, unclear);
            }

            if (SearchPaths.Find(types, code, definitions) is not { } parameter)
            {
                return UnknownParameter(code, types, definitions);
            }

            string? target = null;
            if (suffix is not null)
            {
                if (SearchPaths.IsType(suffix, definitions))
                {
                    target = suffix;
                }
                else if (suffix == "identifier")
                {
                    return Error(
                        MessageCodes.ChainThroughIdentifier,
                        $"{code}:identifier matches an identifier, not a resource, so it cannot be chained. Name a resource type, such as {code}:Patient.");
                }
                else if (SyntaxNames.ParseModifier(suffix) is not null)
                {
                    return Error(MessageCodes.ModifierNotAllowed, $"A chain step can name a resource type, not the modifier :{suffix}.");
                }
                else
                {
                    return UnknownType(suffix, definitions);
                }
            }

            if (parameter.Type != ParameterType.Reference)
            {
                return Error(MessageCodes.ChainNeedsReference, $"{code} is not a reference, so it cannot be chained.");
            }

            steps.Add(new ChainStep(code, target));
            types = target is not null ? [target] : SearchPaths.Targets(types, code, definitions);
            start = dot + 1;
        }

        if (!TrySplit(name[start..], out var last, out var modifierText) || last == "_has")
        {
            return Bad("The parameter name is not complete.");
        }

        // On several types, the parameter as all of them read it (R111); after a chain with no type, as those of its
        // types read it that have it (R132).
        if (Differs(types, last, steps, definitions) is { } different)
        {
            return (null, different);
        }

        var definition = IsOfSeveral(types, steps)
            ? SearchPaths.Shared(types, last, definitions, every: steps.Count == 0).Parameter ?? SearchPaths.Find(types, last, definitions)
            : SearchPaths.Find(types, last, definitions);

        if (definition is null)
        {
            return UnknownParameter(last, types, definitions);
        }

        Modifier? modifier = null;
        string? typeModifier = null;
        if (modifierText is not null)
        {
            if (SyntaxNames.ParseModifier(modifierText) is { } parsed)
            {
                modifier = parsed;
            }
            else if (SearchPaths.IsType(modifierText, definitions))
            {
                if (definition.Type != ParameterType.Reference)
                {
                    return Error(MessageCodes.ModifierNotAllowed, $"{last} is not a reference, so it cannot take a resource type.");
                }

                typeModifier = modifierText;
            }
            else if (char.IsAsciiLetterUpper(modifierText[0]))
            {
                // Read as a misspelt resource type, as in a chain step.
                return UnknownType(modifierText, definitions);
            }
            else
            {
                return Error(MessageCodes.UnknownModifier, $":{modifierText} is not a FHIR modifier or a resource type.");
            }
        }

        return (new ReadName([.. steps], last, modifier, typeModifier, definition), null);
    }

    // True when a name at this point of the path can be on several types: those of the search, or those that a chain with
    // no type leads to.
    private static bool IsOfSeveral(IReadOnlyList<string> types, List<PathStep> steps) =>
        types.Count > 1 && (steps.Count == 0 || steps[^1] is ChainStep { TargetType: null });

    // The warning when the types read a parameter differently: a value cannot be read for all of them, so the parameter
    // is passed on as it is. Null when they agree, and when a type lacks it, which is another problem or none.
    private static NameProblem? Differs(
        IReadOnlyList<string> types, string code, List<PathStep> steps, FhirDefinitions definitions)
    {
        if (!IsOfSeveral(types, steps)
            || SearchPaths.Shared(types, code, definitions, every: steps.Count == 0).Difference is not { } difference)
        {
            return null;
        }

        const string PassedOn = "The parameter is passed on as it is.";
        return steps.Count == 0
            ? new NameProblem(Severity.Warning, MessageCodes.NotSharedByTypes, $"{difference} {PassedOn}", [])
            : new NameProblem(
                Severity.Warning,
                MessageCodes.ChainTargetUnclear,
                $"{((ChainStep)steps[^1]).Code} can refer to several types. {difference} {PassedOn}",
                SearchPaths.Naming(((ChainStep)steps[^1]).Code, types, code, definitions));
    }

    // The position of the next character that ends a part of the name, or the length of the name.
    private static int End(string name, char mark, int from) =>
        from < name.Length && name.IndexOf(mark, from) is >= 0 and var at ? at : name.Length;

    private static bool TrySplit(string segment, out string code, out string? suffix)
    {
        var parts = segment.Split(':');
        code = parts[0];
        suffix = parts.Length == 2 ? parts[1] : null;
        return parts.Length <= 2 && code.Length > 0 && suffix is not { Length: 0 };
    }

    private static (ReadName?, NameProblem?) Bad(string text) => Error(MessageCodes.BadName, text);

    private static (ReadName?, NameProblem?) Error(string code, string text) => (null, new NameProblem(Severity.Error, code, text, []));

    private static (ReadName?, NameProblem?) UnknownType(string type, FhirDefinitions definitions) =>
        (null, new NameProblem(
            Severity.Warning,
            MessageCodes.UnknownParameter,
            $"{type} is not a resource type in {SearchPaths.VersionName(definitions.Version)}. The parameter is passed on as it is.",
            Suggestions.For(type, definitions.ResourceTypes)));

    /// <summary>The warning for a code that the types do not have.</summary>
    /// <param name="code">The code.</param>
    /// <param name="types">The types; empty for any type.</param>
    /// <param name="definitions">The definitions.</param>
    /// <param name="passedOn">What is passed on as it is: the parameter, or the filter for a name inside <c>_filter</c>.</param>
    public static NameProblem UnknownCode(string code, IReadOnlyList<string> types, FhirDefinitions definitions, string passedOn = "parameter")
    {
        var version = SearchPaths.VersionName(definitions.Version);
        if (SearchPaths.OtherVersionWith(code, definitions.Version) is { } other)
        {
            return new NameProblem(
                Severity.Warning,
                MessageCodes.NotInVersion,
                $"{code} is in {SearchPaths.VersionName(other)}, not {version}. The {passedOn} is passed on as it is.",
                []);
        }

        var where = types.Count switch
        {
            0 => "any resource type",
            1 => types[0],
            _ => string.Join(" or ", types),
        };
        return new NameProblem(
            Severity.Warning,
            MessageCodes.UnknownParameter,
            $"{code} is not a search parameter of {where} in {version}. The {passedOn} is passed on as it is.",
            Suggestions.For(code, SearchPaths.Codes(types, definitions)));
    }

    private static (ReadName?, NameProblem?) UnknownParameter(string code, IReadOnlyList<string> types, FhirDefinitions definitions) =>
        (null, UnknownCode(code, types, definitions));
}
