namespace HotSearch.English;

/// <summary>Why the conditions of a text with <c>or</c> cannot be arranged.</summary>
internal enum ArrangeProblem
{
    /// <summary>They can.</summary>
    None,

    /// <summary>There are too many ways, or none that fits the nouns.</summary>
    Unclear,

    /// <summary>A side of an <c>or</c> has no condition on a resource.</summary>
    NoCondition,

    /// <summary>A result option or an include is straight after an <c>or</c>.</summary>
    OptionAfterOr,

    /// <summary>Only result options and includes are before an <c>or</c>.</summary>
    OptionBeforeOr,

    /// <summary><c>either</c> with no <c>or</c> after it.</summary>
    EitherAlone,
}

/// <summary>
/// Says which conditions each <c>or</c> of a text joins: every reading of the order of <c>and</c>, <c>or</c>, commas and
/// brackets, as a tree.
/// </summary>
/// <remarks>
/// <para>
/// The criteria between two joints are one item, whose criteria must all match. A noun phrase and the clause straight
/// after it, as in <c>for patients named Smith</c>, are one item too, and so is a bracket with the words before it.
/// </para>
/// <para>
/// Without brackets, <c>and</c> (or nothing) and <c>or</c> can each come first, so there is a reading for each order (R74,
/// R186). A comma ends the part before it: <c>A or B, and C</c> is (A or B) and C. Commas can also make a list: <c>A, B or
/// C</c> is any of the three, or A and either B or C.
/// </para>
/// <para>
/// A noun keeps a reading from being one when the noun would be inside a part and a condition on it outside: in
/// <c>with status final or for patients named Smith and born after 1980</c>, both conditions on the patient are on one
/// side of the <c>or</c>. The adjectives of a noun are about the noun in every condition on it.
/// </para>
/// <para>
/// A result option or an include is about the whole search: it is left out, and the conditions around it are joined as if it
/// was not there (R186).
/// </para>
/// <para>
/// Where the subject is said again after <c>or</c>, each word before the first one can be about both: <c>active female patients
/// or male patients</c> has a reading where the men are active too, and so has <c>female active patients or male patients</c>
/// (R199). But <c>female</c> is about the first side only.
/// </para>
/// </remarks>
internal sealed class EitherOr
{
    /// <summary>The most arrangements of one text.</summary>
    public const int MaxReadings = SearchTranslator.MaxReadings;

    // The most arrangements of the items of one bracket before those that do not fit the nouns are left out, and the most
    // items with both "and" and "or" between them and no comma. Past either there are more than MaxReadings.
    private const int MaxShapes = 200;
    private const int MaxMixed = 34;

    // The most words before the first subject that can be about both sides of an "or": with one more, each choice of them gives
    // about MaxReadings.
    private const int MaxWords = 4;

    private readonly IReadOnlyList<Token> _tokens;
    private readonly Action _step;
    private readonly List<Noun> _nouns;
    private readonly HashSet<int> _bound;

    // The place of each result option and include, by the token after it.
    private readonly Dictionary<int, int> _options;
    private readonly bool _subjectAgain;
    private readonly List<ParsedCriterion> _criteria;
    private readonly List<Joint> _joints;

    private EitherOr(IReadOnlyList<Token> tokens, Action step, IEnumerable<ParsedCriterion> criteria, IEnumerable<Joint> joints)
    {
        _tokens = tokens;
        _step = step;
        _criteria = [.. criteria.OrderBy(c => c.Start)];

        // At one place, what joins a clause comes before "either", and that before a bracket.
        _joints = [.. joints.OrderBy(j => j.At).ThenBy(j => j.Kind switch { JointKind.Search => 3, JointKind.Open => 2, JointKind.Either => 1, _ => 0 })];
        var nouns = new HashSet<Noun>(ReferenceEqualityComparer.Instance);
        foreach (var criterion in _criteria)
        {
            for (var noun = criterion.Noun; noun.Parent is not null && nouns.Add(noun); noun = noun.Parent)
            {
            }
        }

        _nouns = [.. nouns.OrderBy(n => n.Id)];
        _bound = [.. _joints.Where(j => j is { SubjectTo: >= 0, AboutBoth: false }).Select(j => j.SubjectTo)];
        _options = _joints.Where(j => j.Kind == JointKind.Search).ToDictionary(j => j.SearchTo, j => j.At);
        _subjectAgain = _joints.Exists(j => j.SubjectTo >= 0);
    }

