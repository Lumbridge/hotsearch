namespace HotSearch.Tests.Model;

public class ValueListTests
{
    [Fact]
    public void Lists_with_equal_items_are_equal_and_have_the_same_hash_code()
    {
        ValueList<string> a = ["x", "y"];
        ValueList<string> b = ["x", "y"];
        Assert.Equal(a, b);
        Assert.True(a.Equals((object)b));
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
    }

    [Fact]
    public void Lists_with_different_items_or_order_are_not_equal()
    {
        ValueList<string> a = ["x", "y"];
        Assert.NotEqual(a, (ValueList<string>)["y", "x"]);
        Assert.NotEqual(a, (ValueList<string>)["x"]);
        Assert.False(a.Equals(null));
    }

    [Fact]
    public void Empty_lists_are_equal()
    {
        ValueList<int> fromExpression = [];
        Assert.Equal(new ValueList<int>(), fromExpression);
        Assert.Equal(new ValueList<int>([]), fromExpression);
        Assert.Equal(new ValueList<int>().GetHashCode(), fromExpression.GetHashCode());
        Assert.Empty(fromExpression);
    }

    [Fact]
    public void The_list_copies_its_source()
    {
        var source = new List<string> { "a" };
        var list = new ValueList<string>(source);
        source.Add("b");
        Assert.Single(list);
        Assert.Equal("a", list[0]);
    }

    [Fact]
    public void Records_that_hold_lists_compare_by_value()
    {
        Assert.Equal(new AllTypesScope(["A", "B"]), new AllTypesScope(["A", "B"]));
        Assert.Equal(new ResultOptions(), new ResultOptions());
        Assert.Empty(new ResultOptions().Sort);
        Assert.Empty(new ResultOptions().Elements);
    }

    [Fact]
    public void A_null_source_throws() =>
        Assert.Throws<ArgumentNullException>(() => new ValueList<string>(null!));
}
