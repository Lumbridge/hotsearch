namespace HotSearch.Demo.Tests;

public class QueryPartsTests
{
    private static string Shape(string query) =>
        string.Join(' ', QueryParts.Split(query).Select(p => $"{p.Kind.ToString()[0]}[{p.Text}]"));

    [Theory]
    [InlineData("Patient", "P[Patient]")]
    [InlineData("Patient/23/Procedure", "P[Patient/23/Procedure]")]
    [InlineData("Patient?name=Smith&gender:not=male", "P[Patient] S[?] N[name] S[=] V[Smith] S[&] N[gender:not] S[=] V[male]")]
    [InlineData("?_type=Observation", "S[?] N[_type] S[=] V[Observation]")]
    [InlineData("?", "S[?]")]
    [InlineData("Patient?name=a=b", "P[Patient] S[?] N[name] S[=] V[a=b]")]
    [InlineData("Patient?name", "P[Patient] S[?] N[name]")]
    [InlineData("POST Patient/_search\nname=Smith", "P[POST Patient/_search] S[\n] N[name] S[=] V[Smith]")]
    [InlineData("", "")]
    public void A_query_has_parts(string query, string expected) => Assert.Equal(expected, Shape(query));

    [Theory]
    [InlineData("Patient?name=Smith&&x==&=")]
    [InlineData("a\nb?c=d\ne")]
    [InlineData("&?=")]
    public void The_parts_joined_are_the_query(string query) =>
        Assert.Equal(query, string.Concat(QueryParts.Split(query).Select(p => p.Text)));
}
