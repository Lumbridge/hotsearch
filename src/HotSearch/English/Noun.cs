using HotSearch.Definitions;

namespace HotSearch.English;

/// <summary>The words that brought a noun into the text. A noun after <c>and</c> has the form of the one it is parallel to.</summary>
internal enum NounForm
{
    /// <summary>The subject of the search.</summary>
    Subject,

    /// <summary><c>with an observation</c>, <c>having observations</c>, <c>who have an observation</c>.</summary>
    With,

    /// <summary><c>for patients</c>, <c>for a patient</c>.</summary>
    For,

    /// <summary><c>whose subject is a patient</c>, <c>whose subject is named</c>, <c>whose subject's</c>.</summary>
    Whose,

    /// <summary><c>referred to by an observation</c>.</summary>
    ReferredTo,
}

/// <summary>
/// How to name the type of a noun that the text gives only a reference parameter for, such as <c>a GP</c>: the part of
/// the text to replace, and the words around the type, such as <c>a practitioner via GP</c>.
/// </summary>
/// <param name="Start">The position in the text of the part to replace.</param>
/// <param name="Length">The length of the part.</param>
/// <param name="Before">The words before the type.</param>
/// <param name="After">The words after the type.</param>
internal sealed record TypeHint(int Start, int Length, string Before, string After)
{
    /// <summary>The text that names a type.</summary>
    public string Naming(string type) => Before + ResourceNames.WithArticle(type) + After;
}

/// <summary>
/// A resource that the text names: the subject, or a linked one such as <c>an observation</c> in <c>patients with an
/// observation</c>. The parent is the noun it is linked to, so the open nouns of a draft are its
/// <see cref="Draft.Noun"/> and the parents of that. Does not change; two nouns are the same only as one object.
/// </summary>
/// <param name="id">The number of the noun, in the order of the text. The subject is 0.</param>
/// <param name="types">The types it can be.</param>
internal sealed class Noun(int id, IReadOnlyList<string> types)
{
    /// <summary>The number of the noun, in the order of the text. The subject is 0.</summary>
    public int Id { get; } = id;

    /// <summary>The types it can be: one, unless it is a subject of several types or <see cref="AnyType"/>.</summary>
    public IReadOnlyList<string> Types { get; } = types;

    /// <summary>
    /// True when the text gives only the reference parameter, as in <c>whose subject's name</c>. A parameter of any of
    /// the types then counts; on a subject of several types, every type must have it.
    /// </summary>
    public bool AnyType { get; init; }

    /// <summary>
    /// True for the subject of a search of all types, such as <c>everything</c>, whose <see cref="Types"/> are every type of
    /// the version, or every type of its compartment.
    /// </summary>
    public bool AllTypes { get; init; }

    /// <summary>A key for <see cref="Types"/> and <see cref="AnyType"/>.</summary>
    public string Key => _key ??= (AnyType ? "?" : string.Empty) + string.Join(',', Types);

    /// <summary>The noun it is linked to, or null for the subject.</summary>
    public Noun? Parent { get; init; }

    /// <summary>The path from the subject to the noun, which the criteria about it have. One step for each link.</summary>
    public ValueList<PathStep> Steps { get; init; } = [];

    /// <summary>The parameter that links it to the parent, or null for the subject.</summary>
    public ParameterDefinition? Link { get; init; }

    /// <summary>True when the link parameter is on this noun and refers to the parent (<c>_has</c>).</summary>
    public bool Reverse { get; init; }

    /// <summary>The words that brought it in.</summary>
    public NounForm Form { get; init; }

    /// <summary>The first token of the noun phrase, such as <c>with</c>.</summary>
    public int From { get; init; }

    /// <summary>The token after the noun and any <c>via</c>, where a clause about it can start.</summary>
    public int To { get; init; }

    /// <summary>The number of criteria of the draft when the noun was opened. With no more than that, nothing is said about it.</summary>
    public int CriteriaBefore { get; init; }

    /// <summary>True when something must be said about it: <c>with a GP</c> alone is an error (R41).</summary>
    public bool NeedsClause { get; init; }

    /// <summary>How to name its type, when the text does not.</summary>
    public TypeHint? Hint { get; init; }

    private string? _key;
}

/// <summary>An open bracket around a noun phrase, or around conditions on a noun.</summary>
/// <param name="Floor">The noun inside it that stays open until it closes. A clause cannot go to a noun outside it.</param>
/// <param name="OpenAt">The token of the bracket.</param>
/// <param name="Outer">The bracket around this one, or null. It can have the same floor, as in <c>((patients) named X)</c>.</param>
internal sealed record NounGroup(Noun Floor, int OpenAt, NounGroup? Outer)
{
    /// <summary>True for a bracket around conditions, as in <c>with (gender male or language FR)</c>, after which the noun stays open.</summary>
    public bool Conditions { get; init; }
}

/// <summary>What the ids after a type name become, as in <c>for patient 23</c>.</summary>
internal enum LinkIds
{
    /// <summary>The value of the link parameter: <c>patient=23</c>.</summary>
    Reference,

    /// <summary>The value with its type, where the parameter can refer to several: <c>performer=Practitioner/5</c>.</summary>
    TypedReference,

    /// <summary>The id of the linked resource, for a reverse link: <c>_has:Observation:patient:_id=5</c>.</summary>
    Id,
}
