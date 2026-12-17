using HotSearch.BigQuery.Sql;

namespace HotSearch.BigQuery.Writing;

/// <summary>
/// Writes reference parameters for one column path. Google splits a relative reference into a typed id field for each
/// type that the element allows, such as <c>subject.patientId</c>. It keeps an absolute URL in <c>reference</c>.
/// </summary>
/// <remarks>
/// <para>
/// A value with a type, such as <c>Patient/23</c> or <c>subject:Patient=23</c>, compares that type's typed id. A value
/// with no type compares the typed id of each type that the path allows. A type that the path does not allow matches
/// nothing. Such a value has no SQL and a message says so. A value with a version has no SQL. An absolute URL compares
/// <c>reference</c> with the URL as it is written. A reference to the store's own base written as a URL may be stored
/// as a typed id. It is not found: narrower than FHIR, never wider. The type in a URL such as
/// <c>[base]/Patient/23</c> must be one that the path allows. A path that allows only some of the types of its column
/// needs a URL whose type can be read.
/// </para>
/// <para>
/// A Reference to any type has <c>resourceId</c> in place of typed ids. How Google fills it is not checked. A search
/// there by id or URL has no SQL. <c>:identifier</c> compares the reference's identifier by the token rules of an
/// Identifier. It works on any Reference. On a path that allows only some of the types of its column, such as
/// <c>patient</c> on Observation (<c>subject.where(resolve() is Patient)</c>), the reference must also be to one of
/// them: a typed id of one is set or its <c>type</c> names one. A reference with neither is not found. A note says so.
/// </para>
/// <para>
/// A canonical holds a URL with an optional version after <c>|</c>. A URL with no version matches that URL with any
/// version or with none. A URL with a version matches that text. A uri matches the URL as it is. Other element types,
/// such as an Attachment, are left out.
/// </para>
/// </remarks>
internal static class ReferenceSql
{
    /// <summary>Writes the condition for one column path.</summary>
    /// <returns>False after adding an error.</returns>
    internal static bool TryWrite(WriterContext context, string row, ColumnPath path, ParameterCriterion criterion, SqlText sql)
    {
        var code = criterion.Code;
        if (criterion.Modifier is { } modifier && modifier != Modifier.Identifier)
        {
            return context.Error(BigQueryMessageCodes.NotInSql, $"{code}:{ModifierName(modifier)} has no SQL.");
        }

        if (criterion.Values.Count == 0)
        {
            return context.Error(BigQueryMessageCodes.NotInSql, $"{code} has no SQL. It has no value.");
        }

        // A path with no steps is the resource itself. It holds no reference.
        if (path.Steps.Count == 0)
        {
            return context.Error(BigQueryMessageCodes.NotInSql, $"{code} has no SQL.");
        }

        var identifier = criterion.Modifier == Modifier.Identifier;
        switch (path.Type)
        {
            case "Reference" when identifier:
                return TryWriteIdentifier(context, row, path, criterion, sql);
            case "Reference":
                return TryWriteReference(context, row, path, criterion, sql);
            case "canonical" or "uri" when identifier:
                return context.Error(BigQueryMessageCodes.NotInSql, $"{code}:identifier has no SQL. Its {path.Type} values have no identifier.");
            case "canonical" or "uri":
                return TryWriteUrl(context, row, path, criterion, sql);
            default:
                // Such a value is not a reference to a resource.
                return context.LeaveOut();
        }
    }

    /// <summary>True for the types of a choice that this writer searches.</summary>
    internal static bool Searches(string type) => type is "Reference" or "canonical" or "uri";

    /// <summary>The typed id field of a resource type in a Reference, such as patientId for Patient.</summary>
    internal static string TypedId(string resourceType) => char.ToLowerInvariant(resourceType[0]) + resourceType[1..] + "Id";

