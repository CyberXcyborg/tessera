using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Tessera.Model;
using Tessera.UI;

namespace Tessera.Database;

/// <summary>Adding and changing the properties of a database.</summary>
public static class PropertyMenu
{
    static readonly (PropType Type, string Name)[] Types =
    [
        (PropType.Text, "Text"), (PropType.Number, "Number"), (PropType.Select, "Select"), (PropType.MultiSelect, "Multi-select"), (PropType.Status, "Status"), (PropType.Date, "Date"),
        (PropType.Person, "Person"), (PropType.Checkbox, "Checkbox"), (PropType.Url, "Web address"), (PropType.Email, "Email"), (PropType.Phone, "Phone"),
        (PropType.Relation, "Relation"), (PropType.Rollup, "Rollup"), (PropType.Formula, "Formula"), (PropType.Created, "Created"), (PropType.Updated, "Last changed"), (PropType.Editor, "Changed by"),
    ];

    public static void Add(Control at, IShell shell, Rows rows, Action changed)
    {
        Action close = null!;
        var name = Ui.Input("", "Name of the property");
        var list = new WrapPanel();
        foreach (var (type, label) in Types)
            list.Children.Add(Ui.TextButton(label, () =>
            {
                var p = new Property { Name = name.Text?.Trim() is { Length: > 0 } n ? n : label, Type = type, Options = type == PropType.Status ? Schema.StatusOptions() : [] };
                rows.Schema.Properties.Add(p);
                close();
                changed();
                if (type is PropType.Relation or PropType.Rollup or PropType.Formula) Open(at, shell, rows, p, changed);
            }, Icons.For(type)).With(b => (b.Width, b.HorizontalContentAlignment) = (138, HorizontalAlignment.Left)));
        close = Ui.Popup(at, Ui.Column(8, name, list), 290);
    }

