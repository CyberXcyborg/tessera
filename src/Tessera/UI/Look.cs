using Avalonia.Media;

namespace Tessera.UI;

/// <summary>Named colours for tags, text and block backgrounds, readable in both themes.</summary>
public static class Palette
{
    public static readonly string[] Names = ["stone", "clay", "coral", "amber", "lime", "teal", "sky", "violet", "rose"];
    /// <summary>The first colour that no option uses yet.</summary>
    public static string Next(List<Model.Option> options) => Names.FirstOrDefault(n => options.All(o => o.Color != n)) ?? Names[options.Count % Names.Length];
    static readonly Dictionary<string, (string Light, string LightText, string Dark, string DarkText)> Colors = new()
    {
        ["stone"] = ("#E3E8EC", "#46535F", "#37414F", "#C3CCD6"),
        ["clay"] = ("#EFE0D6", "#7A4A2C", "#4B3A31", "#DDB79D"),
        ["coral"] = ("#FFDDD4", "#B23A1C", "#5A3029", "#FFAB96"),
        ["amber"] = ("#FFEBC2", "#8A5A00", "#54421C", "#FFD27A"),
        ["lime"] = ("#E1F0C8", "#4B6B12", "#3B4A22", "#C2DD8C"),
        ["teal"] = ("#CFECEA", "#0B6460", "#1C4A4A", "#86D6D0"),
        ["sky"] = ("#D6E8FA", "#1F5C94", "#263F5A", "#9CCBF5"),
        ["violet"] = ("#E6DFFA", "#5B3FA6", "#3E3560", "#C6B5F7"),
        ["rose"] = ("#FADCE8", "#A12A5E", "#552C40", "#F5A8C6"),
    };
    static readonly Dictionary<(string, bool, bool), IBrush> Cache = [];

    static IBrush Get(string? name, bool text)
    {
        name = name is not null && Colors.ContainsKey(name) ? name : "stone";
        if (Cache.TryGetValue((name, text, Look.Dark), out var b)) return b;
        var c = Colors[name];
        return Cache[(name, text, Look.Dark)] = new SolidColorBrush(Color.Parse(Look.Dark ? text ? c.DarkText : c.Dark : text ? c.LightText : c.Light));
    }

    public static IBrush Back(string? name) => Get(name, false);
    public static IBrush Text(string? name) => Get(name, true);

    public static readonly Dictionary<string, (string From, string To)> Gradients = new()
    {
        ["lagoon"] = ("#0B7A75", "#7FD1AE"), ["sunrise"] = ("#FF6B4A", "#FFC145"), ["dusk"] = ("#2B2D5B", "#C06C84"),
        ["meadow"] = ("#5B8C2A", "#DDE26A"), ["glacier"] = ("#2E6F9E", "#C9E7F2"), ["plum"] = ("#4B2C6B", "#E08BB4"),
        ["sand"] = ("#B98B5E", "#F3DFC1"), ["ink"] = ("#1D2433", "#5C6B82"),
    };

    public static IBrush Gradient(string name)
    {
        var (a, b) = Gradients.GetValueOrDefault(name, Gradients["lagoon"]);
        return new LinearGradientBrush
        {
            StartPoint = new(0, 0, Avalonia.RelativeUnit.Relative), EndPoint = new(1, 1, Avalonia.RelativeUnit.Relative),
            GradientStops = { new(Color.Parse(a), 0), new(Color.Parse(b), 1) },
        };
    }
}

/// <summary>The program's colours. The brushes are shared and change in place when the theme switches.</summary>
public static class Look
{
    public static bool Dark { get; private set; }
    public static SolidColorBrush Page { get; } = new();
    public static SolidColorBrush Raised { get; } = new();
    public static SolidColorBrush Sunken { get; } = new();
    public static SolidColorBrush Text { get; } = new();
    public static SolidColorBrush Muted { get; } = new();
    public static SolidColorBrush Faint { get; } = new();
    public static SolidColorBrush Line { get; } = new();
    public static SolidColorBrush Hover { get; } = new();
    public static SolidColorBrush Accent { get; } = new();
    public static SolidColorBrush AccentText { get; } = new();
    public static SolidColorBrush Selection { get; } = new();
    public static SolidColorBrush Found { get; } = new();
    public static SolidColorBrush CodeBack { get; } = new();
    public static SolidColorBrush CodeText { get; } = new();
    public static SolidColorBrush Danger { get; } = new();
    public static SolidColorBrush Side { get; } = new();
    public static SolidColorBrush SideText { get; } = new();
    public static SolidColorBrush SideMuted { get; } = new();
    public static SolidColorBrush SideHover { get; } = new();
    public static SolidColorBrush SideActive { get; } = new();

    static Look() => Apply(false);

    public static void Apply(bool dark)
    {
        Dark = dark;
        void Set(SolidColorBrush b, string light, string night) => b.Color = Color.Parse(dark ? night : light);
        Set(Page, "#FFFFFF", "#161B26");
        Set(Raised, "#FFFFFF", "#212838");
        Set(Sunken, "#F3F6F7", "#1C2230");
        Set(Text, "#1D2433", "#E4E9F0");
        Set(Muted, "#5F6C7B", "#9AA7B8");
        Set(Faint, "#94A0AD", "#66748A");
        Set(Line, "#DDE4E8", "#2D3648");
        Set(Hover, "#140B3B45", "#1AB9D6E0");
        Set(Accent, "#0B7A75", "#3DB8AF");
        Set(AccentText, "#FFFFFF", "#0B1A20");
        Set(Selection, "#4D3DB8AF", "#593DB8AF");
        Set(Found, "#FFD978", "#8A6410");
        Set(CodeBack, "#EDF2F3", "#252D3D");
        Set(CodeText, "#B23A1C", "#FFAB96");
        Set(Danger, "#C0351A", "#FF8A70");
        Set(Side, "#1D2433", "#10141D");
        Set(SideText, "#E7ECF2", "#DDE4EC");
        Set(SideMuted, "#8D9BB0", "#7B899D");
        Set(SideHover, "#1FFFFFFF", "#17FFFFFF");
        Set(SideActive, "#33FFFFFF", "#26FFFFFF");
    }
}