    /// <summary>
    /// The targets of a Reference path that allows fewer types than its column has typed ids, such as Patient for
    /// <c>Observation.subject.where(resolve() is Patient)</c>. Null for a path that allows every type of its column, a
    /// Reference to any type and a path of another type.
    /// </summary>
    internal static IReadOnlyList<string>? NarrowedTargets(WriterContext context, string row, ColumnPath path)
    {
        if (path.Type != "Reference" || path.Targets.Count == 0)
        {
            return null;
        }

        var all = context.Layout.TypedIds(context.TableOf(row), context.FieldPath(row, Fields(path)));
        return path.Targets.Count == all.Count && path.Targets.All(t => all.Contains(TypedId(t))) ? null : path.Targets;
    }

    // The field path of the steps from the row, such as subject or participant.individual.
    private static string Fields(ColumnPath path) => string.Join('.', path.Steps.Select(s => s.Name));

    /// <summary>
    /// <c>:identifier</c> on a Reference path. On a path that allows only some of its column's types the reference must
    /// also be to one of them. That test sits on the same element as the identifier, inside any UNNEST.
    /// </summary>
    private static bool TryWriteIdentifier(WriterContext context, string row, ColumnPath path, ParameterCriterion criterion, SqlText sql)
    {
        var code = criterion.Code;
        if (context.Layout.Shape(context.TableOf(row), context.FieldPath(row, Fields(path) + ".identifier")) is null)
        {
            return context.Error(BigQueryMessageCodes.NotInSql, $"{code}:identifier has no SQL. Google's tables have no identifier for it.");
        }

        if (NarrowedTargets(context, row, path) is not { } targets)
        {
            return TokenSql.TryWriteIdentifier(context, row, path, criterion, sql);
        }

        var written = true;
        PathWalk.Write(context, sql, row, path.Steps, (leafRow, field) =>
        {
            // The steps that are left are single fields under the leaf row.
            ColumnPath reference = new([.. field.Split('.', StringSplitOptions.RemoveEmptyEntries).Select(n => new ColumnStep(n, false, null))], "Reference", []);
            written &= TokenSql.TryWriteIdentifier(context, leafRow, reference, criterion, sql);

            // TRUE or FALSE, never NULL: an IS NOT NULL is never NULL and a NULL type is FALSE.
            sql.Sql(" AND (");
            foreach (var target in targets)
            {
                context.Column(sql, leafRow, PathWalk.Join(field, TypedId(target))).Sql(" IS NOT NULL OR ");
            }

            context.Column(sql.Sql("IFNULL("), leafRow, PathWalk.Join(field, "type")).Sql(" IN (");
            for (var i = 0; i < targets.Count; i++)
            {
                sql.Sql(i == 0 ? string.Empty : ", ").Value(targets[i], SqlType.String);
            }

            sql.Sql("), FALSE))");
        });
        if (written)
        {
            context.Note(BigQueryMessageCodes.UntypedReference, $"{code}:identifier finds a reference only when it says its type. A reference with an identifier and no type is not found.");
        }

        return written;
    }

    /// <summary>
    /// The resource type in a URL such as <c>[base]/Patient/23</c> or <c>[base]/Patient/23/_history/2</c>. Null when
    /// the URL has no type that can be read, such as a URN.
    /// </summary>
    private static string? UrlType(WriterContext context, string url)
    {
        var start = url.IndexOf("://", StringComparison.Ordinal);
        if (start < 0)
        {
            return null;
        }

        var end = url.IndexOfAny(['?', '#'], start + 3);
        var segments = url[(start + 3)..(end < 0 ? url.Length : end)].Split('/');

        // The first segment is the host. The type is followed by the id. _history and the version may follow the id.
        var n = segments.Length;
        var at = n >= 5 && segments[n - 2] == "_history" ? n - 4 : n - 2;
        return at >= 1 && segments[at + 1].Length > 0 && context.Layout.ResourceTypes.Contains(segments[at]) ? segments[at] : null;
    }