    public static void Open(Control at, IShell shell, Rows rows, Property p, Action changed, View? view = null)
    {
        var ws = shell.Workspace;
        var panel = new StackPanel { Spacing = 7 };
        Action close = null!;
        bool dirty = false;
        void Save() { dirty = true; ws.Save(rows.Db); }
        void Label(string text) => panel.Children.Add(Ui.Text(text, 11.5, Look.Muted));
        void Fill()
        {
            panel.Children.Clear();
            panel.Children.Add(Ui.Input(p.Name, "Name", t => { if (t.Trim().Length > 0) { p.Name = t.Trim(); Save(); } }, _ => close()));
            if (p.Type != PropType.Title)
            {
                Label("Type");
                panel.Children.Add(Ui.Choice(Types.Select(t => (t.Name, t.Type)), p.Type, t => { rows.ChangeType(p, t); dirty = true; Fill(); }));
            }
            if (p.Type is PropType.Number or PropType.Formula or PropType.Rollup)
            {
                Label("Show numbers as");
                panel.Children.Add(Ui.Choice([("1234.5", null), ("1,234.5", "comma"), ("Percent", "percent"), ("Euro €", "€"), ("Dollar $", "$"), ("Pound £", "£"), ("Swiss franc", "CHF")], p.Format, f => { p.Format = f; Save(); }));
            }
            if (p.Type == PropType.Relation)
            {
                Label("Related database");
                var dbs = ws.Pages.Values.Where(x => x.IsDatabase && !ws.IsTrashed(x)).OrderBy(x => x.Name);
                panel.Children.Add(Ui.Choice(dbs.Select(d => (d.Name, (string?)d.Id)), p.Target, v => { p.Target = v; Save(); }));
            }
            if (p.Type == PropType.Rollup)
            {
                Label("Through the relation");
                panel.Children.Add(Ui.Choice(rows.Schema.Properties.Where(x => x.Type == PropType.Relation).Select(x => (x.Name, (string?)x.Id)), p.Target, v => { p.Target = v; Save(); Fill(); }));
                if (ws.Pages.GetValueOrDefault(rows.Schema.Find(p.Target)?.Target ?? "")?.Schema is { } other)
                {
                    Label("Take the property");
                    panel.Children.Add(Ui.Choice(other.Properties.Select(x => (x.Name, (string?)x.Id)), p.RollupProperty, v => { p.RollupProperty = v; Save(); }));
                    Label("And show");
                    panel.Children.Add(Ui.Choice(Rows.Functions.Select(f => (f, (string?)f)), p.RollupFunction ?? "count", v => { p.RollupFunction = v; Save(); }));
                }
                else panel.Children.Add(Ui.Wrapped("Add a relation property first, then choose it here.", 12, Look.Muted));
            }
            if (p.Type == PropType.Formula)
            {
                Label("Formula");
                var result = Ui.Wrapped("", 12, Look.Muted);
                void Try() => result.Text = ws.Children(rows.Db.Id).FirstOrDefault() is { } first ? $"First row: {rows.Text(first, p)}" : "";
                var input = Ui.Input(p.Formula ?? "", "prop(\"Price\") * 1.19", t => { p.Formula = t; Save(); Try(); });
                (input.FontFamily, input.TextWrapping, input.AcceptsReturn, input.MinHeight) = (Ui.Mono, TextWrapping.Wrap, true, 70);
                Avalonia.Automation.AutomationProperties.SetName(input, "Formula");
                panel.Children.Add(input);
                panel.Children.Add(result);
                panel.Children.Add(Ui.Wrapped("Use prop(\"Name\"), + - * / ^ %, == != < >, and, or, not, if(test, a, b), round, min, max, sum, abs, concat, length, upper, lower, contains, replace, empty, today, now, year, month, day, dateAdd(date, 3, \"days\"), dateBetween(a, b, \"days\"), formatDate(date, \"d MMM\").", 11.5, Look.Faint));
                Try();
            }
            if (p.HasOptions)
            {
                Label("Options");
                foreach (var o in p.Options.ToList())
                {
                    Button color = null!;
                    color = Ui.Button(new Border { Width = 14, Height = 14, CornerRadius = new(7), Background = Palette.Text(o.Color) }, () => Ui.Menu(color, [.. Palette.Names.Select(n => new MenuItem { Header = Ui.Tag(char.ToUpper(n[0]) + n[1..], n) }.With(m => m.Click += (_, _) => { o.Color = n; Save(); Fill(); }))]), "Colour");
                    panel.Children.Add(Ui.Spread(Ui.Input(o.Name, "Option", t => { if (t.Trim().Length > 0) { o.Name = t.Trim(); Save(); } }), color, Ui.IconButton("close", "Delete option", () => { p.Options.Remove(o); Save(); Fill(); }, 12)));
                }
                panel.Children.Add(Ui.Input("", "Add an option and press Enter", enter: t => { if (t.Trim().Length > 0) { p.Options.Add(new Option { Name = t.Trim(), Color = Palette.Next(p.Options) }); Save(); Fill(); } }));
            }
            panel.Children.Add(Ui.Separator());
            if (view is not null)
            {
                panel.Children.Add(Ui.Row(4, Ui.TextButton("Sort up", () => { view.Sorts = [new SortRule { Property = p.Id }]; Save(); close(); }, "sort"), Ui.TextButton("Sort down", () => { view.Sorts = [new SortRule { Property = p.Id, Descending = true }]; Save(); close(); }, "sort")));
                panel.Children.Add(Ui.TextButton("Filter by this", () => { view.Filters.Add(new Filter { Property = p.Id, Op = Rows.Operators(p.Type)[0] }); Save(); close(); shell.Toast("Condition added. Open the filter button to set its value."); }, "filter"));
                if (p.Type != PropType.Title) panel.Children.Add(Ui.TextButton("Hide in this view", () => { view.Hidden.Add(p.Id); Save(); close(); }, "eye"));
            }
            if (p.Type != PropType.Title)
                panel.Children.Add(Ui.TextButton("Delete property", () =>
                {
                    int at2 = rows.Schema.Properties.IndexOf(p);
                    rows.Schema.Properties.Remove(p);
                    Save();
                    close();
                    // The values stay in the rows, so the property can simply be put back.
                    shell.Toast($"{p.Name} deleted", "Undo", () => { rows.Schema.Properties.Insert(Math.Min(at2, rows.Schema.Properties.Count), p); ws.Save(rows.Db); changed(); });
                }, "trash", Look.Danger));
        }
        Fill();
        close = Ui.Popup(at, Ui.Scroll(panel, 520), 300, () => { if (dirty) changed(); });
    }
}
