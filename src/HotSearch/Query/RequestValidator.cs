using HotSearch.Definitions;

namespace HotSearch.Query;

/// <summary>
/// Checks a <see cref="SearchRequest"/> against the definitions of its version: types, parameters, modifiers, prefixes,
/// values, includes and result options. A <see cref="RawCriterion"/> is not checked.
/// </summary>
internal static class RequestValidator
{
    private static readonly string[] NoSystemTypes = ["ContactPoint", "uri", "boolean"];
    private static readonly string[] TrueOrFalse = ["true", "false"];

    /// <summary>Checks a request.</summary>
    /// <param name="request">The request.</param>
    /// <param name="definitions">The definitions of the request's version.</param>
    /// <returns>The problems, in a stable order. Each has position 0 and length 0, which means the whole request.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="ArgumentException">The definitions are for another version.</exception>
    public static IReadOnlyList<Message> Validate(SearchRequest request, FhirDefinitions definitions) =>
        [.. ValidateWithSources(request, definitions).Select(m => m.Message)];

    /// <summary>Checks a request, and says which criterion, and which part of it, each message is about.</summary>
    /// <returns>The same messages as <see cref="Validate"/>, in the same order, each with its source.</returns>
    /// <param name="request">The request.</param>
    /// <param name="definitions">The definitions of the request's version.</param>
    /// <param name="strict">
    /// True for the translator: a difference between the types searched that FHIR allows, but that would make the text
    /// mean something else on some of them, is an error (R111).
    /// </param>
    /// <param name="forQuery">True when the output is a FHIR query. A breakdown is then an error, as no query can ask it.</param>
    internal static IReadOnlyList<(Message Message, MessageSource Source)> ValidateWithSources(
        SearchRequest request, FhirDefinitions definitions, bool strict = false, bool forQuery = true)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(definitions);
        if (request.Version != definitions.Version)
        {
            throw new ArgumentException($"The request is {request.Version} but the definitions are {definitions.Version}.", nameof(definitions));
        }

