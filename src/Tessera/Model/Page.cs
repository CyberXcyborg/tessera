using System.Text.Json.Serialization;

namespace Tessera.Model;

/// <summary>A page, a database (has a Schema), or a database row (its parent is a database).</summary>
public sealed class Page
{
    [JsonIgnore] public string Id { get; set; } = Ids.New();
    [JsonIgnore] public string? ParentId { get; set; }
    [JsonIgnore] public string Title { get; set; } = "";
    [JsonIgnore] public double Sort { get; set; }
    [JsonIgnore] public DateTime Created { get; set; } = DateTime.UtcNow;
    [JsonIgnore] public DateTime Updated { get; set; } = DateTime.UtcNow;
    [JsonIgnore] public DateTime? Trashed { get; set; }
    /// <summary>Account that last changed the page; null in a local workspace.</summary>
    [JsonIgnore] public string? Editor { get; set; }

    public string? Icon { get; set; }
    /// <summary>"gradient:name" or the file name of an attachment.</summary>
    public string? Cover { get; set; }
    public bool Favorite { get; set; }
    public string? Font { get; set; }
    public bool SmallText { get; set; }
    public bool FullWidth { get; set; }
    public bool Locked { get; set; }
    public Schema? Schema { get; set; }
    /// <summary>Row values by property id, in the text form described on <see cref="PropType"/>.</summary>
    public Dictionary<string, string> Props { get; set; } = [];

    [JsonIgnore] public bool IsDatabase => Schema is not null;
    public void Take(Page o)
    {
        (ParentId, Title, Sort, Created, Updated, Trashed, Editor) = (o.ParentId, o.Title, o.Sort, o.Created, o.Updated, o.Trashed, o.Editor);
        (Icon, Cover, Favorite, Font, SmallText, FullWidth, Locked) = (o.Icon, o.Cover, o.Favorite, o.Font, o.SmallText, o.FullWidth, o.Locked);
        (Schema, Props) = (o.Schema, o.Props);
    }

    [JsonIgnore] public string Name => Title.Length > 0 ? Title : "Untitled";
}

/// <summary>
/// Stored text form: Number "12.5"; Checkbox "1"; Date "2026-01-31", "2026-01-31T09:30" or "start/end";
/// Select and Status an option id; MultiSelect, Relation and Person comma-separated ids.
/// </summary>
public enum PropType
{
    Title, Text, Number, Select, MultiSelect, Status, Date, Checkbox, Url, Email, Phone,
    Relation, Rollup, Formula, Created, Updated, Person, Editor,
}

public sealed class Option
{
    public string Id { get; set; } = Ids.New();
    public string Name { get; set; } = "";
    public string Color { get; set; } = "stone";
}

public sealed class Property
{
    public string Id { get; set; } = Ids.New();
    public string Name { get; set; } = "";
    public PropType Type { get; set; }
    public List<Option> Options { get; set; } = [];
    /// <summary>Number display: null, "comma", "percent", or a currency sign.</summary>
    public string? Format { get; set; }
    public string? Formula { get; set; }
    /// <summary>Relation: target database id. Rollup: id of the relation property used.</summary>
    public string? Target { get; set; }
    public string? RollupProperty { get; set; }
    public string? RollupFunction { get; set; }

    [JsonIgnore] public bool ReadOnly => Type is PropType.Rollup or PropType.Formula or PropType.Created or PropType.Updated or PropType.Editor;
    [JsonIgnore] public bool HasOptions => Type is PropType.Select or PropType.MultiSelect or PropType.Status;
}

public enum ViewType { Table, Board, List, Gallery, Calendar, Timeline, Chart }

public sealed class Filter
{
    public string Property { get; set; } = "";
    public string Op { get; set; } = "contains";
    public string Value { get; set; } = "";
}

public sealed class SortRule
{
    public string Property { get; set; } = "";
    public bool Descending { get; set; }
}

public sealed class View
{
    public string Id { get; set; } = Ids.New();
    public string Name { get; set; } = "";
    public ViewType Type { get; set; }
    public List<Filter> Filters { get; set; } = [];
    public bool MatchAny { get; set; }
    public List<SortRule> Sorts { get; set; } = [];
    public string? GroupBy { get; set; }
    public string? DateProperty { get; set; }
    public List<string> Hidden { get; set; } = [];
    public Dictionary<string, double> Widths { get; set; } = [];
    public Dictionary<string, string> Totals { get; set; } = [];
}

public sealed class Schema
{
    public List<Property> Properties { get; set; } = [];
    public List<View> Views { get; set; } = [];

    public Property? Find(string? id) => Properties.FirstOrDefault(p => p.Id == id);
    public Property Title => Properties.First(p => p.Type == PropType.Title);

    public static List<Option> StatusOptions() =>
    [
        new() { Name = "To do", Color = "stone" },
        new() { Name = "Doing", Color = "sky" },
        new() { Name = "Done", Color = "teal" },
    ];

    public static Schema Default(ViewType view = ViewType.Table)
    {
        var s = new Schema
        {
            Properties =
            [
                new() { Name = "Name", Type = PropType.Title },
                new() { Name = "Status", Type = PropType.Status, Options = StatusOptions() },
                new() { Name = "Date", Type = PropType.Date },
                new() { Name = "Tags", Type = PropType.MultiSelect },
            ],
        };
        s.Views.Add(new View { Name = view.ToString(), Type = view });
        return s;
    }
}
