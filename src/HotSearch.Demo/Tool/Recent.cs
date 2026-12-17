namespace HotSearch.Demo.Tool;

/// <summary>A text that was used and which side it was.</summary>
public sealed record RecentText(string Text, Direction Direction);

/// <summary>
/// The texts that were used in this page, newest first. It lives in memory only: because a text can contain patient
/// details, it is never kept.
/// </summary>
public sealed class Recent
{
    /// <summary>The most texts in the list.</summary>
    public const int Max = 20;

    private readonly List<RecentText> _items = [];

    /// <summary>The texts, newest first.</summary>
    public IReadOnlyList<RecentText> Items => _items;

    /// <summary>Puts a text first. An equal text that is already in the list moves. A blank text is left out.</summary>
    public void Add(string text, Direction direction)
    {
        ArgumentNullException.ThrowIfNull(text);
        var trimmed = text.Trim();
        if (trimmed.Length == 0)
        {
            return;
        }

        _items.RemoveAll(r => r.Text == trimmed);
        _items.Insert(0, new RecentText(trimmed, direction));
        if (_items.Count > Max)
        {
            _items.RemoveRange(Max, _items.Count - Max);
        }
    }

    /// <summary>Empties the list.</summary>
    public void Clear() => _items.Clear();
}
