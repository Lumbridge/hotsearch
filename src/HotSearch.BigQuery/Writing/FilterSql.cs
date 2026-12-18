using HotSearch.BigQuery.Sql;
using HotSearch.Definitions;

namespace HotSearch.BigQuery.Writing;

/// <summary>
/// Writes a <c>_filter</c> as one condition: its tree in the WHERE (R242). <c>and</c> and <c>or</c> are AND and OR in
/// brackets. <c>not (x)</c> is <c>NOT IFNULL(x, FALSE)</c>. In FHIR a test on a record with no value is false. Its NOT
/// is then true. A bare NOT of NULL would drop the record. Each test is written by its type's writer as a search with
/// one value.
/// </summary>
/// <remarks>
/// The tree is walked with a stack of its own. A filter can be 100 brackets deep and a tree built in code can be
/// deeper. Each test knows the number of NOTs above it, its polarity. Under an odd number a path left out or any other
/// warning is an error (R245). A pair of type and operator that the table of ways does not have gives a
/// <see cref="BigQueryMessageCodes.NotInSql"/> error. Its text names the operator and the parameter and never the
/// value. A chain is a semi-join through <see cref="Links.TryWriteChainTo"/>. A filter-only name of the R4 page tests its
/// bracket and the name after it on one element (R246). Messages for them name the codes of the path and never a value.
/// </remarks>
internal static class FilterSql
{
    /// <summary>How a test is written: the search with a modifier. A null writer is the type's own.</summary>
    private sealed record Way(Modifier? Modifier, PathWriter? Write = null);

    private static readonly Way Plain = new(null);

    // The ways of writing a test by the parameter's type and the operator. pr is :missing on every type but composite.
    private static readonly Dictionary<(ParameterType, FilterOperator), Way> Ways = Build();

    private static Dictionary<(ParameterType, FilterOperator), Way> Build()
    {
        var ways = new Dictionary<(ParameterType, FilterOperator), Way>
        {
            [(ParameterType.String, FilterOperator.Sw)] = Plain,
            [(ParameterType.String, FilterOperator.Co)] = new(Modifier.Contains),
            [(ParameterType.Reference, FilterOperator.Re)] = Plain,
            [(ParameterType.String, FilterOperator.Eq)] = Filter(StringSql.TryWriteFilter, FilterOperator.Eq),
            [(ParameterType.String, FilterOperator.Ne)] = Filter(StringSql.TryWriteFilter, FilterOperator.Ne),
            [(ParameterType.String, FilterOperator.Ew)] = Filter(StringSql.TryWriteFilter, FilterOperator.Ew),
            [(ParameterType.Token, FilterOperator.Eq)] = Filter(TokenSql.TryWriteFilter, FilterOperator.Eq),
            [(ParameterType.Token, FilterOperator.Ne)] = Filter(TokenSql.TryWriteFilter, FilterOperator.Ne),
            [(ParameterType.Uri, FilterOperator.Eq)] = Filter(UriSql.TryWriteFilter, FilterOperator.Eq),
            [(ParameterType.Uri, FilterOperator.Ne)] = Filter(UriSql.TryWriteFilter, FilterOperator.Ne),
            [(ParameterType.Date, FilterOperator.Eq)] = Filter(DateSql.TryWriteFilter, FilterOperator.Eq),
            [(ParameterType.Date, FilterOperator.Ne)] = Filter(DateSql.TryWriteFilter, FilterOperator.Ne),
            [(ParameterType.Date, FilterOperator.Co)] = Filter(DateSql.TryWriteFilter, FilterOperator.Co),
            [(ParameterType.Date, FilterOperator.Po)] = Filter(DateSql.TryWriteFilter, FilterOperator.Po),
        };
        FilterOperator[] prefixes =
        [
            FilterOperator.Eq, FilterOperator.Ne, FilterOperator.Gt, FilterOperator.Lt, FilterOperator.Ge,
            FilterOperator.Le, FilterOperator.Ap, FilterOperator.Sa, FilterOperator.Eb,
        ];
        foreach (var op in prefixes)
        {
            ways[(ParameterType.Number, op)] = Plain;
            ways[(ParameterType.Quantity, op)] = Plain;
            if (op is not (FilterOperator.Eq or FilterOperator.Ne))
            {
                ways[(ParameterType.Date, op)] = Plain;
            }
        }

        return ways;
    }