    private static bool TryWriteReference(WriterContext context, string row, ColumnPath path, ParameterCriterion criterion, SqlText sql)
    {
        var code = criterion.Code;
        var terms = new List<(string Field, string Value)>();
        foreach (var value in criterion.Values)
        {
            switch (value)
            {
                case ReferenceValue { Version: not null } or UrlReferenceValue { Version: not null }:
                    return context.Error(BigQueryMessageCodes.NotInSql, $"{code} has no SQL for a reference to a version.");
                case ReferenceValue or UrlReferenceValue when path.Targets.Count == 0:
                    return context.Error(BigQueryMessageCodes.NotInSql, $"{code} has no SQL by id or URL. It can refer to any type. How Google stores such a reference is not checked.");
                case ReferenceValue { Type: { } type } when !path.Targets.Contains(type):
                    return context.Error(BigQueryMessageCodes.NotInSql, $"{code} has no SQL for a value of a type that it cannot refer to. Such a value matches nothing.");
                case ReferenceValue reference:
                    // The layout has a typed id for each target of a Reference path (LayoutTests).
                    terms.AddRange((reference.Type is { } named ? [named] : path.Targets).Select(t => (TypedId(t), reference.Id)));
                    break;
                case UrlReferenceValue url:
                    switch (UrlType(context, url.Url))
                    {
                        case { } type when !path.Targets.Contains(type):
                            return context.Error(BigQueryMessageCodes.NotInSql, $"{code} has no SQL for a URL to a type that it cannot refer to. Such a value matches nothing.");
                        case null when NarrowedTargets(context, row, path) is not null:
                            return context.Error(BigQueryMessageCodes.NotInSql, $"{code} has no SQL for a URL whose type cannot be read. {code} can refer to only some of the types of its column.");
                    }

                    terms.Add(("reference", url.Url));
                    break;
                default:
                    return context.Error(BigQueryMessageCodes.NotInSql, $"{code} has no SQL. It needs a reference.");
            }
        }

        PathWalk.Write(context, sql, row, path.Steps, (leafRow, field) =>
            PathWalk.Alternatives(sql, terms, term =>
                context.Column(sql, leafRow, PathWalk.Join(field, term.Field)).Sql(" = ").Value(term.Value, SqlType.String)));
        return true;
    }

    private static bool TryWriteUrl(WriterContext context, string row, ColumnPath path, ParameterCriterion criterion, SqlText sql)
    {
        var code = criterion.Code;
        if (criterion.Values.Any(v => v is not UrlReferenceValue { Url.Length: > 0 }))
        {
            return context.Error(BigQueryMessageCodes.NotInSql, $"{code} has no SQL. Its {path.Type} values are found by URL only.");
        }

        var urls = criterion.Values.Cast<UrlReferenceValue>().ToList();
        var canonical = path.Type == "canonical";
        if (!canonical && urls.Any(u => u.Version is not null))
        {
            return context.Error(BigQueryMessageCodes.NotInSql, $"{code} has no SQL for a version. Its uri values have none.");
        }

        PathWalk.Write(context, sql, row, path.Steps, (leafRow, field) =>
            PathWalk.Alternatives(sql, urls, url =>
            {
                if (url.Version is { } version)
                {
                    context.Column(sql, leafRow, field).Sql(" = ").Value(url.Url + "|" + version, SqlType.String);
                }
                else if (canonical)
                {
                    // The URL as it is. The URL with any version after a bar matches too.
                    context.Column(sql.Sql("("), leafRow, field).Sql(" = ").Value(url.Url, SqlType.String).Sql(" OR STARTS_WITH(");
                    context.Column(sql, leafRow, field).Sql(", CONCAT(").Value(url.Url, SqlType.String).Sql(", '|')))");
                }
                else
                {
                    context.Column(sql, leafRow, field).Sql(" = ").Value(url.Url, SqlType.String);
                }
            }));
        return true;
    }

    private static string ModifierName(Modifier modifier) => modifier switch
    {
        Modifier.Missing => "missing",
        Modifier.Exact => "exact",
        Modifier.Contains => "contains",
        Modifier.Text => "text",
        Modifier.Not => "not",
        Modifier.Above => "above",
        Modifier.Below => "below",
        Modifier.In => "in",
        Modifier.NotIn => "not-in",
        Modifier.OfType => "of-type",
        Modifier.Identifier => "identifier",
        Modifier.CodeText => "code-text",
        _ => "text-advanced",
    };
}
