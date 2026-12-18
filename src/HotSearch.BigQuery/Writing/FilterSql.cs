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
/// value.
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

    // An item of the walk: an expression with its count of NOTs above it, or text to write.
    private readonly record struct Item(FilterExpression? Expression, int Nots, string? Text);

    /// <summary>Writes the filter.</summary>
    /// <returns>False after adding an error.</returns>
    internal static bool TryWrite(WriterContext context, string row, FilterExpression expression, SqlText sql)
    {
        var pending = new Stack<Item>();
        pending.Push(new Item(expression, 0, null));
        while (pending.Count > 0)
        {
            var (next, nots, text) = pending.Pop();
            switch (next)
            {
                case null:
                    sql.Sql(text!);
                    break;
                case FilterAnd and:
                    Join(pending, and.Left, " AND ", and.Right, nots);
                    break;
                case FilterOr or:
                    Join(pending, or.Left, " OR ", or.Right, nots);
                    break;
                case FilterNot not:
                    pending.Push(new Item(null, 0, ", FALSE)"));
                    pending.Push(new Item(not.Inner, nots + 1, null));
                    pending.Push(new Item(null, 0, "NOT IFNULL("));
                    break;
                case FilterTest test:
                    if (!TryWriteTest(context, row, test, nots % 2 == 1, sql))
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
    // it would find more. So a negated test with a warning is an error (R245). A note is allowed.
    private static bool TryWriteTest(WriterContext context, string row, FilterTest test, bool negated, SqlText sql)
    {
        var op = test.Operator.ToString().ToLowerInvariant();
        if (test.Path is not [{ Code: var code, Where: null }])
        {
            var path = string.Join(".", test.Path.Select(s => s.Code));
            return context.Error(BigQueryMessageCodes.NotInSql, $"_filter has no SQL for {path}. Only a test of a parameter of the searched type has SQL.");
        }

        var type = context.TableOf(row);
        if (context.Definition(type, code) is not { } definition)
        {
            return context.Error(BigQueryMessageCodes.NotInSql, $"_filter has no SQL for {code}.");
        }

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
        var warnings = context.Warnings;
        // A writer that fails or writes nothing must say why. Without an error the SQL could match more.
        if ((!RequestWriter.TryWriteCriterion(context, row, criterion, sql, way.Write, negated) || sql.Mark() == before) && !context.HasErrors)
        {
            context.Error(BigQueryMessageCodes.NotInSql, noSql);
        }

        if (negated && context.Warnings != warnings && !context.HasErrors)
        {
            context.Error(BigQueryMessageCodes.NotInSql, $"_filter has no SQL for {code} under not. Its SQL has a warning. Under not it could find more.");
        }

        return !context.HasErrors;
    }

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