    // A way that writes an operator that no search has. The writer takes the operator.
    private static Way Filter(FilterWriter write, FilterOperator op) =>
        new(null, (context, row, path, criterion, sql) => write(context, row, path, criterion, op, sql));

    private delegate bool FilterWriter(WriterContext context, string row, ColumnPath path, ParameterCriterion criterion, FilterOperator op, SqlText sql);

    // The most chain steps and filter-only names around a test. Each is a call. A tree built in code can be deeper.
    private const int MaxLinks = 100;

    // A filter-only name of section 3.1.3.3 of the R4 _filter page: its type and the parameter of each child. This is
    // a copy of the core's list. The core keeps it internal.
    private sealed record FilterOnlyName(string ResourceType, string Name, (string Child, string Parameter)[] Children);

    private static readonly FilterOnlyName[] FilterOnlyNames =
    [
        new("Observation", "related", [("target", "related-target"), ("type", "related-type")]),
        new("Group", "characteristic", [("value", "value"), ("code", "characteristic")]),
        new("DocumentReference", "relatesTo", [("code", "relation"), ("target", "relatesTo")]),
        new("ServiceRequest", "event", [("status", "event-status"), ("date", "event-date")]),
        new("ServiceRequest", "item", [("status", "item-status"), ("code", "item-code"), ("site", "bodysite"), ("event", "item-event")]),
        new("ServiceRequest", "item-event", [("status", "item-past-status"), ("date", "item-date"), ("actor", "actor")]),
    ];

    // A child of a filter-only name: its parameter and the paths of that parameter below the element.
    private sealed record Child(ParameterDefinition Definition, IReadOnlyList<ColumnPath> Paths);

    // Where the tests of a tree are written: a row. In the bracket of a filter-only name the row is its element. The
    // tests there name its children.
    private sealed record Place(string Row, IReadOnlyDictionary<string, Child>? Children = null);

    // An item of the walk. It is an expression with its count of NOTs above it. Otherwise it is text to write.
    private readonly record struct Item(FilterExpression? Expression, int Nots, string? Text);

    /// <summary>Writes the filter.</summary>
    /// <returns>False after adding an error.</returns>
    internal static bool TryWrite(WriterContext context, string row, FilterExpression expression, SqlText sql) =>
        TryWrite(context, new Place(row), expression, 0, 0, sql);

    // Writes a tree whose tests have nots NOTs above it already and links chain steps and filter-only names around it.
    private static bool TryWrite(WriterContext context, Place place, FilterExpression expression, int nots, int links, SqlText sql)
    {
        var pending = new Stack<Item>();
        pending.Push(new Item(expression, nots, null));
        while (pending.Count > 0)
        {
            var (next, count, text) = pending.Pop();
            switch (next)
            {
                case null:
                    sql.Sql(text!);
                    break;
                case FilterAnd and:
                    Join(pending, and.Left, " AND ", and.Right, count);
                    break;
                case FilterOr or:
                    Join(pending, or.Left, " OR ", or.Right, count);
                    break;
                case FilterNot not:
                    pending.Push(new Item(null, 0, ", FALSE)"));
                    pending.Push(new Item(not.Inner, count + 1, null));
                    pending.Push(new Item(null, 0, "NOT IFNULL("));
                    break;
                case FilterTest test:
                    if (!TryWriteTest(context, place, test, count, links, sql))
                    {
                        return false;
                    }

                    break;
                default:
                    return context.Error(BigQueryMessageCodes.NotInSql, "_filter has no SQL.");
            }
        }

        return true;
    }

    // Pushes (left joint right) so that the left side is written first.
    private static void Join(Stack<Item> pending, FilterExpression left, string joint, FilterExpression right, int nots)
    {
        pending.Push(new Item(null, 0, ")"));
        pending.Push(new Item(right, nots, null));
        pending.Push(new Item(null, 0, joint));
        pending.Push(new Item(left, nots, null));
        pending.Push(new Item(null, 0, "("));
    }