    // The token of the "or" that a problem is about, or -1.
    private int ProblemAt { get; set; } = -1;

    /// <summary>The arrangements, or why there is none, with the token of the <c>or</c> that this is about, or -1.</summary>
    /// <param name="tokens">The tokens of the text.</param>
    /// <param name="criteria">The criteria of a complete parse.</param>
    /// <param name="joints">How its clauses are joined.</param>
    /// <param name="step">Counts one step of work.</param>
    /// <exception cref="TooComplexException">The brackets are too deep, or <paramref name="step"/> threw it.</exception>
    public static (List<Condition> Readings, ArrangeProblem Problem, int At) Arrange(
        IReadOnlyList<Token> tokens, IEnumerable<ParsedCriterion> criteria, IEnumerable<Joint> joints, Action step)
    {
        var either = new EitherOr(tokens, step, criteria, joints);
        var (readings, problem) = either.Arrange();
        return (readings, problem, either.ProblemAt);
    }

    private (List<Condition> Readings, ArrangeProblem Problem) Arrange()
    {
        var levels = new Stack<Level>();
        levels.Push(new Level(0));
        var next = 0;
        foreach (var joint in _joints)
        {
            _step();
            var at = _tokens[joint.At].Start;
            for (; next < _criteria.Count && _criteria[next].Start < at; next++)
            {
                levels.Peek().Items[^1].Criteria.Add(_criteria[next]);
            }

            var level = levels.Peek();
            switch (joint.Kind)
            {
                case JointKind.Open:
                    levels.Push(new Level(at));
                    break;
                case JointKind.Close:
                    levels.Pop().Items[^1].End = at;
                    var problem = Finish(level, false, out var inside);
                    if (problem != ArrangeProblem.None)
                    {
                        return ([], problem);
                    }

                    if (inside.Count > 0)
                    {
                        levels.Peek().Items[^1].Groups.Add(inside);
                    }

                    break;
                case JointKind.Either:
                    level.Eithers.Add((level.Items[^1], at));
                    break;
                case JointKind.Search:
                    level.Items[^1].HasOption = true;
                    break;
                case JointKind.None when _bound.Contains(BeforeOptions(joint.At)) || IsAboutNounBefore(BeforeOptions(joint.At), next):
                    break;
                default:
                    level.Items[^1].End = at;
                    level.Items.Add(new Item(at) { Joined = joint.Kind, JoinedAt = joint.At, SubjectAgain = joint.SubjectTo >= 0 });
                    break;
            }
        }

        var top = levels.Pop();
        top.Items[^1].Criteria.AddRange(_criteria.Skip(next));
        var found = Finish(top, true, out var readings);
        return (readings, found);
    }

    // The token, or that of the first result option or include with only others between.
    private int BeforeOptions(int at)
    {
        while (_options.TryGetValue(at, out var before))
        {
            at = before;
        }

        return at;
    }

    // True when the clause at the token is straight after a noun phrase and about that noun.
    private bool IsAboutNounBefore(int at, int next) =>
        next < _criteria.Count && _nouns.Any(n => n.To == at && IsAbout(_criteria[next], n));

    private static bool IsAbout(ParsedCriterion criterion, Noun noun)
    {
        for (var at = criterion.Noun; at is not null; at = at.Parent)
        {
            if (ReferenceEquals(at, noun))
            {
                return true;
            }
        }

        return false;
    }

