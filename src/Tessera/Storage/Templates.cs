using Tessera.Database;
using Tessera.Model;

namespace Tessera.Storage;

/// <summary>Ready-made pages to start from.</summary>
public static class Templates
{
    public sealed record Template(string Icon, string Name, string Description, Func<Workspace, Page> Make);

    static Template Text(string icon, string name, string description, string cover, string markdown) => new(icon, name, description, ws =>
    {
        var p = ws.Create(null, name);
        (p.Icon, p.Cover) = (icon, "gradient:" + cover);
        ws.SaveContent(p, Markdown.Parse(markdown));
        ws.Save(p);
        return p;
    });

    static Template Data(string icon, string name, string description, Func<Schema> schema, Action<Workspace, Page> fill) => new(icon, name, description, ws =>
    {
        var p = ws.Create(null, name, schema());
        p.Icon = icon;
        ws.Save(p);
        fill(ws, p);
        return p;
    });

    static Property Select(string name, params string[] options) => new() { Name = name, Type = PropType.Select, Options = [.. options.Select((o, i) => new Option { Name = o, Color = UI.Palette.Names[(i + 2) % UI.Palette.Names.Length] })] };

    static void Row(Workspace ws, Page db, string title, string icon, params (string Property, string Value)[] values)
    {
        var props = values.Select(v => (P: db.Schema!.Properties.First(p => p.Name == v.Property), v.Value)).ToDictionary(v => v.P.Id, v => Rows.Import(v.P, v.Value));
        var r = ws.Create(db.Id, title, props: props);
        r.Icon = icon;
        ws.Save(r);
    }

    static string Day(int offset) => DateTime.Today.AddDays(offset).ToString("yyyy-MM-dd");

    public static readonly Template[] All =
    [
        Text("🗓️", "Week plan", "Priorities and notes for seven days", "lagoon", """
            > [!🎯]
            > The one thing that would make this week a good one:

            ## Must happen

            - [ ] 
            - [ ] 
            - [ ] 

            ## Day by day

            | Day | Focus | Appointments |
            | --- | --- | --- |
            | Monday |  |  |
            | Tuesday |  |  |
            | Wednesday |  |  |
            | Thursday |  |  |
            | Friday |  |  |

            ## Looking back

            What worked, and what should change next week?
            """),
        Text("🤝", "Meeting", "Agenda, decisions and follow-ups", "glacier", """
            **Date:** 

            **Present:** 

            ## Agenda

            1. 
            2. 

            ## Decisions

            - 

            ## Who does what

            - [ ] 
            """),
        Text("📓", "Journal entry", "A short daily reflection", "dusk", """
            ## Today

            What happened, in two or three sentences.

            ## Good things

            - 
            - 

            ## On my mind

            <details>
            <summary>Write freely here</summary>

            Nobody has to read this.

            </details>
            """),
        Data("🚧", "Projects", "Board, timeline and table for work in progress", () =>
        {
            var s = new Schema
            {
                Properties = [new() { Name = "Project", Type = PropType.Title }, new() { Name = "Stage", Type = PropType.Status, Options = [new() { Name = "Idea", Color = "stone" }, new() { Name = "Active", Color = "sky" }, new() { Name = "Waiting", Color = "amber" }, new() { Name = "Finished", Color = "teal" }] },
                    Select("Priority", "High", "Normal", "Low"), new() { Name = "Dates", Type = PropType.Date }, new() { Name = "Budget", Type = PropType.Number, Format = "€" }, new() { Name = "Responsible", Type = PropType.Person }],
            };
            s.Views = [new() { Name = "Stages", Type = ViewType.Board }, new() { Name = "Timeline", Type = ViewType.Timeline }, new() { Name = "All", Type = ViewType.Table, Totals = { [s.Properties[4].Id] = "sum" } }, new() { Name = "Overview", Type = ViewType.Chart }];
            return s;
        }, (ws, db) =>
        {
            Row(ws, db, "New website", "🌍", ("Stage", "Active"), ("Priority", "High"), ("Dates", $"{Day(-4)}/{Day(16)}"), ("Budget", "4800"));
            Row(ws, db, "Office move", "📦", ("Stage", "Waiting"), ("Priority", "Normal"), ("Dates", $"{Day(10)}/{Day(24)}"), ("Budget", "2500"));
            Row(ws, db, "Customer survey", "💬", ("Stage", "Idea"), ("Priority", "Low"), ("Dates", $"{Day(20)}/{Day(30)}"));
        }),
        Data("📚", "Reading list", "Books with rating and notes", () =>
        {
            var s = new Schema { Properties = [new() { Name = "Title", Type = PropType.Title }, new() { Name = "Author", Type = PropType.Text }, new() { Name = "Status", Type = PropType.Status, Options = [new() { Name = "Want to read", Color = "stone" }, new() { Name = "Reading", Color = "violet" }, new() { Name = "Read", Color = "teal" }] }, Select("Rating", "★", "★★", "★★★", "★★★★", "★★★★★"), new() { Name = "Finished", Type = PropType.Date }] };
            s.Views = [new() { Name = "Shelf", Type = ViewType.Gallery }, new() { Name = "By status", Type = ViewType.Board, GroupBy = s.Properties[2].Id }, new() { Name = "List", Type = ViewType.Table }];
            return s;
        }, (ws, db) => Row(ws, db, "My first book", "📖", ("Status", "Reading"))),
        Data("🌱", "Habits", "Tick off habits and see the share done", () =>
        {
            string[] days = ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"];
            var s = new Schema { Properties = [new() { Name = "Habit", Type = PropType.Title }, .. days.Select(d => new Property { Name = d, Type = PropType.Checkbox }),
                new() { Name = "Done", Type = PropType.Formula, Format = "percent", Formula = "round((" + string.Join(" + ", days.Select(d => $"if(prop(\"{d}\"), 1, 0)")) + ") / 7, 2)" }] };
            s.Views = [new() { Name = "This week", Type = ViewType.Table, Widths = s.Properties.Where(p => p.Type == PropType.Checkbox).ToDictionary(p => p.Id, _ => 70.0) }];
            return s;
        }, (ws, db) => { Row(ws, db, "Move for 20 minutes", "🏃", ("Mon", "1"), ("Tue", "1")); Row(ws, db, "Read", "📖", ("Mon", "1")); Row(ws, db, "Early to bed", "🌙"); }),
        Data("📅", "Calendar", "Appointments by day", () =>
        {
            var s = new Schema { Properties = [new() { Name = "Event", Type = PropType.Title }, new() { Name = "When", Type = PropType.Date }, Select("Kind", "Work", "Private", "Birthday"), new() { Name = "Place", Type = PropType.Text }] };
            s.Views = [new() { Name = "Month", Type = ViewType.Calendar }, new() { Name = "Agenda", Type = ViewType.List, Sorts = [new() { Property = s.Properties[1].Id }], Filters = [new() { Property = s.Properties[1].Id, Op = "after", Value = "yesterday" }] }];
            return s;
        }, (ws, db) => Row(ws, db, "Start using Tessera", "🎉", ("When", Day(0)), ("Kind", "Private"))),
    ];