        return new Checker(request, definitions, strict, forQuery).Run().AsReadOnly();
    }

    private sealed class Checker(SearchRequest request, FhirDefinitions definitions, bool strict, bool forQuery)
    {
        private readonly List<(Message Message, MessageSource Source)> _messages = [];
        private readonly VersionRules _rules = definitions.Rules;
        private readonly string _version = SearchPaths.VersionName(definitions.Version);

        // The known types of the scope; empty means any type.
        private IReadOnlyList<string> _types = [];

        // What the next message is about: the index in request.Criteria (-1 for the whole request) and the part.
        private MessageSource _source = MessageSource.Whole;

        public List<(Message Message, MessageSource Source)> Run()
        {
            if (!CheckScope())
            {
                return _messages;
            }

            var parameters = request.Criteria.OfType<ParameterCriterion>().ToList();
            for (var i = 0; i < request.Criteria.Count; i++)
            {
                if (request.Criteria[i] is ParameterCriterion criterion)
                {
                    _source = new MessageSource(i, MessagePart.Name);
                    CheckCriterion(criterion);
                }
                else if (request.Criteria[i] is FilterCriterion filter)
                {
                    _source = new MessageSource(i, MessagePart.Whole);
                    foreach (var problem in FilterChecks.Check(filter.Expression, _types, definitions))
                    {
                        _messages.Add((new Message(problem.Severity, problem.Code, problem.Text, 0, 0, problem.Suggestions), _source));
                    }
                }
            }

            _source = MessageSource.Whole;

            CheckMissingWithValue(parameters);
            CheckNeverMatches();
            CheckHasAfterChain(parameters);
            if (parameters.Where(c => c is { Code: "_query", Steps.Count: 0 }).Sum(c => c.Values.Count) > 1)
            {
                Error(MessageCodes.OneQueryOnly, "A search can use only one named query (_query).");
            }

            foreach (var include in request.Includes)
            {
                CheckInclude(include);
            }

            if (request.Includes.Count > 0 && request.Options.Summary == "text")
            {
                Error(MessageCodes.IncludeWithSummaryText, "_summary=text cannot be used with _include or _revinclude.");
            }

            if (request.Includes.Count > 0 && request.Options.Summary == "count")
            {
                Warning(MessageCodes.IncludeWithCount, "A count returns no resources, only how many match, so the include brings in nothing.");
            }

            CheckOptions(request.Options);
            return _messages;
        }

        // False when the scope type is not known, so nothing else can be checked.
        private bool CheckScope()
        {
            switch (request.Scope)
            {
                case TypeScope type:
                    if (!IsType(type.ResourceType))
                    {
                        UnknownResource(type.ResourceType);
                        return false;
                    }

                    break;
                case AllTypesScope all:
                    foreach (var name in all.Types.Where(t => !IsType(t)))
                    {
                        UnknownResource(name);
                    }

                    if (all.Types.Count > 0 && !all.Types.Any(IsType))
                    {
                        return false;
                    }

                    break;
                case CompartmentScope compartment:
                    if (!SearchPaths.IsCompartment(compartment.Compartment, definitions))
                    {
                        Error(MessageCodes.NotACompartment, $"{compartment.Compartment} is not a compartment in {_version}.");
                        return false;
                    }

                    if (!ValueReader.IsId(compartment.Id))
                    {
                        Error(MessageCodes.BadId, "An id is 1 to 64 letters, digits, hyphens and full stops.");
                    }

                    // A null type is [base]/[Compartment]/[id]/*, which is in every version (R110).
                    if (compartment.ResourceType is null)
                    {
                        break;
                    }

                    if (!IsType(compartment.ResourceType))
                    {
                        UnknownResource(compartment.ResourceType);
                        return false;
                    }
                    else if (!definitions.IsInCompartment(compartment.Compartment, compartment.ResourceType))
                    {
                        Error(MessageCodes.NotInCompartment, $"The {compartment.Compartment} compartment cannot contain {compartment.ResourceType}.");
                    }

                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(request), request.Scope, "Unknown search scope.");
            }

            _types = SearchPaths.ScopeTypes(request.Scope, definitions);
            return true;
        }

        private void CheckCriterion(ParameterCriterion criterion)
        {
            var first = criterion.Steps.Count == 0 ? criterion.Code : (criterion.Steps[0] as ChainStep)?.Code;
            if (first is not null)
            {
                CheckShared(first);
            }

            var current = _types;
            for (var i = 0; i < criterion.Steps.Count; i++)
            {
                switch (criterion.Steps[i])
                {
                    case HasStep has:
                        if (!IsType(has.SourceType))
                        {
                            UnknownResource(has.SourceType);
                            return;
                        }

                        if (definitions.Find(has.SourceType, has.ReferenceCode) is not { } link)
                        {
                            UnknownParameter(has.ReferenceCode, [has.SourceType]);
                            return;
                        }

                        if (link.Type != ParameterType.Reference
                            || (current.Count > 0 && !current.Any(t => link.Targets.Contains(t))))
                        {
                            Error(MessageCodes.NoLink, $"{has.SourceType}.{has.ReferenceCode} cannot refer to {string.Join(" or ", current)}.");
                        }

                        current = [has.SourceType];
                        break;
                    case ChainStep chain:
                        if (ReadBy(current, chain.Code, criterion.Steps, i) is not { } step)
                        {
                            return;
                        }

                        if (step.Parameter is not { } reference)
                        {
                            UnknownParameter(chain.Code, current);
                            return;
                        }

                        if (reference.Type != ParameterType.Reference)
                        {
                            Error(MessageCodes.ChainNeedsReference, $"{chain.Code} is not a reference, so it cannot be chained.");
                            return;
                        }

                        var targets = SearchPaths.Targets(current, chain.Code, definitions);
                        if (chain.TargetType is { } target)
                        {
                            if (!IsType(target))
                            {
                                UnknownResource(target);
                                return;
                            }

                            if (targets.Count > 0 && !targets.Contains(target))
                            {
                                Error(MessageCodes.NotATarget, $"{chain.Code} cannot refer to {target}.");
                            }

                            current = [target];
                        }
                        else
                        {
                            var next = targets.Count > 0 ? targets : definitions.ResourceTypes;
                            var nextCode = i + 1 < criterion.Steps.Count ? (criterion.Steps[i + 1] as ChainStep)?.Code : criterion.Code;
                            if (nextCode is not null)
                            {
                                _source = _source with { Step = i };
                                CheckChainTarget(chain.Code, nextCode, targets, next);
                                _source = _source with { Step = -1 };
                            }

                            current = next;
                        }

                        break;
                    default:
                        throw new ArgumentOutOfRangeException(nameof(criterion), criterion.Steps[i], "Unknown path step.");
                }
            }

            // Several types of the search, or the types that a chain with no type can lead to.
            var several = criterion.Steps.Count == 0 && current.Count > 1;
            if (ReadBy(current, criterion.Code, criterion.Steps, criterion.Steps.Count) is not { } read)
            {
                return;
            }

            // A type that lacks the parameter is an error of CheckShared; the types are compared only when all have it.
            var parameter = read.Parameter;
            several = several && read.Shared;
            if (parameter is null)
            {
                UnknownParameter(criterion.Code, current);
                return;
            }

            if (criterion.Modifier is { } modifier && !_rules.Allows(modifier, parameter))
            {
                Error(MessageCodes.ModifierNotAllowed, $":{SyntaxNames.ModifierName(modifier)} cannot be used on {criterion.Code} in {_version}.");
            }

            _source = _source with { Part = MessagePart.Value };
            foreach (var value in criterion.Values)
            {
                CheckValue(value, parameter, criterion.Modifier);
                if (several)
                {
                    CheckEachType(value, criterion.Code, criterion.Modifier, current);
                }
            }

            if (criterion.Modifier == Modifier.Not && criterion.Values.Count > 1)
            {
                _source = _source with { Part = MessagePart.Whole };
                Warning(
                    MessageCodes.NotWithList,
                    $"{criterion.Code}:not with several values matches a resource that lacks any one of them, which is almost every resource. Give each value its own {criterion.Code}:not.");
            }
        }

        // The parameter as the types at a point of the path read it, and whether all of them do. The types of the search
        // must agree (R111), and so must those that a chain with no type leads to and that have it (R132). Null after a
        // problem when they do not: FHIR allows it, and each type reads the value its own way, but the translator does not.
        private (ParameterDefinition? Parameter, bool Shared)? ReadBy(IReadOnlyList<string> types, string code, ValueList<PathStep> steps, int before)
        {
            var chain = before > 0 ? steps[before - 1] as ChainStep : null;
            if (types.Count > 1 && (before == 0 || chain is { TargetType: null }))
            {
                var shared = SearchPaths.Shared(types, code, definitions, every: before == 0);
                if (shared.Parameter is { } parameter)
                {
                    return (parameter, true);
                }

                if (shared.Difference is { } difference)
                {
                    if (chain is null)
                    {
                        Problem(strict, MessageCodes.NotSharedByTypes, $"{difference} Each type reads the value its own way.");
                    }
                    else
                    {
                        _source = _source with { Step = before - 1 };
                        Problem(
                            strict,
                            MessageCodes.ChainTargetUnclear,
                            $"{chain.Code} can refer to several types. {difference} Name the type.",
                            SearchPaths.Naming(chain.Code, types, code, definitions));
                        _source = _source with { Step = -1 };
                    }

                    return null;
                }
            }

            return (SearchPaths.Find(types, code, definitions), false);
        }

        // The first parameter of a criterion must be on every type of the search, or common when there is no type.
        private void CheckShared(string code)
        {
            if (_types.Count == 0)
            {
                if (SearchPaths.Find(_types, code, definitions) is { } parameter && !SearchPaths.IsCommon(parameter))
                {
                    Error(MessageCodes.NotSharedByTypes, $"A search of all types can use only the parameters that every type has. {code} is not one.");
                }

                return;
            }

            var lacking = _types.Where(t => definitions.Find(t, code) is null).Order(StringComparer.Ordinal).ToList();
            if (lacking.Count > 0 && lacking.Count < _types.Count)
            {
                Error(MessageCodes.NotSharedByTypes, $"{code} is not a parameter of {string.Join(", ", lacking)}. Every type of the search must have it.");
            }
        }

        private void CheckChainTarget(string code, string nextCode, IReadOnlyList<string> targets, IReadOnlyList<string> next)
        {
            var plain = code.Replace("-", string.Empty, StringComparison.Ordinal);
            if (targets.Any(t => string.Equals(t, plain, StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }

            // When the types read it differently, ReadBy says so.
            var having = next.Where(t => definitions.Find(t, nextCode) is not null).ToList();
            if (having.Count >= 2 && SearchPaths.Shared(next, nextCode, definitions, every: false).Difference is null)
            {
                Warning(
                    MessageCodes.ChainTargetUnclear,
                    $"{code} can refer to {having.Count} types that have {nextCode}: {string.Join(", ", having)}. Name the type if only one is meant.",
                    [.. having.Take(Suggestions.Limit).Select(t => $"{code}:{t}")]);
            }
        }

        private void CheckValue(SearchValue value, ParameterDefinition parameter, Modifier? modifier)
        {
            switch (value)
            {
                case TokenValue token:
                    if (parameter.Type == ParameterType.Token && token.System is not null && parameter.ElementTypes.Count > 0
                        && parameter.ElementTypes.All(t => NoSystemTypes.Contains(t, StringComparer.Ordinal)))
                    {
                        Error(
                            MessageCodes.PipeNotAllowed,
                            $"{parameter.Code} is a {string.Join(" or ", parameter.ElementTypes)}, which has no system, so the value cannot have a | in it. Write \\| for a | in the value.");
                    }

                    if (parameter.Codes.Count > 0 && modifier is null or Modifier.Not && token.Code is not null
                        && !parameter.Codes.Contains(token.Code, StringComparer.Ordinal))
                    {
                        Error(
                            MessageCodes.UnknownCode,
                            $"\"{token.Code}\" is not a code of {parameter.Code}. The codes are {string.Join(", ", parameter.Codes)}.",
                            Suggestions.For(token.Code, parameter.Codes));
                    }

                    // A true-or-false element is checked as a code of a fixed list is.
                    if (parameter.Type == ParameterType.Token && modifier is null or Modifier.Not && token is { System: null, Code: { } code }
                        && parameter.ElementTypes is [_, ..] && parameter.ElementTypes.All(t => t == "boolean") && !TrueOrFalse.Contains(code, StringComparer.Ordinal))
                    {
                        Error(MessageCodes.UnknownCode, $"{parameter.Code} is true or false, so it takes only those values.", Suggestions.For(code, TrueOrFalse));
                    }

                    break;
                case OrderedValue ordered:
                    CheckPrefix(ordered.Prefix, parameter);
                    if (parameter.Type == ParameterType.Date && !ValueReader.IsDate(ordered.Literal))
                    {
                        Error(MessageCodes.BadDate, $"\"{ordered.Literal}\" is not a FHIR date.");
                    }
                    else if (parameter.Type == ParameterType.Number && !ValueReader.IsNumber(ordered.Literal))
                    {
                        Error(MessageCodes.BadNumber, $"\"{ordered.Literal}\" is not a number.");
                    }

                    break;
                case QuantityValue quantity:
                    CheckPrefix(quantity.Prefix, parameter);
                    if (!ValueReader.IsNumber(quantity.Number))
                    {
                        Error(MessageCodes.BadNumber, $"\"{quantity.Number}\" is not a number.");
                    }

                    break;
                case ReferenceValue reference:
                    if (!ValueReader.IsId(reference.Id))
                    {
                        Error(MessageCodes.BadId, $"\"{reference.Id}\" is not an id. An id is 1 to 64 letters, digits, hyphens and full stops.");
                    }

                    if (reference.Type is { } type)
                    {
                        if (!IsType(type))
                        {
                            UnknownResource(type);
                        }
                        else if (parameter.Type == ParameterType.Reference && parameter.Targets.Count > 0 && !parameter.Targets.Contains(type))
                        {
                            Warning(MessageCodes.NotATarget, $"{parameter.Code} cannot refer to {type}, so this value matches nothing.");
                        }
                    }

                    break;
                case TextValue text:
                    if (parameter.Type == ParameterType.Uri && modifier is Modifier.Above or Modifier.Below
                        && text.Text.StartsWith("urn:", StringComparison.OrdinalIgnoreCase))
                    {
                        Error(MessageCodes.UrnNotAllowed, ":above and :below work on URLs, not URNs.");
                    }

                    break;
                case CompositeValue composite:
                    if (composite.Parts.Count != parameter.Components.Count)
                    {
                        Error(MessageCodes.BadComposite, $"{parameter.Code} takes {parameter.Components.Count} parts joined with $.");
                        break;
                    }

                    for (var i = 0; i < composite.Parts.Count; i++)
                    {
                        if (definitions.Find(parameter.Resource, parameter.Components[i].Code) is { } component)
                        {
                            CheckValue(composite.Parts[i], component, null);
                        }
                    }

                    break;
                case NearValue near:
                    if (ValueReader.NearProblem(near) is { } problem)
                    {
                        Error(MessageCodes.BadNear, problem);
                    }

                    break;
            }
        }

        // R111: a code or a reference type that some of the types searched cannot match. A code gives a warning that
        // names them; a reference type gives a warning, or an error for the translator, which must not write it.
        private void CheckEachType(SearchValue value, string code, Modifier? modifier, IReadOnlyList<string> types)
        {
            var sorted = types.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(t => (Type: t, Parameter: definitions.Find(t, code)!)).ToList();
            switch (value)
            {
                case TokenValue { Code: { } token } when modifier is null or Modifier.Not:
                    var without = sorted.Where(s => s.Parameter.Codes.Count > 0 && !s.Parameter.Codes.Contains(token, StringComparer.Ordinal)).Select(s => s.Type).ToList();
                    if (without.Count > 0 && without.Count < sorted.Count)
                    {
                        Warning(
                            MessageCodes.CannotMatchOnType,
                            $"\"{token}\" is not a code of {code} on {string.Join(", ", without)}, so {(without.Count == 1 ? "that type" : "those types")} cannot match it.");
                    }

                    break;
                case ReferenceValue { Type: { } type } when IsType(type):
                    var cannot = sorted.Where(s => s.Parameter.Targets.Count > 0 && !s.Parameter.Targets.Contains(type)).Select(s => s.Type).ToList();
                    if (cannot.Count > 0 && cannot.Count < sorted.Count)
                    {
                        Problem(
                            strict,
                            MessageCodes.NotATarget,
                            $"{code} on {string.Join(", ", cannot)} cannot refer to {type}, so {(cannot.Count == 1 ? "that type" : "those types")} cannot match it.");
                    }

                    break;
            }
        }

        // An error for the translator, which must write only what every type reads the same way; else a warning.
        private void Problem(bool error, string code, string text, IReadOnlyList<string>? suggestions = null)
        {
            if (error)
            {
                Error(code, text, suggestions ?? []);
            }
            else
            {
                Warning(code, text, suggestions ?? []);
            }
        }

        private void CheckPrefix(Prefix? prefix, ParameterDefinition parameter)
        {
            if (prefix is not null && !_rules.AllowsPrefix(parameter.Type))
            {
                Error(MessageCodes.PrefixNotAllowed, $"{parameter.Code} is not a number, date or quantity, so it cannot take a prefix such as gt.");
            }
        }

        private void CheckMissingWithValue(List<ParameterCriterion> criteria)
        {
            // Each _has can match another resource, so one with a value and one with none can both be true.
            foreach (var group in criteria.Where(c => !c.Steps.Any(s => s is HasStep)).GroupBy(c => (c.Steps, c.Code)))
            {
                if (group.Any(c => c.Modifier == Modifier.Missing && c.Values.Contains(new BooleanValue(true)))
                    && group.Any(c => c.Modifier != Modifier.Missing))
                {
                    Warning(MessageCodes.MissingWithValue, $"{group.Key.Code}:missing=true and a value for {group.Key.Code} together match nothing.");
                }
            }
        }

        // R149: the search pages of STU3 and R4 describe _has at the start of a name and before another _has; that of R5
        // also after a chain, as in patient._has:Group:member:_id. One warning for the request.
        private void CheckHasAfterChain(List<ParameterCriterion> criteria)
        {
            if (definitions.Version < FhirVersion.R5 && criteria.Any(c => c.Steps.SkipWhile(s => s is HasStep).Any(s => s is HasStep)))
            {
                Warning(
                    MessageCodes.HasAfterChain,
                    $"The query has a _has after a chained parameter. {_version} does not describe that, so a server may refuse it.");
            }
        }

        // R45: criteria of a parameter that does not repeat, which together can never match.
        private void CheckNeverMatches()
        {
            foreach (var (index, steps, code) in NeverMatches.Find(request.Criteria, NotRepeated))
            {
                _source = new MessageSource(index, MessagePart.Whole);
                Warning(
                    MessageCodes.NeverMatches,
                    steps.Count == 0
                        ? $"These conditions on {code} can never match together: a resource has only one {code}."
                        : $"These conditions on {string.Concat(steps.Select(s => ((ChainStep)s).Code + "."))}{code} can never match together: each link of the chain leads to one resource, which has only one {code}.");
            }

            _source = MessageSource.Whole;
        }

        // The parameter of the first type, when every type of the search has it and none repeats it. Through a chain (A8),
        // every link must not repeat, since a link that can repeat can lead to two resources; a type that has no such link
        // or parameter matches neither condition, so only the others count, and they must agree on the kind of value.
        private ParameterDefinition? NotRepeated(IReadOnlyList<PathStep> steps, string code)
        {
            if (steps.Count == 0)
            {
                var own = _types.Select(t => definitions.Find(t, code)).ToList();
                return own.Count > 0 && own.All(p => p is { Repeats: false }) ? own[0] : null;
            }

            var types = _types;
            foreach (var chain in steps.Cast<ChainStep>())
            {
                var links = types.Select(t => definitions.Find(t, chain.Code)).OfType<ParameterDefinition>().ToList();
                if (links.Count == 0 || !links.All(l => l is { Type: ParameterType.Reference, Repeats: false }))
                {
                    return null;
                }

                types = chain.TargetType is { } target ? [target] : SearchPaths.Targets(types, chain.Code, definitions);
            }

            var found = types.Select(t => definitions.Find(t, code)).OfType<ParameterDefinition>().ToList();
            return found.Count > 0 && found.All(p => !p.Repeats && p.Type == found[0].Type && p.ElementTypes.SequenceEqual(found[0].ElementTypes))
                ? found[0]
                : null;
        }

        private void CheckInclude(Include include)
        {
            if (include.SourceType is null)
            {
                if (include.Code != "*" || include.TargetType is not null)
                {
                    Error(MessageCodes.BadValue, "An include needs a source type, such as Observation:subject.");
                }
                else if (!_rules.AllowsFullIncludeWildcard)
                {
                    Error(MessageCodes.NotInVersion, $"An include of * alone is in R5, not {_version}. Use Type:*.");
                }

                return;
            }

            if (!IsType(include.SourceType))
            {
                UnknownResource(include.SourceType);
                return;
            }

            // Without :iterate, an include starts from the records that the search finds.
            if (!include.Reverse && !include.Iterate && _types.Count > 0 && !_types.Contains(include.SourceType, StringComparer.Ordinal))
            {
                Warning(
                    MessageCodes.IncludeOfOtherType,
                    "This include starts from a type that the search does not find, so it includes nothing. Start it from a type that is searched, or add :iterate to start from what another include brings in.");
            }

            if (include.Code == "*")
            {
                return;
            }

            if (definitions.Find(include.SourceType, include.Code) is not { } parameter)
            {
                UnknownParameter(include.Code, [include.SourceType]);
                return;
            }

            if (parameter.Type != ParameterType.Reference)
            {
                Error(MessageCodes.IncludeNeedsReference, $"{include.SourceType}:{include.Code} is not a reference, so it cannot be included.");
                return;
            }

            if (include.TargetType is { } target)
            {
                if (!IsType(target))
                {
                    UnknownResource(target);
                }
                else if (parameter.Targets.Count > 0 && !parameter.Targets.Contains(target))
                {
                    Error(MessageCodes.NotATarget, $"{include.SourceType}:{include.Code} cannot refer to {target}.");
                }
            }
        }

        private void CheckOptions(ResultOptions options)
        {
            if (forQuery && options.Breakdown is not null)
            {
                Error(MessageCodes.BreakdownNeedsSql, "A FHIR query cannot count or average by group. SQL output can answer this.");
            }

            foreach (var key in options.Sort)
            {
                CheckSortKey(key);
            }

            if (options.Count < 0)
            {
                Error(MessageCodes.BadOptionValue, "_count cannot be negative.");
            }

            if (options.MaxResults is { } max && HasOption("_maxresults") && max < 0)
            {
                Error(MessageCodes.BadOptionValue, "_maxresults cannot be negative.");
            }

            CheckChoice("_summary", options.Summary, ["true", "text", "data", "count", "false"]);
            if (options.Total is not null && HasOption("_total"))
            {
                CheckChoice("_total", options.Total, ["none", "estimate", "accurate"]);
            }

            CheckChoice("_contained", options.Contained, ["true", "false", "both"]);
            CheckChoice("_containedType", options.ContainedType, ["container", "contained"]);
            if (options.Graph is not null)
            {
                HasOption("_graph");
            }

            if (options.Score is not null)
            {
                HasOption("_score");
            }

            if (_types.Count > 0)
            {
                foreach (var element in options.Elements)
                {
                    CheckElement(element);
                }
            }
        }

        private void CheckSortKey(SortKey key)
        {
            if (key.Code == "_score")
            {
                // Sort by relevance: every version's search page says "To sort by relevance, use _score".
            }
            else if (SearchPaths.Find(_types, key.Code, definitions) is not { } parameter)
            {
                UnknownParameter(key.Code, _types);
            }
            else if (_types.Count == 0 ? !SearchPaths.IsCommon(parameter) : _types.Any(t => definitions.Find(t, key.Code) is null))
            {
                Error(MessageCodes.NotSharedByTypes, $"_sort by {key.Code} needs a parameter that every type of the search has.");
            }

            if (key.Modifier is { } modifier && !(modifier == Modifier.Text && definitions.Version >= FhirVersion.R5))
            {
                Error(MessageCodes.ModifierNotAllowed, $"_sort can take only :text, and only in R5. :{SyntaxNames.ModifierName(modifier)} is not allowed.");
            }
        }

        private void CheckElement(string element)
        {
            var dot = element.IndexOf('.', StringComparison.Ordinal);
            var types = dot < 0 ? _types : [element[..dot]];
            var name = dot < 0 ? element : element[(dot + 1)..];
            if (!types.Any(t => definitions.RootElements(t).Contains(name, StringComparer.Ordinal)))
            {
                Error(
                    MessageCodes.UnknownElement,
                    $"{element} is not an element of {string.Join(" or ", types)}. Element names are case-sensitive, such as birthDate.",
                    Suggestions.For(name, types.SelectMany(definitions.RootElements)));
            }
        }

        private void CheckChoice(string name, string? value, string[] allowed)
        {
            if (value is not null && !allowed.Contains(value, StringComparer.Ordinal))
            {
                Error(MessageCodes.BadOptionValue, $"{name} takes {string.Join(", ", allowed)}.", Suggestions.For(value, allowed));
            }
        }

        // True when the version has the option; else adds an error.
        private bool HasOption(string name)
        {
            if (_rules.HasParameter(name))
            {
                return true;
            }

            var other = SearchPaths.OtherVersionWith(name, definitions.Version);
            Error(MessageCodes.NotInVersion, $"{name} is in {(other is { } v ? SearchPaths.VersionName(v) : "another version")}, not {_version}.");
            return false;
        }

        private bool IsType(string name) => SearchPaths.IsType(name, definitions);

        private void UnknownResource(string name) =>
            Error(MessageCodes.UnknownResource, $"{name} is not a resource type in {_version}.", Suggestions.For(name, definitions.ResourceTypes));

        private void UnknownParameter(string code, IReadOnlyList<string> types)
        {
            var problem = NameReader.UnknownCode(code, types, definitions);
            _messages.Add((new Message(problem.Severity, problem.Code, problem.Text, 0, 0, problem.Suggestions), _source));
        }

        private void Error(string code, string text, IReadOnlyList<string>? suggestions = null) =>
            _messages.Add((new Message(Severity.Error, code, text, 0, 0, suggestions ?? []), _source));

        private void Warning(string code, string text, IReadOnlyList<string>? suggestions = null) =>
            _messages.Add((new Message(Severity.Warning, code, text, 0, 0, suggestions ?? []), _source));
    }
}

/// <summary>The part of a criterion that a validator message is about.</summary>
internal enum MessagePart
{
    /// <summary>The whole criterion.</summary>
    Whole,

    /// <summary>The parameter name, with its path and modifier.</summary>
    Name,

    /// <summary>The values.</summary>
    Value,
}

/// <summary>What a validator message is about.</summary>
/// <param name="Criterion">The index in <see cref="SearchRequest.Criteria"/>, or -1 for the whole request.</param>
/// <param name="Part">The part of the criterion.</param>
/// <param name="Step">The index of the step of the path, or -1 when the message is not about one.</param>
internal readonly record struct MessageSource(int Criterion, MessagePart Part, int Step = -1)
{
    /// <summary>The whole request.</summary>
    public static MessageSource Whole { get; } = new(-1, MessagePart.Whole);
}
