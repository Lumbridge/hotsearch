using System.Globalization;
using System.Text.RegularExpressions;

namespace HotSearch.Demo.Tests;

/// <summary>
/// The site's colours: a light palette and a dark one under the same names in app.css, each readable, and no colour
/// written anywhere else.
/// </summary>
public partial class ThemeTests
{
    private const string Light = "light";
    private const string Dark = "dark";

    // The stylesheets of the site.
    private static readonly string[] Sheets = ["app.css", "command-line/command-line.css"];

    // Text against its background, at 4.5:1.
    private static readonly (string Foreground, string Background)[] Text =
    [
        // Words, links and placeholders: on the page, in a pane, in a status line and in a row under the pointer.
        .. Each(["text", "muted", "faint", "link"], ["page", "pane", "bar", "hover"]),
        // The colours of a query: in the answer's pane, in a code block and in a row of examples.
        .. Each(["path", "name", "value", "prefix"], ["page", "pane", "bar", "hover"]),
        // Messages: in the notes, in the answer's status line, in Settings and in a meaning under the pointer.
        .. Each(["error", "warning", "note"], ["page", "pane", "bar", "hover"]),
        // The filled button and the chosen part of a choice. The error bar.
        ("button-text", "button"), ("button-text", "button-hover"), ("page", "error"),
    ];

    // Marks that are not text, at 3:1: the focus ring, the underlines that mark a problem in the box and the edge of
    // a field.
    private static readonly (string Foreground, string Background)[] Marks =
    [
        .. Each(["focus"], ["page", "pane", "bar", "hover"]),
        .. Each(["error", "warning", "note"], ["pane"]),
        .. Each(["field-line"], ["page", "pane"]),
    ];

    [Fact]
    public void Both_palettes_name_the_same_colours()
    {
        Assert.Equal(Palette(Light).Keys.Order(StringComparer.Ordinal), Palette(Dark).Keys.Order(StringComparer.Ordinal));
        Assert.Equal("light", Declarations(Light)["color-scheme"]);
        Assert.Equal("dark", Declarations(Dark)["color-scheme"]);
    }

    [Fact]
    public void No_colour_is_written_outside_the_palettes()
    {
        var written = new List<string>();
        foreach (var sheet in Sheets)
        {
            // The palettes are app.css's. A :root rule in another sheet is checked like any other rule.
            var css = Comment().Replace(Css(sheet), "");
            css = sheet == "app.css" ? Root().Replace(css, "") : css;
            foreach (Match block in Block().Matches(css))
            {
                written.AddRange(Colour.Matches(block.Groups[1].Value).Select(m => $"{sheet}: {m.Value}"));
            }
        }

        Assert.Equal([], written);
    }

    [Fact]
    public void The_focus_ring_reads_on_the_error_bar()
    {
        var ring = Assert.Single(ErrorBarFocus().Matches(Comment().Replace(Css("app.css"), ""))).Groups[1].Value;
        foreach (var theme in new[] { Light, Dark })
        {
            var ratio = Contrast(Palette(theme)[ring], Palette(theme)["error"]);
            Assert.True(ratio >= 3, $"The focus ring on the error bar in {theme}: {ratio:0.00}:1, less than 3:1.");
        }
    }

    [Fact]
    public void The_dark_palette_is_only_for_the_screen() =>
        // A printer leaves the dark backgrounds out. Pale text would be lost on white paper. On a screen a page is dark
        // until the switch makes it light. A page whose script did not run is dark too.
        Assert.Matches(DarkForTheScreen(), Comment().Replace(Css("app.css"), ""));

    [Fact]
    public void The_switch_changes_on_hover_only_with_a_mouse()
    {
        // On a touch screen a tap leaves the hover on. The switch would keep its hover colour after a tap.
        var css = Comment().Replace(Css("app.css"), "");
        Assert.Equal(1, SwitchHover().Count(css));
        Assert.Matches(SwitchHoverForAMouse(), css);
    }