    /// <summary>The first page of a new workspace.</summary>
    public static Page Welcome(Workspace ws)
    {
        var p = ws.Create(null, "Welcome to Tessera");
        (p.Icon, p.Cover) = ("👋", "gradient:sunrise");
        var tips = UI.Ui.Touch
            ? """
              - [ ] Tap an empty line, then **+** above the keyboard, to see every kind of block
              - [ ] Tap **⋯** above the keyboard to move, copy or delete a whole block
              - [ ] Hold a word to select and format it
              - [ ] Type `@` to link another page, or a date
              - [ ] Open the sidebar at the top left to find anything
              """
            : $"""
              - [ ] Click an empty line and press `/` to see every kind of block
              - [ ] Hover over a line and drag the dots on its left to move it. Drop it at the right edge of another block to get two columns
              - [ ] Select some words to format them
              - [ ] Type `@` to link another page, or a date
              - [ ] Press **{UI.Keys.Label("Cmd+K")}** to find anything
              """;
        ws.SaveContent(p, Markdown.Parse($"""
            Everything here is made of **blocks**. Put them together like the tiles of a mosaic.

            ## Try it

            {tips}

            ## Good to know

            <details>
            <summary>Where are my notes?</summary>

            In a file on this {(UI.Ui.Touch ? "phone" : "computer")}. The program works without internet and without an account.{(UI.Ui.Touch ? "" : " Settings shows the folder.")}

            </details>

            <details>
            <summary>Can my team use it too?</summary>

            Yes. Somebody runs the Tessera Server on a computer of yours. Then open Settings, choose Team, and share this workspace. Everybody works on their own copy, and changes are combined.

            </details>

            <details>
            <summary>Shortcuts for typing</summary>

            | Type | And you get |
            | --- | --- |
            | `#` and space | Heading |
            | `-` and space | List |
            | `[]` and space | To-do |
            | `>` and space | Quote |
            | `>>` and space | Toggle |
            | three backticks | Code |

            </details>
            """));
        ws.Save(p);
        return p;
    }
}
