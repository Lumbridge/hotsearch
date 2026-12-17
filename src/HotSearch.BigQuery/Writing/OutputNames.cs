using System.Globalization;
using HotSearch.BigQuery.Sql;

namespace HotSearch.BigQuery.Writing;

/// <summary>
/// The names of the output columns of one breakdown. Each passes <see cref="Names.IsField"/>. A name is the parameter
/// code in lower case. Each character other than a to z, 0 to 9 and _ becomes _. A name that starts with a digit gets
/// _ in front. A suffix such as system follows after _. A name already given gets _2, _3 and so on. BigQuery compares
/// column names with no regard to case. So does this class. A name is written with <see cref="SqlText.Field"/>, which
/// quotes a reserved word.
/// </summary>
internal sealed class OutputNames
{
    private readonly HashSet<string> _given = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A name that no other column of the breakdown has, such as code_system for code and system.</summary>
    /// <param name="code">The parameter code or the name of a measure, such as count.</param>
    /// <param name="suffix">What follows the code. Empty for none.</param>
    public string Add(string code, string suffix = "")
    {
        var name = Of(code) + (suffix.Length == 0 ? string.Empty : "_" + suffix);
        var given = name;
        for (var n = 2; !_given.Add(given); n++)
        {
            given = name + "_" + n.ToString(CultureInfo.InvariantCulture);
        }

        return given;
    }

    /// <summary>The name of a parameter code, such as general_practitioner for general-practitioner.</summary>
    internal static string Of(string code)
    {
        var name = new string([.. code.ToLowerInvariant().Select(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_' ? c : '_')]);
        return name.Length == 0 || char.IsAsciiDigit(name[0]) ? "_" + name : name;
    }
}