    [Fact]
    public void The_switch_is_hidden_when_no_script_ran() =>
        // theme.js always sets data-theme. Without it no script ran, and the switch could do nothing.
        Assert.Matches(SwitchWithoutScript(), Comment().Replace(Css("app.css"), ""));

    [Fact]
    public void Every_palette_colour_is_written_in_six_hex_digits()
    {
        // A colour written another way would be left out of the checks of its contrast.
        foreach (var theme in new[] { Light, Dark })
        {
            Assert.All(Palette(theme), colour => Assert.Matches(Hex(), colour.Value));
        }
    }

    [Theory]
    [MemberData(nameof(Pairs))]
    public void A_colour_is_readable_on_its_background(string theme, string foreground, string background, double least)
    {
        var palette = Palette(theme);
        var ratio = Contrast(palette[foreground], palette[background]);

        Assert.True(ratio >= least, $"{foreground} on {background} in {theme}: {ratio:0.00}:1, less than {least}:1.");
    }

    public static TheoryData<string, string, string, double> Pairs()
    {
        var pairs = new TheoryData<string, string, string, double>();
        foreach (var theme in new[] { Light, Dark })
        {
            foreach (var (foreground, background) in Text)
            {
                pairs.Add(theme, foreground, background, 4.5);
            }

            foreach (var (foreground, background) in Marks)
            {
                pairs.Add(theme, foreground, background, 3);
            }
        }

        return pairs;
    }

    // Each colour on each background.
    private static IEnumerable<(string Foreground, string Background)> Each(string[] foregrounds, string[] backgrounds) =>
        foregrounds.SelectMany(f => backgrounds.Select(b => (f, b)));

    // The colours of a palette, by name without the dashes.
    private static Dictionary<string, string> Palette(string theme) =>
        Declarations(theme)
            .Where(d => d.Key.StartsWith("--", StringComparison.Ordinal) && Colour.IsMatch(d.Value))
            .ToDictionary(d => d.Key[2..], d => d.Value, StringComparer.Ordinal);

    // What the palette's rule declares: :root for light, :root:not([data-theme="light"]) for dark.
    private static Dictionary<string, string> Declarations(string theme)
    {
        var css = Comment().Replace(Css("app.css"), "");
        var rule = Assert.Single(Root().Matches(css), m => m.Groups[1].Value == (theme == Dark ? ":not([data-theme=\"light\"])" : ""));
        return rule.Groups[2].Value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(d => d.Split(':', 2, StringSplitOptions.TrimEntries))
            .ToDictionary(d => d[0], d => d[1], StringComparer.Ordinal);
    }

    // The contrast of two colours, as WCAG 2 reckons it.
    private static double Contrast(string one, string other)
    {
        var (a, b) = (Luminance(one), Luminance(other));
        return (Math.Max(a, b) + .05) / (Math.Min(a, b) + .05);
    }