    // The arrangements of the items of one bracket, or of the whole text.
    private ArrangeProblem Finish(Level level, bool isTop, out List<Condition> readings)
    {
        readings = [];

        // The words before the subject are about all that follows, unless the subject is said again (R185).
        var items = level.Items;
        var start = isTop ? items[0] : null;
        List<ParsedCriterion> before = [];
        if (isTop && (items[0].IsEmpty || !_subjectAgain))
        {
            before = items[0].Criteria;
            items.RemoveAt(0);
        }

        if (RemoveEmpty(items, start, level) is not ArrangeProblem.None and var problem)
        {
            return problem;
        }

        if (items.Count == 0)
        {
            if (before.Count > 0)
            {
                readings = [Condition.Join(ConditionKind.All, before.Select(Condition.One))];
            }

            return ArrangeProblem.None;
        }

        var words = 0;
        List<int[]> orders = [[]];
        if (ReferenceEquals(items[0], start))
        {
            (words, var about) = SplitWords(items);
            if (about.Count > MaxWords)
            {
                return ArrangeProblem.Unclear;
            }

            orders = [.. Orders(about).Select(o => (int[])[.. o, .. Enumerable.Range(0, words).Except(o)])];
        }

        var eithers = new List<int>();
        foreach (var (item, at) in level.Eithers)
        {
            // "either gender male or gender female" is one list of values.
            if (_tokens.Any(t => t.Start > at && t.Start < item.End && t.Is("or")))
            {
                continue;
            }

            var index = items.IndexOf(item);
            if (index < 0 || !items.Skip(index + 1).Any(i => IsOr(i.Joined)))
            {
                return ArrangeProblem.EitherAlone;
            }

            eithers.Add(index);
        }

        // A comma before an option can be the option's own, or end the part before it: both are readings.
        var shapes = new List<Shape>();
        foreach (var order in orders)
        {
            List<Item> ordered = [.. order.Select(i => items[i]), .. items.Skip(order.Length)];
            if (Shapes(ordered, false) is not { } found || (items.Exists(i => i.AfterComma) ? Shapes(ordered, true) : []) is not { } ended)
            {
                return ArrangeProblem.Unclear;
            }

            shapes.AddRange(found.Concat(ended).Select(s => s.InTextOrder(order)));
        }

        shapes = [.. shapes.DistinctBy(s => s.Key)];
        if (shapes.FindAll(s => !IsAboutBothInVain(s, words, items)) is { Count: > 0 } sensible)
        {
            shapes = sensible;
        }

        var lifts = TakeOutAdjectives(items);
        foreach (var shape in shapes)
        {
            if (!eithers.All(e => StartsAt(shape, e, items)) || !FitsNouns(shape, items) || Lift(shape, lifts, items) is not { } lifted)
            {
                continue;
            }

            foreach (var condition in Conditions(lifted, items))
            {
                _step();
                readings.Add(before.Count > 0 ? Condition.Join(ConditionKind.All, [.. before.Select(Condition.One), condition]) : condition);
                if (readings.Count > MaxReadings)
                {
                    return ArrangeProblem.Unclear;
                }
            }
        }

        return readings.Count == 0 ? ArrangeProblem.Unclear : ArrangeProblem.None;
    }

    private static bool IsOr(JointKind kind) => kind is JointKind.Or or JointKind.CommaOr;

    // "active female patients or male patients": makes an item of each word before the first subject when one of them can be about
    // the side after the "or" too, because that side does not say the same parameter (R199). Gives the number of items with these
    // words, and those of the words that can be about both; or 0 where a comma is before the "or": the words are then about one
    // side.
    private static (int Words, List<int> About) SplitWords(List<Item> items)
    {
        var or = items.FindIndex(i => IsOr(i.Joined));
        if (or < 0 || items.Take(or + 1).Any(i => i.Joined is JointKind.Comma or JointKind.CommaAnd or JointKind.CommaOr))
        {
            return (0, []);
        }

        var end = items.FindIndex(or + 1, i => IsOr(i.Joined));
        var side = items.GetRange(or, (end < 0 ? items.Count : end) - or);
        var first = items[0];
        var words = first.Criteria;
        var about = Enumerable.Range(0, words.Count).Where(w => !side.Exists(i => i.Says(words[w]))).ToList();
        if (words.Count < 2 || about.Count == 0)
        {
            return (1, []);
        }

        items.RemoveAt(0);
        items.InsertRange(0, words.Select((word, w) =>
        {
            var item = new Item(w == 0 ? first.Start : word.Start) { End = w + 1 < words.Count ? words[w + 1].Start : first.End };
            item.Criteria.Add(word);
            return item;
        }));
        return (words.Count, about);
    }

