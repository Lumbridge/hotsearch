namespace HotSearch;

/// <summary>An <c>_include</c> or <c>_revinclude</c>.</summary>
/// <param name="Reverse">True for <c>_revinclude</c>.</param>
/// <param name="Iterate">True to repeat on the included resources (<c>:iterate</c>, <c>:recurse</c> in STU3).</param>
/// <param name="SourceType">The type that holds the reference, or null.</param>
/// <param name="Code">The reference parameter, or <c>*</c> for all.</param>
/// <param name="TargetType">The type of the referred resource, or null.</param>
public sealed record Include(bool Reverse, bool Iterate, string? SourceType, string Code, string? TargetType);
