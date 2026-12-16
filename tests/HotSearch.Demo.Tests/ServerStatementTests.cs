using HotSearch.Demo.Tool;

namespace HotSearch.Demo.Tests;

public class ServerStatementTests
{
    internal const string Statement = """
        {"resourceType":"CapabilityStatement","fhirVersion":"4.0.1","software":{"name":"Test server"},
         "rest":[{"mode":"server","searchParam":[{"name":"_id"}],
                  "resource":[{"type":"Patient","searchParam":[{"name":"name"},{"name":"birthdate"}]},{"type":"Observation"}]}]}
        """;

    [Fact]
    public void It_reads_the_name_and_version()
    {
        var statement = ServerStatement.Read(Statement);

        Assert.Equal("Test server", statement.Name);
        Assert.Equal("4.0.1", statement.FhirVersion);
    }

    [Fact]
    public void A_statement_without_a_name_is_your_server()
    {
        var statement = ServerStatement.Read("""{"resourceType":"CapabilityStatement","rest":[{"mode":"server"}]}""");

        Assert.Equal("your server", statement.Name);
        Assert.Null(statement.FhirVersion);
        Assert.Null(statement.Supports("Patient", "name"));
    }

    [Fact]
    public void A_blank_name_or_version_is_left_out()
    {
        var statement = ServerStatement.Read(
            """{"resourceType":"CapabilityStatement","fhirVersion":"  ","software":{"name":"   "},"name":"Main","rest":[{"mode":"server"}]}""");

        Assert.Equal("Main", statement.Name);
        Assert.Null(statement.FhirVersion);
    }

    [Fact]
    public void It_reads_the_same_rest_entry_as_the_library()
    {
        var statement = ServerStatement.Read("""
            {"resourceType":"CapabilityStatement","rest":[
              {"mode":" server","resource":[{"type":"Patient","searchParam":[{"name":"name"}]}]},
              {"mode":"server","resource":[{"type":"Patient","searchParam":[{"name":"gender"}]}]}]}
            """);

        Assert.Equal(true, statement.Supports("Patient", "gender"));
        Assert.Equal(false, statement.Supports("Patient", "name"));
    }

    [Theory]
    [InlineData("Patient", "name", true)]
    [InlineData("Patient", "_id", true)]
    [InlineData("Patient", "gender", false)]
    [InlineData("Observation", "code", null)]
    [InlineData("Encounter", "date", false)]
    public void It_says_which_parameters_the_server_lists(string type, string code, bool? expected) =>
        Assert.Equal(expected, ServerStatement.Read(Statement).Supports(type, code));

    [Theory]
    [InlineData("not json", "not valid JSON")]
    [InlineData("""{"resourceType":"Patient"}""", "not a CapabilityStatement")]
    [InlineData("""{"resourceType":"CapabilityStatement"}""", "no rest entry")]
    public void A_text_that_is_not_a_statement_is_an_error(string json, string expected) =>
        Assert.Contains(expected, Assert.Throws<ArgumentException>(() => ServerStatement.Read(json)).Message, StringComparison.Ordinal);

    [Fact]
    public void The_error_is_only_the_reason()
    {
        var error = Assert.Throws<ArgumentException>(() => ServerStatement.Read("not json"));

        Assert.Equal("The capability statement is not valid JSON.", error.Message);
        Assert.Null(error.ParamName);
    }
}
