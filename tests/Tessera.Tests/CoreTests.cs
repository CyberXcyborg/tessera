using Tessera.Database;
using Tessera.Model;
using Tessera.Storage;
using Xunit;

namespace Tessera.Tests;

public sealed class CoreTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("tessera-test-").FullName;
    Workspace _ws;
    public CoreTests() => _ws = new Workspace(_dir);
    public void Dispose() { _ws.Dispose(); Directory.Delete(_dir, true); }
    void Reopen() { _ws.Dispose(); _ws = new Workspace(_dir); }

    [Fact]
    public void Marks_follow_edits()
    {
        var t = new RichText("hello world");
        t.Add(MarkKind.Bold, 6, 11);
        t.Insert(0, "oh ");
        Assert.Equal(new Mark(9, 14, MarkKind.Bold), t.Marks.Single());
        t.Insert(14, "!");
        Assert.True(t.Has(MarkKind.Bold, 9, 15));
        t.Delete(0, 10);
        Assert.Equal("orld!", t.Text);
        Assert.Equal(new Mark(0, 5, MarkKind.Bold), t.Marks.Single());
        t.Toggle(MarkKind.Bold, 1, 2);
        Assert.Equal(2, t.Marks.Count);
        var left = t.Slice(0, 2);
        left.Append(t.Slice(2, 3));
        Assert.Equal(t.Text, left.Text);
        Assert.Equal(t.Marks.OrderBy(m => m.Start), left.Marks.OrderBy(m => m.Start));
    }

    [Theory]
    [InlineData("plain")]
    [InlineData("a **bold** and _italic_ and `code` and ~~gone~~ and <u>under</u>")]
    [InlineData("see [the site](https://example.org/a) now")]
    [InlineData(@"2 \* 3 \* 4 and snake\_case")]
    public void Inline_markdown_round_trips(string s) => Assert.Equal(s, Markdown.WriteInline(Markdown.ParseInline(s)));

    [Fact]
    public void Block_markdown_round_trips()
    {
        const string md = """
            # Title

            First paragraph.

            - one
                - nested
                    - deep
            - two

            1. first
            2. second

            - [x] done
            - [ ] open

            > quoted
            > twice

            > [!💡]
            > an idea

            ```csharp
            if (a < b)
                return;
            ```

            <details>
            <summary>More</summary>

            hidden

            </details>

            | A | B |
            | --- | --- |
            | 1 | x \| y |

            ---

            After.

            """;
        var blocks = Markdown.Parse(md);
        Assert.Equal("deep", blocks[2].Children[0].Children[0].Text.Text);
        Assert.Equal("hidden", blocks.Single(b => b.Type == BlockType.Toggle).Children.Single().Text.Text);
        Assert.Equal("x | y", blocks.Single(b => b.Type == BlockType.Table).Cells![1][1].Text);
        Assert.Equal(md.ReplaceLineEndings("\n"), Markdown.Write(blocks));
    }

    [Theory]
    [InlineData("- not a list")]
    [InlineData("# not a heading")]
    [InlineData("1. not a number")]
    [InlineData("> no quote")]
    public void Text_that_looks_like_markdown_stays_text(string s)
    {
        var back = Markdown.Parse(Markdown.Write([new Block(BlockType.Text, s)])).Single();
        Assert.Equal((BlockType.Text, s), (back.Type, back.Text.Text));
    }

    [Fact]
    public void Pages_survive_reopening()
    {
        var parent = _ws.Create(title: "Parent");
        var child = _ws.Create(parent.Id, "Child");
        _ws.SaveContent(child, [new Block(BlockType.Todo, "Grüße čaj") { Checked = true }]);
        Reopen();
        var c = _ws.Children(parent.Id).Single();
        Assert.Equal("Child", c.Title);
        Assert.True(_ws.Content(c.Id).Single().Checked);
        Assert.Equal(c, _ws.Search("caj").Single().Page);
        Assert.Equal(c, _ws.Search("gru").Single().Page);
        Assert.Empty(_ws.Search("\" OR *"));
    }

    [Fact]
    public void Second_program_cannot_open_the_same_workspace() => Assert.Throws<IOException>(() => new Workspace(_dir));

    [Fact]
    public void Moving_never_makes_a_loop()
    {
        var a = _ws.Create(title: "a");
        var b = _ws.Create(a.Id, "b");
        Assert.False(_ws.Move(a, b.Id));
        Assert.True(_ws.Move(b, null, before: a));
        Assert.Equal(["b", "a"], _ws.Children(null).Select(p => p.Title));
    }

    [Fact]
    public void Trash_restore_and_delete()
    {
        var a = _ws.Create(title: "a");
        var b = _ws.Create(a.Id, "b");
        _ws.SetTrashed(b, true);
        _ws.SetTrashed(a, true);
        Assert.Empty(_ws.Search("b"));
        _ws.SetTrashed(b, false);
        Assert.Null(b.ParentId);
        _ws.DeleteForever(a);
        Reopen();
        Assert.Equal("b", _ws.Pages.Values.Single().Title);
    }

    [Fact]
    public void Links_backlinks_duplicate_and_history()
    {
        var target = _ws.Create(title: "Old name");
        var page = _ws.Create(title: "Page");
        var sub = _ws.Create(page.Id, "Sub");
        var text = new RichText("see Old name");
        text.Add(MarkKind.Page, 4, 12, target.Id);
        _ws.SaveContent(page, [new Block { Text = text }, new Block(BlockType.Page) { Ref = sub.Id }]);
        Assert.Equal(page, _ws.Backlinks(target).Single());
        target.Title = "New";
        _ws.Save(target);
        Assert.Equal("see New", _ws.Content(page.Id)[0].Text.Text);

        var copy = _ws.Duplicate(page);
        var copiedSub = _ws.Children(copy.Id).Single();
        Assert.NotEqual(sub.Id, copiedSub.Id);
        Assert.Equal(copiedSub.Id, _ws.Content(copy.Id)[1].Ref);

        _ws.SaveContent(page, [new Block(BlockType.Text, "replaced")]);
        _ws.Restore(page, _ws.History(page).Single());
        Assert.Equal("see New", _ws.Content(page.Id)[0].Text.Text);
        Assert.Equal(2, _ws.History(page).Count);
    }

    [Theory]
    [InlineData("1 + 2 * 3", "7")]
    [InlineData("(1 + 2) * -3", "-9")]
    [InlineData("2 ^ 3 ^ 2", "512")]
    [InlineData("\"a\" + 1", "a1")]
    [InlineData("if(prop(\"Price\") >= 10 and not false, \"big\", \"small\")", "big")]
    [InlineData("1 != 2", "true")]
    [InlineData("round(10 / 3, 2)", "3.33")]
    [InlineData("dateBetween(dateAdd(today(), 3, \"days\"), today(), \"days\")", "3")]
    public void Formulas(string source, string expected) =>
        Assert.Equal(expected, Formula.Text(Formula.Evaluate(source, n => n == "Price" ? 12.0 : null)));

    [Theory]
    [InlineData("1 +")]
    [InlineData("nope(1)")]
    [InlineData("\"open")]
    [InlineData("1 2")]
    public void Broken_formulas_are_reported(string source) => Assert.Throws<FormatException>(() => Formula.Evaluate(source, _ => null));

    [Fact]
    public void Database_filters_sorts_groups_and_totals()
    {
        var db = Rows.FromCsv(_ws, "Books", "Title;Pages;Read;Started\nBeta;200;yes;2026-02-01\nalpha;1000;no;\n\"Gam;ma\";30;yes;2026-01-05\n");
        var rows = new Rows(_ws, db);
        Property P(string n) => db.Schema!.Properties.Single(p => p.Name == n);
        Assert.Equal((PropType.Number, PropType.Checkbox, PropType.Date), (P("Pages").Type, P("Read").Type, P("Started").Type));
        var view = db.Schema!.Views[0];
        view.Sorts.Add(new SortRule { Property = P("Pages").Id, Descending = true });
        Assert.Equal(["alpha", "Beta", "Gam;ma"], rows.For(view).Select(r => r.Title));
        view.Sorts[0].Property = P("Started").Id;
        Assert.Equal(["Beta", "Gam;ma", "alpha"], rows.For(view).Select(r => r.Title)); // empty stays last
        view.Filters.Add(new Filter { Property = P("Pages").Id, Op = "<", Value = "500" });
        Assert.Equal("230", rows.Total(rows.For(view), P("Pages"), "sum"));
        Assert.Equal([1, 2], Rows.Groups(P("Read"), [.. _ws.Children(db.Id)]).Select(g => g.Rows.Count));
        Assert.Equal("Gam;ma", Csv.Parse(rows.ToCsv())[3][0]);

        rows.ChangeType(P("Pages"), PropType.Select);
        Assert.Equal("200", rows.Text(_ws.Children(db.Id).First(), P("Pages")));
        rows.ChangeType(P("Pages"), PropType.Number);
        Assert.Equal(200.0, rows.Value(_ws.Children(db.Id).First(), P("Pages")));
    }

    [Fact]
    public void Relations_rollups_and_self_references()
    {
        var items = Rows.FromCsv(_ws, "Items", "Name,Cost\nA,5\nB,7\n");
        var schema = Schema.Default();
        var relation = new Property { Name = "Items", Type = PropType.Relation, Target = items.Id };
        var rollup = new Property { Name = "Sum", Type = PropType.Rollup, Target = relation.Id, RollupProperty = items.Schema!.Properties[1].Id, RollupFunction = "sum" };
        var loop = new Property { Name = "Loop", Type = PropType.Formula, Formula = "prop(\"Loop\") + 1" };
        schema.Properties.AddRange([relation, rollup, loop]);
        var db = _ws.Create(null, "Orders", schema);
        var rows = new Rows(_ws, db);
        var order = rows.Add(null, "First", relation, string.Join(',', _ws.Children(items.Id).Select(r => r.Id)));
        Assert.Equal("12", rows.Text(order, rollup));
        Assert.StartsWith("⚠", rows.Text(order, loop));
    }

    [Fact]
    public void Export_and_import_keep_pages_files_links_and_databases()
    {
        var picture = Path.Combine(_dir, "dot.png");
        File.WriteAllBytes(picture, [1, 2, 3]);
        var sheet = Path.Combine(_dir, "numbers.pdf");
        File.WriteAllText(sheet, "pdf");
        var trip = _ws.Create(null, "Trip: 2027_all");
        var child = _ws.Create(trip.Id, "Packing");
        _ws.SaveContent(child, [new Block(BlockType.Todo) { Text = new RichText("Tent"), Checked = true }]);
        var link = new RichText("see Packing");
        link.Add(MarkKind.Page, 4, 11, child.Id);
        _ws.SaveContent(trip, [new Block { Text = link }, new Block(BlockType.Image) { Ref = _ws.Attach(picture) }, new Block(BlockType.File) { Ref = _ws.Attach(sheet), Text = new RichText("numbers.pdf") }]);
        var db = _ws.Create(trip.Id, "Costs", Schema.Default(ViewType.Table));
        _ws.Create(db.Id, "Hotel, \"Alpen\"");
        var zip = Path.Combine(_dir, "out.zip");
        Transfer.Export(_ws, trip, Path.Combine(_dir, "out"), html: false);
        System.IO.Compression.ZipFile.CreateFromDirectory(Path.Combine(_dir, "out"), zip);

        using var other = new Workspace(Path.Combine(_dir, "other"));
        Transfer.Import(other, [zip]);
        Page Get(string title) => other.Pages.Values.Single(p => p.Title == title);
        var back = other.Content(Get("Trip: 2027_all").Id);
        Assert.Contains(back, b => b.Type == BlockType.Image && File.ReadAllBytes(other.FilePath(b.Ref!)).Length == 3);
        Assert.Contains(back, b => b.Type == BlockType.File && b.Text.Text == "numbers.pdf" && File.ReadAllText(other.FilePath(b.Ref!)) == "pdf");
        Assert.True(other.Content(Get("Packing").Id)[0] is { Type: BlockType.Todo, Checked: true });
        Assert.Equal(Get("Packing").Id, back[0].Text.Marks.Single(m => m.Kind == MarkKind.Page).Value);
        Assert.Equal(Get("Costs").Id, Get("Hotel, \"Alpen\"").ParentId);
        Assert.Equal(Get("Trip: 2027_all").Id, Get("Costs").ParentId);
    }

    [Fact]
    public void Imports_an_export_made_by_notion()
    {
        const string id = "0123456789abcdef0123456789abcdef";
        var dir = Directory.CreateDirectory(Path.Combine(_dir, "notion")).FullName;
        File.WriteAllText(Path.Combine(dir, $"Home {id}.md"), $"# Home\n\nHello\n\n[Tasks](Home%20{id}/Tasks%20{id}.csv)\n");
        var sub = Directory.CreateDirectory(Path.Combine(dir, $"Home {id}")).FullName;
        File.WriteAllText(Path.Combine(sub, $"Tasks {id}.csv"), "Name,Status\nBuy milk,Open\n");
        File.WriteAllText(Path.Combine(sub, $"Tasks {id}_all.csv"), "Name,Status\nBuy milk,Open\nCall Tim,Done\n");
        var rows = Directory.CreateDirectory(Path.Combine(sub, $"Tasks {id}")).FullName;
        File.WriteAllText(Path.Combine(rows, $"Buy milk {id}.md"), "# Buy milk\n\nStatus: Open\n\nTwo litres\n");
        var zip = Path.Combine(_dir, "notion.zip");
        System.IO.Compression.ZipFile.CreateFromDirectory(dir, zip);

        var top = Transfer.Import(_ws, [zip]);
        Assert.Equal("Home", Assert.Single(top).Title);
        var tasks = _ws.Pages.Values.Single(p => p.Title == "Tasks");
        Assert.Equal(top[0].Id, tasks.ParentId);
        Assert.Equal(["Buy milk", "Call Tim"], _ws.Children(tasks.Id).Select(r => r.Title));
        Assert.Equal("Two litres", _ws.Content(_ws.Children(tasks.Id).First().Id)[0].Text.Text);
        Assert.Contains(_ws.Content(top[0].Id), b => b.Type == BlockType.Database && b.Ref == tasks.Id);
    }
}