    // Every order of the numbers.
    private static IEnumerable<int[]> Orders(List<int> numbers) =>
        numbers.Count == 0 ? [[]] : numbers.SelectMany(n => Orders([.. numbers.Where(m => m != n)]), (n, rest) => (int[])[n, .. rest]);

    // True when a word before the first subject is also about a side that says the same parameter, as "female" is in "female,
    // and named Smith or male".
    private static bool IsAboutBothInVain(Shape shape, int words, List<Item> items)
    {
        if (words == 0)
        {
            return false;
        }

        var or = items.FindIndex(i => IsOr(i.Joined));
        return shape.Nodes().Where(n => n.Kind == ConditionKind.All).Any(n =>
            n.Parts.Where(p => p.Kind == ConditionKind.One && p.First < words).SelectMany(p => items[p.First].Criteria) is var said
            && n.Items().Where(i => i >= or).Any(i => said.Any(items[i].Says)));
    }

    // Takes out the items with no condition: the result options and includes, and what joins nothing. The reason when one of
    // them is a side of an "or".
    private ArrangeProblem RemoveEmpty(List<Item> items, Item? start, Level level)
    {
        for (var i = items.Count - 1; i >= 0; i--)
        {
            var item = items[i];
            if (!item.IsEmpty)
            {
                continue;
            }

            if (i > 0 && IsOr(item.Joined))
            {
                ProblemAt = item.JoinedAt;
                return item.HasOption ? ArrangeProblem.OptionAfterOr : ArrangeProblem.NoCondition;
            }

            if (i + 1 < items.Count && items[i + 1] is var next && IsOr(next.Joined))
            {
                // "female patients sorted by name or patients born after 1980": a word before the subject is one side only when
                // the subject is said again.
                if (!item.HasOption || level.Eithers.Exists(e => ReferenceEquals(e.Item, item))
                    || !items.Take(i).Any(b => !b.IsEmpty && (next.SubjectAgain || !ReferenceEquals(b, start))))
                {
                    ProblemAt = next.JoinedAt;
                    return item.HasOption ? ArrangeProblem.OptionBeforeOr : ArrangeProblem.NoCondition;
                }

                next.AfterComma |= next.Joined == JointKind.Or && item.Joined is JointKind.Comma or JointKind.CommaAnd;
            }

            items.RemoveAt(i);
        }

        return ArrangeProblem.None;
    }

