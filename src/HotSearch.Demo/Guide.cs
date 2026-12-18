using System.Text.RegularExpressions;
using static HotSearch.Demo.Direction;

namespace HotSearch.Demo;

/// <summary>A sentence or a query to try.</summary>
/// <param name="Text">The text that goes in the translator.</param>
/// <param name="Expected">
/// What the library gives: the query or the English, the number of readings (<c>3 readings</c>) or the code of the
/// error. Only the tests read it. The page shows what the library gives.
/// </param>
/// <param name="Direction">Which side the text is.</param>
/// <param name="Version">The FHIR version. A version other than R4 is set when the example is picked.</param>
/// <param name="CheckGoogle">
/// True to check the query against the Google Cloud Healthcare API. The check is turned on when the example is picked.
/// </param>
/// <param name="Shows">What a row of the Try list shows, in a few words. Null for an example that is not in that list.</param>
public sealed record GuideExample(
    string Text,
    string Expected,
    Direction Direction = ToQuery,
    FhirVersion Version = FhirVersion.R4,
    bool CheckGoogle = false,
    string? Shows = null)
{
    /// <summary>
    /// What the example needs that a person may not have chosen: its version when that is not R4 (<c>STU3</c>,
    /// <c>R5</c>) and the <c>Google check</c>. When it needs both they are joined with <c> · </c>. Null when it needs
    /// neither.
    /// </summary>
    public string? Tag
    {
        get
        {
            string?[] needs = [Version == FhirVersion.R4 ? null : Version.ToString().ToUpperInvariant(), CheckGoogle ? "Google check" : null];
            var tag = string.Join(" · ", needs.OfType<string>());
            return tag.Length == 0 ? null : tag;
        }
    }
}

/// <summary>A group of examples in the closed list under the Try list.</summary>
/// <param name="Title">The heading.</param>
/// <param name="Examples">The examples.</param>
public sealed record GuideGroup(string Title, IReadOnlyList<GuideExample> Examples);

/// <summary>Examples of one thing that Hotsearch does.</summary>
/// <param name="Title">The heading.</param>
/// <param name="Text">What the examples show.</param>
/// <param name="ShowsMessages">True when the messages are the point. The page then shows the first one.</param>
/// <param name="Examples">The examples.</param>
public sealed partial record GuideSection(string Title, string Text, bool ShowsMessages, IReadOnlyList<GuideExample> Examples)
{
    /// <summary>The id of the section in the page: its title in lower case, with a <c>-</c> between the words.</summary>
    public string Id => NotLetterOrDigit().Replace(Title.ToLowerInvariant(), "-").Trim('-');

    [GeneratedRegex("[^a-z0-9]+", RegexOptions.CultureInvariant)]
    private static partial Regex NotLetterOrDigit();
}

/// <summary>The guided examples of the page.</summary>
public static class Guide
{
    /// <summary>The text in the translator when the page opens.</summary>
    public static GuideExample First { get; } =
        new("patients named Smith born after 1980", "Patient?name=Smith&birthdate=gt1980");

    /// <summary>The short list under the translator: one example for each thing that Hotsearch does.</summary>
    public static IReadOnlyList<GuideExample> Try { get; } =
    [
        new("conditions with code SNOMED 44054006", "Condition?code=http://snomed.info/sct|44054006", Shows: "a coded search"),
        new("observations for patients named Smith", "Observation?patient.name=Smith", Shows: "linked records"),
        new("patients born after 01/02/1980", "2 readings", Shows: "two meanings"),
        new("patients with gender male or born after 1980", "Patient?_filter=gender eq male or birthdate gt 1980", Shows: "a warning"),
        new("pateints named Smith", "unknown-resource", Shows: "a slip with a fix"),
        new("diabetic patients", "unknown-word", Shows: "names are not codes"),
        new("Patient?gender=female&birthdate=ge1980&birthdate=le1990", "female patients born between 1980 and 1990", ToEnglish, Shows: "read a query"),
        new("how many patients by gender", "breakdown-needs-sql", Shows: "needs BigQuery SQL"),
    ];