    // A negated test is under an odd number of NOTs. A warning means that its SQL finds fewer records. Under the NOT
    // it would find more. So a negated test with a warning is an error (R245). A note is allowed. The NOTs are counted
    // at the test. A NOT outside a chain or a bracket counts for the tests inside it.
    private static bool TryWriteTest(WriterContext context, Place place, FilterTest test, int nots, int links, SqlText sql)
    {
        var negated = nots % 2 == 1;
        var before = sql.Mark();
        var warnings = context.Warnings;
        bool written;
        if (place.Children is { } children)
        {
            written = test.Path is [{ Where: null } only]
                ? TryWriteChild(context, place.Row, children, only.Code, test, negated, sql)
                : context.Error(BigQueryMessageCodes.NotInSql, $"_filter has no SQL for {PathName(test)}. In the brackets of a filter-only name only a test of one of its names has SQL.");
        }
        else
        {
            written = TryWriteSteps(context, place.Row, test, 0, nots, links, sql);
        }

        // A writer that fails or writes nothing must say why. Without an error the SQL could match more.
        if ((!written || sql.Mark() == before) && !context.HasErrors)
        {
            context.Error(BigQueryMessageCodes.NotInSql, $"_filter has no SQL for {PathName(test)}.");
        }

        if (negated && context.Warnings != warnings && !context.HasErrors)
        {
            context.Error(BigQueryMessageCodes.NotInSql, $"_filter has no SQL for {PathName(test)} under not. Its SQL has a warning. Under not it could find more.");
        }

        return !context.HasErrors;
    }

    // Writes the steps of a test's path from step i on a table row. The last step is the test of a parameter. Each
    // step before it is a chain or a filter-only name.
    private static bool TryWriteSteps(WriterContext context, string row, FilterTest test, int i, int nots, int links, SqlText sql)
    {
        var step = test.Path[i];
        var type = context.TableOf(row);
        if (i == test.Path.Count - 1)
        {
            if (step.Where is not null)
            {
                return context.Error(BigQueryMessageCodes.NotInSql, $"_filter has no SQL for {PathName(test)}. A filter in brackets needs a name after it.");
            }

            if (context.Definition(type, step.Code) is not { } definition)
            {
                return context.Error(BigQueryMessageCodes.NotInSql, $"_filter has no SQL for {step.Code}.");
            }

            return TryWriteParameter(context, row, definition, null, test, nots % 2 == 1, sql);
        }

        if (links >= MaxLinks)
        {
            return context.Error(BigQueryMessageCodes.NotInSql, "_filter has no SQL for a test inside too many chains and filter-only names.");
        }

        if (FilterOnlyOf(type, step.Code) is { } filterOnly)
        {
            return TryWriteFilterOnly(context, row, filterOnly, test, i, nots, links + 1, sql);
        }

        // A target takes the rest when it has the next name and each name of this step's bracket at its own level.
        var next = test.Path[i + 1].Code;
        var codes = step.Where is null ? [] : Codes(step.Where);
        return Links.TryWriteChainTo(
            context, row, step.Code, null, target => HasName(context, target, next) && codes.TrueForAll(c => HasName(context, target, c)),
            (c, target, s) => TryWriteTarget(c, target, test, i, nots, links + 1, s), sql, next);
    }

    // Writes the rest of a chain on its target's table row. A bracket on the chain step holds on the same record:
    // (<bracket> AND <rest>).
    private static bool TryWriteTarget(WriterContext context, string row, FilterTest test, int i, int nots, int links, SqlText sql)
    {
        var where = test.Path[i].Where;
        if (where is not null)
        {
            sql.Sql("(");
            if (!TryWrite(context, new Place(row), where, nots, links, sql))
            {
                return false;
            }

            sql.Sql(" AND ");
        }

        if (!TryWriteSteps(context, row, test, i + 1, nots, links, sql))
        {
            return false;
        }

        if (where is not null)
        {
            sql.Sql(")");
        }

        return true;
    }