    // Every order of the joints of the items, or null when there are too many. With commas, one before an option ends the
    // part before it.
    private List<Shape>? Shapes(List<Item> items, bool commas)
    {
        JointKind JoinedBy(int item) => commas && items[item].AfterComma ? JointKind.CommaOr : items[item].Joined;

        // A comma ends the part before it, so the parts between commas are arranged first.
        var parts = new List<(JointKind Joined, bool HasOr, List<Shape> Shapes)>();
        for (var from = 0; from < items.Count;)
        {
            var to = from + 1;
            while (to < items.Count && JoinedBy(to) is JointKind.None or JointKind.And or JointKind.Or)
            {
                to++;
            }

            if (Between(items, from, to - 1) is not { } shapes)
            {
                return null;
            }

            parts.Add((JoinedBy(from), Enumerable.Range(from + 1, to - from - 1).Any(i => IsOr(items[i].Joined)), shapes));
            from = to;
        }

        // For each part, every shape of the text up to its end.
        var ends = new List<List<Joined>>();
        for (var p = 0; p < parts.Count; p++)
        {
            var (kind, _, shapes) = parts[p];
            var ended = new List<Joined>();
            foreach (var shape in shapes)
            {
                ended.AddRange(p == 0 ? [new Joined(shape, null, null)] : ends[p - 1].SelectMany(e => AfterComma(e, kind, shape)));
            }

            // "A, B or C" and "A, B, or C" can be lists: the parts with only commas between them, and no "or" of their own.
            var first = p;
            while (first > 0 && !parts[first - 1].HasOr && (first < p ? parts[first].Joined == JointKind.Comma : kind is JointKind.Comma or JointKind.CommaOr))
            {
                first--;
            }

            if (first < p)
            {
                var run = parts.GetRange(first, p - first).Select(r => r.Shapes[0]).ToList();
                foreach (var list in shapes.SelectMany(s => kind == JointKind.CommaOr ? [Shape.Join(ConditionKind.Any, [.. run, s])] : Lists(run, s)))
                {
                    ended.AddRange(first == 0 ? [new Joined(list, null, null)] : ends[first - 1].SelectMany(e => AfterComma(e, parts[first].Joined, list)));
                }
            }

            ended = [.. ended.DistinctBy(e => (e.Shape.Key, e.Last?.Key))];
            _step();
            if (ended.Count > MaxShapes)
            {
                return null;
            }

            ends.Add(ended);
        }

        return [.. ends[^1].Select(e => e.Shape).DistinctBy(s => s.Key)];
    }

    // A part after a comma. "A, and B, or C": the "or" can be about B only, or about both.
    private static List<Joined> AfterComma(Joined before, JointKind kind, Shape shape)
    {
        if (kind != JointKind.CommaOr)
        {
            return [new Joined(Shape.Join(ConditionKind.All, [before.Shape, shape]), before.Shape, shape)];
        }

        var joined = new List<Joined> { new(Shape.Join(ConditionKind.Any, [before.Shape, shape]), null, null) };
        if (before is { Rest: { } rest, Last: { } last })
        {
            var either = Shape.Join(ConditionKind.Any, [last, shape]);
            joined.Add(new Joined(Shape.Join(ConditionKind.All, [rest, either]), rest, either));
        }

        return joined;
    }

    // The shape with the parts before it added to each "or" that starts where it starts: "A, B or C and D" is any of A, B, and
    // C and D; or any of A, B and C, and also D.
    private static IEnumerable<Shape> Lists(List<Shape> run, Shape shape)
    {
        if (shape.Kind == ConditionKind.Any)
        {
            yield return Shape.Join(ConditionKind.Any, [.. run, .. shape.Parts]);
        }

        if (shape.Kind != ConditionKind.One)
        {
            foreach (var first in Lists(run, shape.Parts[0]))
            {
                yield return Shape.Join(shape.Kind, [first, .. shape.Parts.Skip(1)]);
            }
        }
    }

