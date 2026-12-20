using System.Globalization;
using Tessera.Model;
using Tessera.Storage;

namespace Tessera.Database;

/// <summary>Reads typed values out of database rows and applies a view's filters, sorting, grouping and totals.</summary>
public sealed class Rows(Workspace ws, Page db)
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    public Workspace Workspace => ws;
    public Page Db => db;
    public Schema Schema => db.Schema!;

    // ---- values

    public static string[] List(Page row, Property p) => row.Props.GetValueOrDefault(p.Id, "").Split(',', StringSplitOptions.RemoveEmptyEntries);

    public static (DateTime Start, DateTime? End, bool HasTime)? Dates(Page row, Property p)
    {
        var parts = row.Props.GetValueOrDefault(p.Id, "").Split('/');
        if (!DateTime.TryParse(parts[0], Inv, DateTimeStyles.None, out var start)) return null;
        DateTime? end = parts.Length > 1 && DateTime.TryParse(parts[1], Inv, DateTimeStyles.None, out var e) ? e : null;
        return (start, end, parts[0].Contains('T'));
    }

    public static string DateValue(DateTime start, DateTime? end, bool time)
    {
        string format = time ? "yyyy-MM-ddTHH:mm" : "yyyy-MM-dd";
        return start.ToString(format, Inv) + (end is { } e && e > start ? "/" + e.ToString(format, Inv) : "");
    }

    public static string NumberText(double n, string? format) => format switch
    {
        null => n.ToString("0.##########", Inv),
        "comma" => n.ToString("#,0.##", CultureInfo.CurrentCulture),
        "percent" => (n * 100).ToString("0.##", CultureInfo.CurrentCulture) + " %",
        _ => $"{n.ToString("#,0.00", CultureInfo.CurrentCulture)} {format}",
    };

    /// <summary>A value for comparing and calculating: double, string, bool, DateTime or null.</summary>
    public object? Value(Page row, Property p, int depth = 0)
    {
        if (depth > 12) throw new FormatException("The formula refers to itself");
        string raw = row.Props.GetValueOrDefault(p.Id, "");
        return p.Type switch
        {
            PropType.Title => row.Title,
            PropType.Number => double.TryParse(raw, NumberStyles.Float, Inv, out var n) ? n : null,
            PropType.Checkbox => raw == "1",
            PropType.Date => Dates(row, p)?.Start,
            PropType.Created => row.Created.ToLocalTime(),
            PropType.Updated => row.Updated.ToLocalTime(),
            PropType.Select or PropType.Status or PropType.MultiSelect => string.Join(", ", Options(row, p).Select(o => o.Name)),
            PropType.Person => string.Join(", ", List(row, p).Select(MemberName)),
            PropType.Editor => MemberName(row.Editor),
            PropType.Relation => string.Join(", ", Related(row, p).Select(r => r.Name)),
            PropType.Formula => Formula.Evaluate(p.Formula is { Length: > 0 } f ? f : "\"\"", name =>
                Value(row, Schema.Properties.FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                    ?? throw new FormatException($"There is no property \"{name}\""), depth + 1)),
            PropType.Rollup => Rollup(row, p, depth),
            _ => raw,
        };
    }

    public string MemberName(string? id) => id is null ? "" : ws.Members.FirstOrDefault(m => m.Id == id)?.Name ?? "Former member";

    /// <summary>As <see cref="Value"/>, but a broken formula counts as empty.</summary>
    object? Safe(Page row, Property p) { try { return Value(row, p); } catch (FormatException) { return null; } }

    public string Text(Page row, Property p)
    {
        try
        {
            if (p.Type == PropType.Date && Dates(row, p) is { } d)
            {
                string Show(DateTime t) => t.ToString(d.HasTime ? "d MMM yyyy HH:mm" : "d MMM yyyy", CultureInfo.CurrentCulture);
                return Show(d.Start) + (d.End is { } e ? " → " + Show(e) : "");
            }
            return Value(row, p) switch { double n => NumberText(n, p.Format), var v => Formula.Text(v) };
        }
        catch (FormatException e) { return "⚠ " + e.Message; }
    }

    public static IEnumerable<Option> Options(Page row, Property p) => List(row, p).Select(id => p.Options.FirstOrDefault(o => o.Id == id)).OfType<Option>();

    public IEnumerable<Page> Related(Page row, Property p) =>
        List(row, p).Select(id => ws.Pages.GetValueOrDefault(id)).OfType<Page>().Where(r => !ws.IsTrashed(r));

    object? Rollup(Page row, Property p, int depth)
    {
        if (Schema.Find(p.Target) is not { Type: PropType.Relation } relation || ws.Pages.GetValueOrDefault(relation.Target ?? "") is not { IsDatabase: true } other) return null;
        var rows = new Rows(ws, other);
        var target = other.Schema!.Find(p.RollupProperty) ?? other.Schema.Title;
        return Aggregate(p.RollupFunction ?? "count", [.. Related(row, relation).Select(r => rows.Value(r, target, depth + 1))]);
    }

    // ---- totals

    public static readonly string[] Functions = ["count", "filled", "empty", "unique", "percent filled", "sum", "average", "min", "max", "list"];

    public static object? Aggregate(string function, List<object?> values)
    {
        var filled = values.Where(v => v is not (null or "" or false)).ToList();
        var numbers = filled.OfType<double>().ToList();
        return function switch
        {
            "count" => (double)values.Count,
            "filled" => (double)filled.Count,
            "empty" => (double)(values.Count - filled.Count),
            "unique" => (double)filled.Select(Formula.Text).Distinct().Count(),
            "percent filled" => values.Count == 0 ? null : Math.Round(100.0 * filled.Count / values.Count) + " %",
            "sum" => numbers.Sum(),
            "average" => numbers.Count == 0 ? null : numbers.Average(),
            "min" => filled.Count == 0 ? null : filled.Order(Comparer<object?>.Create(Formula.Order)).First(),
            "max" => filled.Count == 0 ? null : filled.Order(Comparer<object?>.Create(Formula.Order)).Last(),
            "list" => string.Join(", ", filled.Select(Formula.Text)),
            _ => null,
        };
    }

    public string Total(IEnumerable<Page> rows, Property p, string function) =>
        Aggregate(function, [.. rows.Select(r => Safe(r, p))]) switch
        {
            double n when function is "sum" or "average" or "min" or "max" => NumberText(Math.Round(n, 4), p.Format),
            var v => Formula.Text(v),
        };

    // ---- filters

    public static string[] Operators(PropType t) => t switch
    {
        PropType.Checkbox => ["is checked", "is not checked"],
        PropType.Number => ["=", "≠", "<", ">", "≤", "≥", "is empty", "is not empty"],
        PropType.Date or PropType.Created or PropType.Updated => ["is", "before", "after", "is empty", "is not empty"],
        PropType.Select or PropType.Status => ["is", "is not", "is empty", "is not empty"],
        _ => ["contains", "does not contain", "is", "is not", "is empty", "is not empty"],
    };

    public static bool NeedsValue(string op) => !op.StartsWith("is empty") && !op.StartsWith("is not empty") && !op.EndsWith("checked");

    public static DateTime? ParseDate(string s) => s.Trim().ToLowerInvariant() switch
    {
        "today" => DateTime.Today,
        "tomorrow" => DateTime.Today.AddDays(1),
        "yesterday" => DateTime.Today.AddDays(-1),
        var x => DateTime.TryParse(x, Inv, DateTimeStyles.None, out var d) ? d : null,
    };

    public bool Matches(Page row, Filter f)
    {
        if (Schema.Find(f.Property) is not { } p) return true;
        if (NeedsValue(f.Op) && f.Value.Length == 0) return true; // not filled in yet
        var v = Safe(row, p);
        string text = Formula.Text(v);
        switch (f.Op)
        {
            case "is checked": return Formula.Truth(v);
            case "is not checked": return !Formula.Truth(v);
            case "is empty": return text.Length == 0;
            case "is not empty": return text.Length > 0;
        }
        if (v is DateTime d && ParseDate(f.Value) is { } day)
            return f.Op switch { "before" => d.Date < day.Date, "after" => d.Date > day.Date, "is not" => d.Date != day.Date, _ => d.Date == day.Date };
        if (p.Type == PropType.Number)
        {
            if (v is not double n || !double.TryParse(f.Value, NumberStyles.Float, Inv, out var x)) return f.Op == "≠";
            return f.Op switch { "=" => n == x, "≠" => n != x, "<" => n < x, ">" => n > x, "≤" => n <= x, _ => n >= x };
        }
        if (f.Op is "before" or "after") return false;
        // Options are stored by id so that renaming one keeps the filter working.
        string wanted = p.Options.FirstOrDefault(o => o.Id == f.Value)?.Name ?? f.Value;
        return f.Op switch
        {
            "is" => text.Equals(wanted, StringComparison.CurrentCultureIgnoreCase),
            "is not" => !text.Equals(wanted, StringComparison.CurrentCultureIgnoreCase),
            "does not contain" => !text.Contains(wanted, StringComparison.CurrentCultureIgnoreCase),
            _ => text.Contains(wanted, StringComparison.CurrentCultureIgnoreCase),
        };
    }

    /// <summary>The rows a view shows, in order.</summary>
    public List<Page> For(View view)
    {
        var rows = ws.Children(db.Id).Where(r => view.Filters.Count == 0
            || (view.MatchAny ? view.Filters.Any(f => Matches(r, f)) : view.Filters.All(f => Matches(r, f))));
        IOrderedEnumerable<Page>? sorted = null;
        foreach (var s in view.Sorts)
        {
            if (Schema.Find(s.Property) is not { } p) continue;
            object? Key(Page r) => p.Type is PropType.Select or PropType.Status ? p.Options.FindIndex(o => o.Id == r.Props.GetValueOrDefault(p.Id)) is >= 0 and var i ? (double)i : null : Safe(r, p);
            // Empty values stay at the end in both directions.
            var order = Comparer<object?>.Create((a, b) => s.Descending && a is not (null or "") && b is not (null or "") ? Formula.Order(b, a) : Formula.Order(a, b));
            sorted = sorted is null ? rows.OrderBy(Key, order) : sorted.ThenBy(Key, order);
        }
        return [.. sorted ?? rows];
    }

    // ---- groups

    public Property? GroupProperty(View v) => Schema.Find(v.GroupBy)
        ?? Schema.Properties.FirstOrDefault(p => p.Type == PropType.Status) ?? Schema.Properties.FirstOrDefault(p => p.Type == PropType.Select);

    public static bool CanGroup(Property p) => p.HasOptions || p.Type == PropType.Checkbox;

    /// <summary>Groups with the raw value a row gets when it is dropped there. A row with several tags is in several groups.</summary>
    public static List<(string Value, string Name, string Color, List<Page> Rows)> Groups(Property p, List<Page> rows)
    {
        if (p.Type == PropType.Checkbox)
            return [("", "Not checked", "stone", [.. rows.Where(r => r.Props.GetValueOrDefault(p.Id) != "1")]), ("1", "Checked", "teal", [.. rows.Where(r => r.Props.GetValueOrDefault(p.Id) == "1")])];
        var groups = p.Options.Select(o => (o.Id, o.Name, o.Color, rows.Where(r => List(r, p).Contains(o.Id)).ToList())).ToList();
        groups.Insert(0, ("", $"No {p.Name.ToLower()}", "stone", [.. rows.Where(r => !Options(r, p).Any())]));
        return groups;
    }

    public Property? DateProperty(View v) => Schema.Find(v.DateProperty) ?? Schema.Properties.FirstOrDefault(p => p.Type == PropType.Date);

    // ---- changes

    public void Set(Page row, Property p, string value)
    {
        if (p.Type == PropType.Title) row.Title = value;
        else if (value.Length == 0) row.Props.Remove(p.Id);
        else row.Props[p.Id] = value;
        ws.Save(row);
    }

    /// <summary>Creates a row that already satisfies simple "is" filters, so that it stays visible.</summary>
    public Page Add(View? view, string title = "", Property? preset = null, string value = "")
    {
        var props = new Dictionary<string, string>();
        if (view is { MatchAny: false })
            foreach (var f in view.Filters)
                if (Schema.Find(f.Property) is { } p && (f.Op == "is" && p.HasOptions || f.Op == "is checked")) props[p.Id] = p.HasOptions ? f.Value : "1";
        if (preset is not null && value.Length > 0) props[preset.Id] = value;
        return ws.Create(db.Id, title, props: props);
    }

    /// <summary>Changes a property's type and converts what can be converted.</summary>
    public void ChangeType(Property p, PropType type)
    {
        var rows = ws.Pages.Values.Where(r => r.ParentId == db.Id).ToList();
        var old = rows.ToDictionary(r => r.Id, r => p.Type == PropType.Date ? r.Props.GetValueOrDefault(p.Id, "") : Formula.Text(Safe(r, p)));
        bool keepOptions = p.HasOptions && type is PropType.Select or PropType.MultiSelect or PropType.Status && p.HasOptions;
        var raw = rows.ToDictionary(r => r.Id, r => r.Props.GetValueOrDefault(p.Id, ""));
        p.Type = type;
        if (p.HasOptions && !keepOptions) p.Options = type == PropType.Status ? Schema.StatusOptions() : [];
        foreach (var r in rows)
        {
            string value = keepOptions ? (type == PropType.MultiSelect ? raw[r.Id] : raw[r.Id].Split(',')[0]) : Import(p, old[r.Id]);
            if (value.Length == 0) r.Props.Remove(p.Id); else r.Props[p.Id] = value;
            ws.Save(r, touch: false);
        }
        ws.Save(db);
    }

    /// <summary>Turns plain text into the stored form; text that does not fit becomes empty. Adds missing options.</summary>
    public static string Import(Property p, string text)
    {
        text = text.Trim();
        if (text.Length == 0) return "";
        string OptionId(string name)
        {
            var o = p.Options.FirstOrDefault(o => o.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase));
            if (o is null) p.Options.Add(o = new Option { Name = name, Color = UI.Palette.Next(p.Options) });
            return o.Id;
        }
        switch (p.Type)
        {
            case PropType.Number:
                return double.TryParse(text.TrimEnd('%', '€', '$', '£', ' ').TrimStart('€', '$', '£'), NumberStyles.Any, Inv, out var n) ? n.ToString("R", Inv) : "";
            case PropType.Checkbox: return text.ToLowerInvariant() is "1" or "true" or "yes" or "x" or "checked" ? "1" : "";
            case PropType.Date:
                var parts = text.Split('/', 2);
                if (text.Contains('-') && DateTime.TryParse(parts[0], Inv, DateTimeStyles.None, out var a))
                    return DateValue(a, parts.Length > 1 && DateTime.TryParse(parts[1], Inv, DateTimeStyles.None, out var b) ? b : null, a.TimeOfDay != default);
                return DateTime.TryParse(text, CultureInfo.CurrentCulture, DateTimeStyles.None, out a) || DateTime.TryParse(text, Inv, DateTimeStyles.None, out a) ? DateValue(a, null, a.TimeOfDay != default) : "";
            case PropType.Select or PropType.Status: return OptionId(text);
            case PropType.MultiSelect: return string.Join(',', text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(OptionId).Distinct());
            case PropType.Relation or PropType.Rollup or PropType.Formula or PropType.Created or PropType.Updated or PropType.Person or PropType.Editor: return "";
            default: return text;
        }
    }

    // ---- CSV

    public string ToCsv(View? view = null)
    {
        var rows = view is null ? [.. ws.Children(db.Id)] : For(view);
        return Csv.Write(rows.Select(r => Schema.Properties.Select(p => p.Type == PropType.Date ? r.Props.GetValueOrDefault(p.Id, "")
            : p.Type == PropType.Number ? Formula.Text(Safe(r, p)) : Text(r, p))).Prepend(Schema.Properties.Select(p => p.Name)));
    }

    public static Page FromCsv(Workspace ws, string name, string csv, string? parent = null)
    {
        var data = Csv.Parse(csv);
        var header = data.FirstOrDefault() ?? ["Name"];
        var schema = new Schema { Views = [new View { Name = "Table", Type = ViewType.Table }] };
        for (int c = 0; c < header.Count; c++)
        {
            var cells = data.Skip(1).Select(r => c < r.Count ? r[c].Trim() : "").Where(x => x.Length > 0).ToList();
            var type = c == 0 ? PropType.Title
                : cells.Count == 0 ? PropType.Text
                : cells.All(x => double.TryParse(x, NumberStyles.Float, Inv, out _)) ? PropType.Number
                : cells.All(x => DateTime.TryParseExact(x.Split('/')[0], ["yyyy-MM-dd", "yyyy-MM-ddTHH:mm"], Inv, DateTimeStyles.None, out _)) ? PropType.Date
                : cells.All(x => x.ToLowerInvariant() is "true" or "false" or "yes" or "no") ? PropType.Checkbox
                : cells.Count > 5 && cells.All(x => x.Length < 30) && cells.Distinct().Count() <= Math.Min(12, cells.Count / 2) ? PropType.Select
                : PropType.Text;
            schema.Properties.Add(new Property { Name = header[c].Trim() is { Length: > 0 } h ? h : $"Column {c + 1}", Type = type });
        }
        var db = ws.Create(parent, name, schema);
        foreach (var r in data.Skip(1))
        {
            var props = new Dictionary<string, string>();
            for (int c = 1; c < Math.Min(r.Count, header.Count); c++)
                if (Import(schema.Properties[c], r[c]) is { Length: > 0 } v) props[schema.Properties[c].Id] = v;
            ws.Create(db.Id, r[0], props: props);
        }
        ws.Save(db);
        return db;
    }
}
