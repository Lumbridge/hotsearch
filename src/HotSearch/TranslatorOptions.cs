using System.Collections.ObjectModel;
using HotSearch.Definitions;

namespace HotSearch;

/// <summary>Options for a <see cref="SearchTranslator"/>.</summary>
public sealed record TranslatorOptions
{
    /// <summary>The clock for dates relative to today. The default is <see cref="TimeProvider.System"/>.</summary>
    public TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <summary>
    /// More code system names and their URLs, such as <c>["Acme codes"] = "http://acme.org/codes"</c>. Names match in
    /// any case, can have spaces, and win over a built-in name.
    /// </summary>
    public IReadOnlyDictionary<string, string> ExtraCodeSystems { get; init; } = ReadOnlyDictionary<string, string>.Empty;

    /// <summary>More search parameters, such as those of a server. One with the code of an existing parameter replaces it.</summary>
    public IReadOnlyList<ParameterDefinition> ExtraParameters { get; init; } = [];
}