    private static double Luminance(string hex)
    {
        double Channel(int at)
        {
            var c = int.Parse(hex.AsSpan(at, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255d;
            return c <= .04045 ? c / 12.92 : Math.Pow((c + .055) / 1.055, 2.4);
        }

        return .2126 * Channel(1) + .7152 * Channel(3) + .0722 * Channel(5);
    }

    private static string Css(string sheet) =>
        File.ReadAllText(Path.Combine(PagesTests.Repository().FullName, "src", "HotSearch.Demo", "wwwroot", sheet));

    [GeneratedRegex(@"/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex Comment();

    // A palette's rule: its selector after :root, and its declarations.
    [GeneratedRegex(@"(?<![\w-]):root(\[[^\]]*\]|:not\(\[[^\]]*\]\))?\s*\{([^{}]*)\}")]
    private static partial Regex Root();

    // The declarations of a rule, without the rules around it.
    [GeneratedRegex(@"\{([^{}]*)\}")]
    private static partial Regex Block();

    [GeneratedRegex(@"#blazor-error-ui a:focus-visible\s*\{\s*outline-color:\s*var\(--([\w-]+)\);\s*\}")]
    private static partial Regex ErrorBarFocus();

    [GeneratedRegex(@"@media screen\s*\{\s*:root:not\(\[data-theme=""light""\]\)\s*\{")]
    private static partial Regex DarkForTheScreen();

    [GeneratedRegex(@":root:not\(\[data-theme\]\) \.bar \.theme\s*\{\s*display:\s*none;\s*\}")]
    private static partial Regex SwitchWithoutScript();

    [GeneratedRegex(@"\.bar \.theme:hover")]
    private static partial Regex SwitchHover();

    [GeneratedRegex(@"@media \(hover: hover\)\s*\{\s*\.bar \.theme:hover")]
    private static partial Regex SwitchHoverForAMouse();

    [GeneratedRegex("^#[0-9a-fA-F]{6}$")]
    private static partial Regex Hex();

    // The colours that CSS knows by name.
    private static readonly string[] Named =
    [
        "aliceblue", "antiquewhite", "aqua", "aquamarine", "azure", "beige", "bisque", "black", "blanchedalmond",
        "blue", "blueviolet", "brown", "burlywood", "cadetblue", "chartreuse", "chocolate", "coral", "cornflowerblue",
        "cornsilk", "crimson", "cyan", "darkblue", "darkcyan", "darkgoldenrod", "darkgray", "darkgreen", "darkgrey",
        "darkkhaki", "darkmagenta", "darkolivegreen", "darkorange", "darkorchid", "darkred", "darksalmon",
        "darkseagreen", "darkslateblue", "darkslategray", "darkslategrey", "darkturquoise", "darkviolet", "deeppink",
        "deepskyblue", "dimgray", "dimgrey", "dodgerblue", "firebrick", "floralwhite", "forestgreen", "fuchsia",
        "gainsboro", "ghostwhite", "gold", "goldenrod", "gray", "green", "greenyellow", "grey", "honeydew", "hotpink",
        "indianred", "indigo", "ivory", "khaki", "lavender", "lavenderblush", "lawngreen", "lemonchiffon", "lightblue",
        "lightcoral", "lightcyan", "lightgoldenrodyellow", "lightgray", "lightgreen", "lightgrey", "lightpink",
        "lightsalmon", "lightseagreen", "lightskyblue", "lightslategray", "lightslategrey", "lightsteelblue",
        "lightyellow", "lime", "limegreen", "linen", "magenta", "maroon", "mediumaquamarine", "mediumblue",
        "mediumorchid", "mediumpurple", "mediumseagreen", "mediumslateblue", "mediumspringgreen", "mediumturquoise",
        "mediumvioletred", "midnightblue", "mintcream", "mistyrose", "moccasin", "navajowhite", "navy", "oldlace",
        "olive", "olivedrab", "orange", "orangered", "orchid", "palegoldenrod", "palegreen", "paleturquoise",
        "palevioletred", "papayawhip", "peachpuff", "peru", "pink", "plum", "powderblue", "purple", "rebeccapurple",
        "red", "rosybrown", "royalblue", "saddlebrown", "salmon", "sandybrown", "seagreen", "seashell", "sienna",
        "silver", "skyblue", "slateblue", "slategray", "slategrey", "snow", "springgreen", "steelblue", "tan", "teal",
        "thistle", "tomato", "turquoise", "violet", "wheat", "white", "whitesmoke", "yellow", "yellowgreen"
    ];

    // A colour written as a value: hex, a colour function, or a colour by name.
    private static readonly Regex Colour = new(
        $@"#[0-9a-fA-F]{{3,8}}\b|\b(?:rgba?|hsla?|hwb|lab|lch|oklab|oklch|color-mix)\(|(?<![\w-])(?:{string.Join('|', Named)})(?![\w(-])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}