    /// <summary>The other examples, in groups. They are closed under the Try list.</summary>
    public static IReadOnlyList<GuideGroup> More { get; } =
    [
        new("Find records and follow links",
        [
            new("medication requests with status active or completed", "MedicationRequest?status=active,completed"),
            new("encounters for patient 23 from 2024-01-01 to 2024-06-30", "Encounter?patient=23&date=ge2024-01-01&date=le2024-06-30"),
            new("locations within 10 km of 52.48,-1.89", "Location?near=52.48|-1.89|10|km"),
            new("patients without a gender", "Patient?gender:missing=true"),
            new("patients with an observation with code LOINC 8867-4 and value over 100", "Patient?_has:Observation:patient:code-value-quantity=http://loinc.org|8867-4$gt100"),
            new("observations with component code LOINC 8480-6 and component value over 140", "Observation?component-code-value-quantity=http://loinc.org|8480-6$gt140"),
            new("procedures in the record of patient 23", "Patient/23/Procedure"),
        ]),
        new("Choose what comes back",
        [
            new("patients named Smith including their encounters", "Patient?name=Smith&_revinclude=Encounter:patient"),
            new("diagnostic reports for patient 23 including the performer", "DiagnosticReport?patient=23&_include=DiagnosticReport:performer"),
            new("observations for patient 23 newest first, 10 per page", "Observation?patient=23&_sort=-date&_count=10"),
            new("how many patients named Smith", "Patient?name=Smith&_summary=count"),
            new("patients only identifier and name", "Patient?_elements=identifier,name"),
        ]),
        new("Meanings, warnings and errors",
        [
            new("encounters with a condition", "3 readings"),
            new("observations for patients named Smith with identifier X", "2 readings"),
            new("conditions newest first", "3 readings"),
            new("patients whose gender is not male", "Patient?gender:not=male"),
            new("patients with an observation with code LOINC 8867-4 and status final", "Patient?_has:Observation:patient:code=http://loinc.org|8867-4&_has:Observation:patient:status=final"),
            new("patients whose GP is named Jones", "Patient?general-practitioner.name=Jones"),
            new("observations in the last 7 days", "Observation?date=ge2026-12-08"),
            new("patients without an observation", "cannot-search-for-absence"),
            new("patients with gender mail", "unknown-code"),
        ]),
        new("Read a query",
        [
            new("Patient?_has:Observation:patient:code=http://loinc.org|8867-4&birthdate=gt1980", "patients with an observation with code LOINC 8867-4, and born after 1980", ToEnglish),
            new("Observation?patient=23&_sort=-date&_count=5", "observations for patient 23, newest first, 5 per page", ToEnglish),
        ]),
        new("Other versions and servers",
        [
            new("medication requests including the medication then including their manufacturer", "MedicationRequest?_include=MedicationRequest:medication&_include:recurse=Medication:manufacturer", Version: FhirVersion.Stu3),
            new("patients named Smith at most 500 in total", "Patient?name=Smith&_maxresults=500", Version: FhirVersion.R5),
            new("patients in list 42", "Patient?_list=42", CheckGoogle: true),
            new("how many patients", "Patient?_summary=count", CheckGoogle: true),
        ]),
    ];

    /// <summary>Every example: <see cref="First"/>, then <see cref="Try"/>, then <see cref="More"/> in order.</summary>
    public static IEnumerable<GuideExample> All => Try.Prepend(First).Concat(More.SelectMany(g => g.Examples));

