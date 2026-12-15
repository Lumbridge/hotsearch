using HotSearch.Definitions;
using HotSearch.Query;

namespace HotSearch.English;

// Links to other resources. For now only "for patient 23", which uses the parameter named after the type. The general
// link rules replace LinkClause.
internal sealed partial class EnglishParser
{
    private IEnumerable<(Draft Draft, int Next)> LinkClause(Draft draft, int position, bool afterConnector)
    {
        if (!IsWord(position, "for"))
        {
            yield break;
        }

        var nounStart = position + 1;
        if (nounStart == _tokens.Count)
        {
            Fail(nounStart, Specific, Error(MessageCodes.Incomplete, "Say what the resources are for, such as \"for patient 23\".", position, nounStart));
            yield break;
        }

        foreach (var (type, idStart) in _vocabulary.Resources.Match(_tokens, nounStart))
        {
            if (ParameterNamedAfter(draft, type) is not { } parameter)
            {
                Fail(nounStart, Specific, Error(
                    MessageCodes.UnknownParameter,
                    $"{string.Join(" and ", draft.Types)} has no {type} parameter.",
                    nounStart,
                    idStart));
                continue;
            }

            if (idStart == _tokens.Count)
            {
                Fail(idStart, Specific, Error(MessageCodes.MissingValue, $"Give the id of the {type}.", idStart - 1, idStart));
                continue;
            }

            if (IdToken(idStart) is not { } token || ReadId(type, token, idStart) is not { } reference)
            {
                continue;
            }

            var next = idStart + 1;
            var result = draft;
            if (IsWordAsId(reference))
            {
                var plural = _vocabulary.Resources.Plural(type);
                result = result.Add(Message(
                    Severity.Warning,
                    MessageCodes.WordUsedAsId,
                    $"\"{token.Text}\" is used as the id of a {type}. To find {plural} by name, write \"{plural} named {token.Text}\".",
                    nounStart,
                    next,
                    [$"{plural} named {Original(idStart, next)}"]));
            }

            var reader = new ItemReader(parameter, null, false) { LinkType = type };
            yield return (Criterion(result, parameter.Code, ValueParse.One(reference, idStart, token), position, nounStart, idStart, reader), next);
        }
    }

    // The reference parameter whose code is the type name, ignoring hyphens and case, such as patient for Patient.
    private ParameterDefinition? ParameterNamedAfter(Draft draft, string type)
    {
        if (draft.Types.Count == 0)
        {
            return null;
        }

        var code = _vocabulary.Definitions.ParametersFor(draft.Types[0])
            .Where(p => p.Type == ParameterType.Reference && p.Targets.Contains(type))
            .Select(p => p.Code)
            .FirstOrDefault(c => string.Equals(c.Replace("-", string.Empty, StringComparison.Ordinal), type, StringComparison.OrdinalIgnoreCase));
        return code is null ? null : FindParameter(draft, code);
    }

    // An id, or Type/id where the type is the one named.
    private ReferenceValue? ReadId(string type, Token token, int position)
    {
        var text = token.Text;
        var slash = text.IndexOf('/', StringComparison.Ordinal);
        var (valueType, id) = slash < 0 ? (null, text) : (text[..slash], text[(slash + 1)..]);
        if ((valueType is null || valueType == type) && ValueReader.IsId(id))
        {
            return new ReferenceValue(valueType, id, null);
        }

        Fail(position, Specific, Error(
            MessageCodes.BadId,
            $"\"{text}\" is not an id of a {type}. An id is 1 to 64 letters, digits, hyphens and full stops.",
            position,
            position + 1));
        return null;
    }
}