    // Every order of the joints of the items from one to another, with no comma between them.
    private List<Shape>? Between(List<Item> items, int from, int to)
    {
        var kinds = Enumerable.Range(from, to - from + 1).Select(i => i == from ? ConditionKind.One : IsOr(items[i].Joined) ? ConditionKind.Any : ConditionKind.All).ToArray();
        if (kinds.Skip(1).Distinct().Count() < 2)
        {
            return [Shape.Join(kinds[^1] == ConditionKind.Any ? ConditionKind.Any : ConditionKind.All, [.. Enumerable.Range(from, kinds.Length).Select(Shape.One)])];
        }

        if (kinds.Length > MaxMixed)
        {
            return null;
        }

        // For each run of items and each kind, the ways to cut it in two or more parts of the other kind. The short runs
        // come first.
        var size = kinds.Length;
        var cut = new Dictionary<(int From, int To, ConditionKind Kind), List<Shape>>();
        var rows = new Dictionary<(int From, int To, ConditionKind Kind), List<List<Shape>>>();
        for (var length = 1; length <= size; length++)
        {
            for (var start = 0; start + length <= size; start++)
            {
                var end = start + length - 1;
                foreach (var kind in (ConditionKind[])[ConditionKind.All, ConditionKind.Any])
                {
                    var other = kind == ConditionKind.All ? ConditionKind.Any : ConditionKind.All;
                    var found = new List<List<Shape>>();
                    for (var split = start; split < end; split++)
                    {
                        _step();
                        if (kinds[split + 1] != kind)
                        {
                            continue;
                        }

                        foreach (var first in Whole(start, split, other))
                        {
                            foreach (var rest in rows[(split + 1, end, kind)])
                            {
                                found.Add([first, .. rest]);
                                if (found.Count > MaxShapes)
                                {
                                    return null;
                                }
                            }
                        }
                    }

                    cut[(start, end, kind)] = [.. found.Select(f => Shape.Join(kind, f))];

                    // The last part of a row is one item, or a run of the other kind.
                    rows[(start, end, kind)] = found;
                }

                foreach (var kind in (ConditionKind[])[ConditionKind.All, ConditionKind.Any])
                {
                    var other = kind == ConditionKind.All ? ConditionKind.Any : ConditionKind.All;
                    rows[(start, end, kind)] = [.. rows[(start, end, kind)], .. Whole(start, end, other).Select(w => new List<Shape> { w })];
                }
            }
        }

        var all = cut[(0, size - 1, ConditionKind.All)].Concat(cut[(0, size - 1, ConditionKind.Any)]).ToList();
        return all.Count > MaxShapes ? null : all;

        IReadOnlyList<Shape> Whole(int start, int end, ConditionKind kind) => start == end ? [Shape.One(from + start)] : cut[(start, end, kind)];
    }

    // True when the first "or" after "either" joins a part that starts at the item after it, and no part before it unless
    // another "or" does: "A, either B or C" is not a list of three.
    private static bool StartsAt(Shape shape, int either, List<Item> items)
    {
        var or = items.FindIndex(either + 1, i => IsOr(i.Joined));
        foreach (var node in shape.Nodes().Where(n => n.Kind == ConditionKind.Any))
        {
            if (node.Parts.Skip(1).Any(p => p.First == or))
            {
                return node.Parts[0].First == either || (IsOr(items[either].Joined) && node.Parts.Any(p => p.First == either));
            }
        }

        return false;
    }

    // False when the conditions on a noun are in several parts of a node and the first of those parts also has an item from
    // before the noun phrase: then the noun phrase would be inside the part, and the others outside.
    private bool FitsNouns(Shape shape, List<Item> items)
    {
        foreach (var noun in _nouns)
        {
            var start = _tokens[noun.From].Start;
            var opening = items.FindIndex(i => i.Start <= start && start < i.End);
            if (opening < 0)
            {
                continue;
            }

            foreach (var node in shape.Nodes())
            {
                _step();
                var about = node.Parts.Where(p => p.Items().Any(i => items[i].IsAbout(noun))).ToList();
                if (about.Count >= 2 && about[0].First < opening)
                {
                    return false;
                }
            }
        }

        return true;
    }

    // Takes the adjectives of each noun with conditions in several items out of its item, as an item of its own at the end.
    private List<(Noun Noun, int Item, int Adjectives)> TakeOutAdjectives(List<Item> items)
    {
        var lifts = new List<(Noun Noun, int Item, int Adjectives)>();
        var count = items.Count;
        foreach (var noun in Enumerable.Reverse(_nouns))
        {
            var (start, end) = (_tokens[noun.From].Start, _tokens[noun.To - 1].End);
            if (items.Take(count).Count(i => i.IsAbout(noun)) < 2)
            {
                continue;
            }

            for (var i = 0; i < count; i++)
            {
                var adjectives = items[i].Criteria.Where(c => ReferenceEquals(c.Noun, noun) && c.Start > start && c.Start < end).ToList();
                if (adjectives.Count == 0)
                {
                    continue;
                }

                items[i].Criteria.RemoveAll(adjectives.Contains);
                var item = new Item(items[i].Start);
                item.Criteria.AddRange(adjectives);
                lifts.Add((noun, i, items.Count));
                items.Add(item);
            }
        }

        return lifts;
    }