    // Writes a filter-only name: its bracket and the name after it are tests of its children on one element. The
    // element is the run of first steps that the paths of all its children share, ending at a repeating step:
    // EXISTS (SELECT 1 FROM UNNEST(<element>) AS cN WHERE <bracket on cN> AND <rest on cN>). With no repeating step
    // on any path both are written on the row itself. Children with repeating steps that they do not share are on
    // different elements. They have no SQL.
    private static bool TryWriteFilterOnly(WriterContext context, string row, FilterOnlyName filterOnly, FilterTest test, int i, int nots, int links, SqlText sql)
    {
        var name = PathName(test);
        if (context.Definitions.Version != FhirVersion.R4)
        {
            return context.Error(BigQueryMessageCodes.NotInSql, $"_filter has no SQL for {name}. {filterOnly.Name} is a name of the R4 _filter page only.");
        }

        if (test.Path[i].Where is not { } where)
        {
            return context.Error(BigQueryMessageCodes.NotInSql, $"_filter has no SQL for {name}. {filterOnly.Name} needs a filter in brackets.");
        }

        if (i + 2 != test.Path.Count || test.Path[i + 1].Where is not null)
        {
            return context.Error(BigQueryMessageCodes.NotInSql, $"_filter has no SQL for {name}. Only one name with no brackets can follow {filterOnly.Name}.");
        }

        var children = new Dictionary<string, Child>(StringComparer.Ordinal);
        foreach (var (child, parameter) in filterOnly.Children)
        {
            if (Find(context, filterOnly.ResourceType, parameter) is not { } definition)
            {
                return context.Error(BigQueryMessageCodes.NotInSql, $"_filter has no SQL for {name}. {filterOnly.ResourceType} has no parameter for {child} of {filterOnly.Name}.");
            }

            if (context.Paths(filterOnly.ResourceType, definition.Code)?.Paths is not { Count: > 0 } paths)
            {
                return context.Error(BigQueryMessageCodes.NotInSql, $"_filter has no SQL for {name}. Google's tables have no column for {child} of {filterOnly.Name}.");
            }

            children[child] = new Child(definition, paths);
        }

        var all = children.Values.SelectMany(c => c.Paths).ToList();
        var shared = all.Min(p => SharedSteps(all[0], p));
        var element = 0;
        for (var j = 0; j < shared; j++)
        {
            if (all[0].Steps[j].Repeats)
            {
                element = j + 1;
            }
        }

        if (element == 0 && all.Exists(p => p.Steps.Any(s => s.Repeats)))
        {
            return context.Error(BigQueryMessageCodes.NotInSql, $"_filter has no SQL for {name}. The parameters of its names are not on one element.");
        }

        var written = true;
        PathWalk.Write(context, sql, row, [.. all[0].Steps.Take(element)], (end, field) =>
        {
            var below = children.ToDictionary(
                c => c.Key, c => c.Value with { Paths = [.. c.Value.Paths.Select(p => PathWalk.Below(field, p, element))] }, StringComparer.Ordinal);
            if (element == 0)
            {
                sql.Sql("(");
            }

            written = TryWrite(context, new Place(end, below), where, nots, links, sql);
            if (written)
            {
                sql.Sql(" AND ");
                written = TryWriteChild(context, end, below, test.Path[i + 1].Code, test, nots % 2 == 1, sql);
            }

            if (element == 0)
            {
                sql.Sql(")");
            }
        });
        return written;
    }

    // The number of first steps that two paths share.
    private static int SharedSteps(ColumnPath a, ColumnPath b)
    {
        var n = 0;
        while (n < a.Steps.Count && n < b.Steps.Count && a.Steps[n] == b.Steps[n])
        {
            n++;
        }

        return n;
    }

    // Writes a test of a child of a filter-only name on its element.
    private static bool TryWriteChild(
        WriterContext context, string row, IReadOnlyDictionary<string, Child> children, string code, FilterTest test, bool negated, SqlText sql) =>
        children.TryGetValue(code, out var child)
            ? TryWriteParameter(context, row, child.Definition, child.Paths, test, negated, sql)
            : context.Error(BigQueryMessageCodes.NotInSql, $"_filter has no SQL for {code}. It is not a name of the filter-only name.");