    /// <summary>The sections in the order of the old page.</summary>
    public static IReadOnlyList<GuideSection> Sections { get; } =
    [
        new("Find records", "Name what you want. Then say what must be true of it.", false,
        [
            new("patients named Smith born after 1980", "Patient?name=Smith&birthdate=gt1980"),
            new("medication requests with status active or completed", "MedicationRequest?status=active,completed"),
            new("conditions with code SNOMED 44054006", "Condition?code=http://snomed.info/sct|44054006"),
            new("encounters for patient 23 from 2024-01-01 to 2024-06-30", "Encounter?patient=23&date=ge2024-01-01&date=le2024-06-30"),
            new("locations within 10 km of 52.48,-1.89", "Location?near=52.48|-1.89|10|km"),
            new("patients without a gender", "Patient?gender:missing=true"),
        ]),
        new("Follow links between records", "One sentence can ask about a record and the records it is linked to.", false,
        [
            new("observations for patients named Smith", "Observation?patient.name=Smith"),
            new("patients with an observation with code LOINC 8867-4 and value over 100", "Patient?_has:Observation:patient:code-value-quantity=http://loinc.org|8867-4$gt100"),
            new("observations with component code LOINC 8480-6 and component value over 140", "Observation?component-code-value-quantity=http://loinc.org|8480-6$gt140"),
            new("procedures in the record of patient 23", "Patient/23/Procedure"),
        ]),
        new("Choose what comes back", "Bring linked records along, sort, count or ask for less of each record.", false,
        [
            new("patients named Smith including their encounters", "Patient?name=Smith&_revinclude=Encounter:patient"),
            new("diagnostic reports for patient 23 including the performer", "DiagnosticReport?patient=23&_include=DiagnosticReport:performer"),
            new("observations for patient 23 newest first, 10 per page", "Observation?patient=23&_sort=-date&_count=10"),
            new("how many patients named Smith", "Patient?name=Smith&_summary=count"),
            new("patients only identifier and name", "Patient?_elements=identifier,name"),
        ]),
        new("When a sentence has more than one meaning", "Hotsearch does not guess. It gives every meaning, each with English that can only mean that one.", false,
        [
            new("patients born after 01/02/1980", "2 readings"),
            new("encounters with a condition", "3 readings"),
            new("observations for patients named Smith with identifier X", "2 readings"),
            new("conditions newest first", "3 readings"),
        ]),
        new("When a search could surprise you", "Some searches find more than the sentence says. Others need something that many servers lack. The query comes with a warning or a note.", true,
        [
            new("patients with gender male or born after 1980", "Patient?_filter=gender eq male or birthdate gt 1980"),
            new("patients with an observation with code LOINC 8867-4 and status final", "Patient?_has:Observation:patient:code=http://loinc.org|8867-4&_has:Observation:patient:status=final"),
            new("patients whose GP is named Jones", "Patient?general-practitioner.name=Jones"),
            new("observations in the last 7 days", "Observation?date=ge2026-12-08"),
        ]),
        new("When there is no right query", "A near match would answer a different question. These are errors that say why. When a word looks like a slip, the translator offers the likely one.", true,
        [
            new("patients without an observation", "cannot-search-for-absence"),
            new("diabetic patients", "unknown-word"),
            new("patients with gender mail", "unknown-code"),
            new("pateints named Smith", "unknown-resource"),
        ]),
        new("Check a server", "FHIR servers differ. These are checked against what Google says its Cloud Healthcare API supports.", true,
        [
            new("patients in list 42", "Patient?_list=42", CheckGoogle: true),
            new("how many patients", "Patient?_summary=count", CheckGoogle: true),
        ]),
        new("Other versions of FHIR", "The same sentence can need another query in STU3 or R5. Both are less tested than R4.", false,
        [
            new("medication requests including the medication then including their manufacturer", "MedicationRequest?_include=MedicationRequest:medication&_include:recurse=Medication:manufacturer", Version: FhirVersion.Stu3),
            new("patients named Smith at most 500 in total", "Patient?name=Smith&_maxresults=500", Version: FhirVersion.R5),
        ]),
        new("Read a query", "Paste a query to see what it asks. Here the query is yours. The English is the answer.", false,
        [
            new("Patient?_has:Observation:patient:code=http://loinc.org|8867-4&birthdate=gt1980", "patients with an observation with code LOINC 8867-4, and born after 1980", ToEnglish),
            new("Patient?gender=female&birthdate=ge1980&birthdate=le1990", "female patients born between 1980 and 1990", ToEnglish),
            new("Observation?patient=23&_sort=-date&_count=5", "observations for patient 23, newest first, 5 per page", ToEnglish),
        ]),
    ];

    /// <summary>
    /// The id of an example in the page: the id of its section and its number there, counted from 1. Null for an
    /// example that is in no section.
    /// </summary>
    public static string? IdOf(GuideExample example)
    {
        foreach (var section in Sections)
        {
            for (var i = 0; i < section.Examples.Count; i++)
            {
                if (section.Examples[i] == example)
                {
                    return $"{section.Id}-{i + 1}";
                }
            }
        }

        return null;
    }
}