    // The shape with the adjectives of each noun joined to the smallest part with every condition on the noun; or null when
    // that does not say what the text says.
    private static Shape? Lift(Shape shape, List<(Noun Noun, int Item, int Adjectives)> lifts, List<Item> items)
    {
        var lifted = shape;
        foreach (var (noun, item, adjectives) in lifts)
        {
            if (Lift(lifted, noun, adjectives, items, items[item].IsEmpty ? item : -1) is not { } next)
            {
                return null;
            }

            lifted = next;
        }

        return lifted;
    }

    // The emptied item is the one with the noun phrase when it had only the adjectives, else -1. One that had only the
    // adjectives of another noun says nothing about this one. The adjectives always end beside the emptied item, so no side of
    // an "or" is left with no condition.
    private static Shape? Lift(Shape shape, Noun noun, int adjectives, List<Item> items, int emptied)
    {
        var about = Enumerable.Range(0, shape.Parts.Count).Where(i => shape.Parts[i].Items().Any(p => p == emptied || items[p].IsAbout(noun))).ToList();
        if (about.Count == 1)
        {
            return Lift(shape.Parts[about[0]], noun, adjectives, items, emptied) is { } inner
                ? Shape.Join(shape.Kind, [.. shape.Parts.Select((p, i) => i == about[0] ? inner : p)])
                : null;
        }

        if (about.Count == 0)
        {
            return null;
        }

        // "for female patients or named Smith": one side of the "or" has only the noun.
        if (emptied >= 0 && !(shape.Kind == ConditionKind.All && shape.Parts.Any(p => p.Kind == ConditionKind.One && p.First == emptied)))
        {
            return null;
        }

        var of = Shape.One(adjectives);
        if (shape.Kind == ConditionKind.All)
        {
            return Shape.Join(ConditionKind.All, [.. shape.Parts.Take(about[0]), of, .. shape.Parts.Skip(about[0])]);
        }

        if (!about.All(i => AlwaysAbout(shape.Parts[i])))
        {
            return null;
        }

        var either = Shape.Join(ConditionKind.Any, [.. about.Select(i => shape.Parts[i])]);
        var described = Shape.Join(ConditionKind.All, [of, either]);
        return Shape.Join(ConditionKind.Any, [.. shape.Parts.Take(about[0]), described, .. shape.Parts.Skip(about[0] + 1).Where((_, i) => !about.Contains(i + about[0] + 1))]);

        bool AlwaysAbout(Shape part) => part.Kind switch
        {
            ConditionKind.One => items[part.First].IsAbout(noun),
            ConditionKind.All => part.Parts.Any(AlwaysAbout),
            _ => part.Parts.All(AlwaysAbout),
        };
    }

    // The conditions of a shape: one for each choice of the arrangements inside brackets.
    private List<Condition> Conditions(Shape shape, List<Item> items)
    {
        if (shape.Kind == ConditionKind.One)
        {
            var item = items[shape.First];
            IEnumerable<IReadOnlyList<Condition>> choices = [item.Criteria.Select(Condition.One).ToList()];
            foreach (var group in item.Groups)
            {
                choices = choices.SelectMany(c => group, (before, inside) => (IReadOnlyList<Condition>)[.. before, inside]).Take(MaxReadings + 1).ToList();
            }

            return [.. choices.Where(c => c.Count > 0).Select(c => Condition.Join(ConditionKind.All, c))];
        }

        var all = new List<IReadOnlyList<Condition>> { Array.Empty<Condition>() };
        foreach (var part in shape.Parts)
        {
            _step();
            var inside = Conditions(part, items);
            if (inside.Count > 0)
            {
                all = [.. all.SelectMany(a => inside, (before, one) => (IReadOnlyList<Condition>)[.. before, one]).Take(MaxReadings + 1)];
            }
        }

        return [.. all.Select(a => Condition.Join(shape.Kind, a))];
    }