    // Writes the test of a parameter on a row. It uses the paths of the parameter or the paths given below an element.
    private static bool TryWriteParameter(
        WriterContext context, string row, ParameterDefinition definition, IReadOnlyList<ColumnPath>? paths, FilterTest test, bool negated, SqlText sql)
    {
        var code = definition.Code;
        var op = test.Operator.ToString().ToLowerInvariant();
        var noSql = $"_filter has no SQL for {op} on {code}.";
        Way? way = test.Operator == FilterOperator.Pr && definition.Type != ParameterType.Composite
            ? new Way(Modifier.Missing)
            : Ways.GetValueOrDefault((definition.Type, test.Operator));
        if (way is null)
        {
            return context.Error(BigQueryMessageCodes.NotInSql, Reason(definition.Type, test.Operator) is { } reason ? $"{noSql} {reason}" : noSql);
        }

        if (FilterValues.Read(definition.Type, test.Operator, test.Value) is not { } value)
        {
            return context.Error(BigQueryMessageCodes.NotInSql, $"{noSql} Its value is not in a form for the parameter.");
        }

        var criterion = new ParameterCriterion([], code, way.Modifier, [value]);
        var before = sql.Mark();
        var written = paths is null
            ? RequestWriter.TryWriteCriterion(context, row, criterion, sql, way.Write, negated)
            : criterion.Modifier == Modifier.Missing
                ? MissingSql.TryWrite(context, row, paths, definition.Type, criterion, sql)
                : RequestWriter.TryWritePaths(
                    context, row, paths, definition.Type, criterion, sql,
                    way.Write ?? ((c, r, p, k, s) => RequestWriter.TryWritePath(c, r, p, definition.Type, k, s)), negated);

        // A writer that fails or writes nothing must say why. Without an error the SQL could match more.
        if ((!written || sql.Mark() == before) && !context.HasErrors)
        {
            context.Error(BigQueryMessageCodes.NotInSql, noSql);
        }

        return !context.HasErrors;
    }

    // True when a type has a parameter or a filter-only name with this code.
    private static bool HasName(WriterContext context, string type, string code) =>
        context.Definition(type, code) is not null || FilterOnlyOf(type, code) is not null;

    private static FilterOnlyName? FilterOnlyOf(string type, string code) =>
        Array.Find(FilterOnlyNames, f => f.Name == code && f.ResourceType == type);

    // The page names a parameter with the case of its element, such as relatesTo for relatesto.
    private static ParameterDefinition? Find(WriterContext context, string type, string code) =>
        context.Definition(type, code)
        ?? context.Definitions.ParametersFor(type).FirstOrDefault(p => string.Equals(p.Code, code, StringComparison.OrdinalIgnoreCase));

    // The first names of the tests of a bracket, each once. The walk does not go into the brackets of its tests.
    private static List<string> Codes(FilterExpression expression)
    {
        var codes = new List<string>();
        var pending = new Stack<FilterExpression>();
        pending.Push(expression);
        while (pending.Count > 0)
        {
            switch (pending.Pop())
            {
                case FilterAnd and:
                    pending.Push(and.Right);
                    pending.Push(and.Left);
                    break;
                case FilterOr or:
                    pending.Push(or.Right);
                    pending.Push(or.Left);
                    break;
                case FilterNot not:
                    pending.Push(not.Inner);
                    break;
                case FilterTest { Path: [var first, ..] } when !codes.Contains(first.Code):
                    codes.Add(first.Code);
                    break;
            }
        }

        return codes;
    }

    // The names of a test's path for a message, such as relatesTo[code].target. A bracket gives its first names and
    // never a value.
    private static string PathName(FilterTest test) =>
        string.Join(".", test.Path.Select(s => s.Where is null ? s.Code : $"{s.Code}[{string.Join(", ", Codes(s.Where))}]"));

    // Why a pair of type and operator has no SQL. Null when there is no reason to give.
    private static string? Reason(ParameterType type, FilterOperator op) => (type, op) switch
    {
        (_, FilterOperator.Ss or FilterOperator.Sb or FilterOperator.In or FilterOperator.Ni) => "It needs terminology.",
        (ParameterType.Composite, _) => "The _filter page gives no form for a composite value.",
        (ParameterType.String, FilterOperator.Gt or FilterOperator.Lt or FilterOperator.Ge or FilterOperator.Le) =>
            "The _filter page does not say how to order strings.",
        (ParameterType.Uri, _) => "The _filter page has no column for uris.",
        (ParameterType.Number or ParameterType.Quantity, FilterOperator.Co) =>
            "It needs the precision of the stored value. A FLOAT64 does not keep it.",
        _ => null,
    };
}