    // A shape with what it is made of when its last part came after a comma and "and".
    private sealed record Joined(Shape Shape, Shape? Rest, Shape? Last);

    // The items inside one bracket, or of the whole text.
    private sealed class Level(int start)
    {
        public List<Item> Items { get; } = [new Item(start)];

        public List<(Item Item, int At)> Eithers { get; } = [];
    }

    // The criteria and brackets between two joints, which must all match.
    private sealed class Item(int start)
    {
        public int Start { get; } = start;

        public int End { get; set; } = int.MaxValue;

        public JointKind Joined { get; init; }

        // The token of what joins it.
        public int JoinedAt { get; init; } = -1;

        // True after "or" and the subject said again.
        public bool SubjectAgain { get; init; }

        // True when a result option or an include is in it.
        public bool HasOption { get; set; }

        // True after "or" with an option before it that has a comma before it.
        public bool AfterComma { get; set; }

        public List<ParsedCriterion> Criteria { get; } = [];

        // The arrangements inside each bracket.
        public List<List<Condition>> Groups { get; } = [];

        public bool IsEmpty => Criteria.Count == 0 && Groups.Count == 0;

        // True when it has a condition on the same parameter of the same record.
        public bool Says(ParsedCriterion word) =>
            Criteria.Concat(Groups.SelectMany(g => g[0].Criteria())).Any(c => !c.Raw && ReferenceEquals(c.Noun, word.Noun)
                && c.Criterion is ParameterCriterion criterion && word.Criterion is ParameterCriterion said && criterion.Code == said.Code);

        // Each arrangement of a bracket has the same criteria.
        public bool IsAbout(Noun noun) =>
            Criteria.Any(c => EitherOr.IsAbout(c, noun)) || Groups.Any(g => g[0].Criteria().Any(c => EitherOr.IsAbout(c, noun)));
    }

    // One order of the joints: a tree of the numbers of the items.
    private sealed class Shape
    {
        private Shape(ConditionKind kind, int item, IReadOnlyList<Shape> parts)
        {
            Kind = kind;
            Parts = parts;
            First = parts.Count == 0 ? item : parts[0].First;
            Key = parts.Count == 0
                ? item.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : (kind == ConditionKind.All ? "(" : "[") + string.Join(' ', parts.Select(p => p.Key)) + ")";
        }

        public ConditionKind Kind { get; }

        public IReadOnlyList<Shape> Parts { get; }

        public int First { get; }

        public string Key { get; }

        public static Shape One(int item) => new(ConditionKind.One, item, []);

        public static Shape Join(ConditionKind kind, IReadOnlyList<Shape> shapes)
        {
            var parts = shapes.SelectMany(s => s.Kind == kind ? s.Parts : [s]).ToList();
            return parts.Count == 1 ? parts[0] : new Shape(kind, -1, parts);
        }

        /// <summary>
        /// The shape with the numbers of the items in the text, from one whose first items are in another order. Of the parts that
        /// must all match, those items come first, in the order of the text.
        /// </summary>
        public Shape InTextOrder(int[] order) =>
            order.Length < 2 ? this
            : Parts.Count == 0 ? One(First < order.Length ? order[First] : First)
            : Join(Kind, [.. Parts.Select(p => p.InTextOrder(order)).OrderBy(p => Kind == ConditionKind.All && p.Parts.Count == 0 && p.First < order.Length ? p.First : order.Length)]);

        public IEnumerable<Shape> Nodes()
        {
            var pending = new Stack<Shape>();
            pending.Push(this);
            while (pending.Count > 0)
            {
                var next = pending.Pop();
                yield return next;
                foreach (var part in next.Parts)
                {
                    pending.Push(part);
                }
            }
        }

        public IEnumerable<int> Items() => Nodes().Where(n => n.Parts.Count == 0).Select(n => n.First);
    }
}
