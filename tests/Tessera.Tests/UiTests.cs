extern alias server;
using Avalonia;
using Microsoft.AspNetCore.Builder;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tessera.Editor;
using Tessera.Model;
using Tessera.Storage;
using Tessera.UI;
using Xunit;

namespace Tessera.Tests;

/// <summary>Starts the real window without a screen and uses it with mouse and keyboard. Set TESSERA_SHOTS to a folder to keep pictures.</summary>
public sealed class UiTests : IDisposable
{
    static readonly HeadlessUnitTestSession Session = HeadlessUnitTestSession.StartNew(typeof(UiTests));
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UseSkia().UseHarfBuzz().WithInterFont()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });

    readonly string _dir = Directory.CreateTempSubdirectory("tessera-ui-").FullName;
    Window _w = null!;
    MainView View => (MainView)_w.Content!;

    public void Dispose() => Directory.Delete(_dir, true);

    Task Run(Func<Task> test) => Session.Dispatch(async () =>
    {
        Environment.SetEnvironmentVariable("TESSERA_DATA", _dir);
        _w = App.Start();
        _w.Show();
        await Settle();
        try { await test(); } finally { _w.Close(); }
        return true;
    }, default);

    /// <summary>The same program on a screen the size of a phone, used with a finger and an on-screen keyboard.</summary>
    Task RunPhone(Func<Task> test) => Session.Dispatch(async () =>
    {
        Environment.SetEnvironmentVariable("TESSERA_DATA", _dir);
        Ui.Touch = true;
        _w = new Window { Width = 390, Height = 780, Content = App.StartPhone() };
        _w.Show();
        await Settle();
        try { await test(); }
        finally { View.Shut(); _w.Close(); (Ui.Touch, Ui.Narrow) = (false, false); }
        return true;
    }, default);

    static readonly RawInputModifiers Cmd = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;

    static async Task Settle(int ms = 90) { Dispatcher.UIThread.RunJobs(); await Task.Delay(ms); Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Dispatcher.UIThread.RunJobs(); }

    async Task Type(string text) { foreach (var c in text) { _w.KeyTextInput(c.ToString()); Dispatcher.UIThread.RunJobs(); } await Settle(); }
    async Task Press(Key key, RawInputModifiers mods = 0) { _w.KeyPress(key, mods, PhysicalKey.None, null); _w.KeyRelease(key, mods, PhysicalKey.None, null); await Settle(); }

    IEnumerable<Control> All() => _w.GetVisualDescendants().OfType<Control>().Where(c => c.IsEffectivelyVisible);
    Control Named(string name) => All().FirstOrDefault(c => AutomationProperties.GetName(c) == name)
        ?? All().OfType<TextBlock>().FirstOrDefault(t => t.Text == name)
        ?? throw new Xunit.Sdk.XunitException($"Nothing on screen is called '{name}'. There is: " + string.Join(" | ", All().Select(c => AutomationProperties.GetName(c) ?? (c as TextBlock)?.Text).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct()));
    bool Has(string name) => All().Any(c => AutomationProperties.GetName(c) == name || c is TextBlock t && t.Text == name);
    Point Middle(Control c) => c.TranslatePoint(new(c.Bounds.Width / 2, c.Bounds.Height / 2), _w)!.Value;

    async Task Click(Control c, MouseButton button = MouseButton.Left) => await Click(Middle(c), button);
    async Task Click(Point p, MouseButton button = MouseButton.Left) { _w.MouseMove(p); await Settle(20); _w.MouseDown(p, button); _w.MouseUp(p, button); await Settle(); }
    async Task Click(string name) => await Click(Named(name));

    async Task DragTo(Point from, Point to)
    {
        _w.MouseMove(from); _w.MouseDown(from, MouseButton.Left);
        for (int i = 1; i <= 8; i++) { _w.MouseMove(from + (to - from) * (i / 8.0), RawInputModifiers.LeftMouseButton); await Settle(10); }
        _w.MouseUp(to, MouseButton.Left);
        await Settle();
    }

    void Shot(string name)
    {
        if (Environment.GetEnvironmentVariable("TESSERA_SHOTS") is not { Length: > 0 } dir) return;
        Directory.CreateDirectory(dir);
        _w.CaptureRenderedFrame()?.Save(System.IO.Path.Combine(dir, name + ".png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
    }

    BlockEditor Editor => All().OfType<BlockEditor>().First();

    /// <summary>Makes an empty page and puts the caret into its first line.</summary>
    async Task NewPage(string title)
    {
        await Press(Key.N, Cmd);
        await Type(title);
        await Press(Key.Enter);
    }
    string Outline() => Outline(Editor.Blocks, 0).TrimEnd();
    static string Outline(List<Block> list, int depth) => string.Concat(list.Select(b => new string(' ', depth * 2) + b.Type + (b.Checked ? "!" : "") + (b.Text.Length > 0 ? ":" + b.Text.Text : "") + "\n" + Outline(b.Children, depth + 1)));
    RichEdit Line(string text) => All().OfType<RichEdit>().First(e => e.Doc.Text == text);
    Control Grip(string text) { var row = Editor.VisibleRows().First(r => r.Block.Text.Text == text); return row.GetVisualDescendants().OfType<Control>().First(c => AutomationProperties.GetName(c) == "Move or change this block"); }

    [Fact]
    public Task Welcome_and_quick_find() => Run(async () =>
    {
        Shot("01-welcome");
        Assert.NotEmpty(Editor.Blocks);
        await Press(Key.K, Cmd);
        Shot("02-quickfind");
        await Type("welc");
        await Press(Key.Enter);
        Assert.False(Has("Enter opens, ⌘Enter opens in a new tab"));
    });

    [Fact]
    public Task Typing_makes_blocks() => Run(async () =>
    {
        await NewPage("My page");
        await Type("# Big"); await Press(Key.Enter);
        await Type("Some **bold** and `code` text"); await Press(Key.Enter);
        await Type("- one"); await Press(Key.Enter); await Press(Key.Tab); await Type("nested"); await Press(Key.Enter); await Press(Key.Enter); await Press(Key.Enter);
        await Type("1. first"); await Press(Key.Enter); await Type("second"); await Press(Key.Enter); await Press(Key.Enter);
        await Type("[] task"); await Press(Key.Enter, Cmd); await Press(Key.Enter); await Press(Key.Enter);
        await Type("> wise words"); await Press(Key.Enter);
        await Type("! careful"); await Press(Key.Enter);
        await Type(">> more"); await Press(Key.Enter); await Type("hidden"); await Press(Key.Enter); await Press(Key.Back);
        await Type("---");
        await Type("```"); await Type("var x = 1; // note");
        Shot("03-blocks");
        Assert.Equal("""
            Heading1:Big
            Text:Some bold and code text
            Bullet:one
              Bullet:nested
            Number:first
            Number:second
            Todo!:task
            Quote:wise words
            Callout:careful
            Toggle:more
              Text:hidden
            Divider
            Code:var x = 1; // note
            Text
            """, Outline());
        var bold = Editor.Blocks[1].Text;
        Assert.Equal(new Mark(5, 9, MarkKind.Bold), bold.Marks.Single(m => m.Kind == MarkKind.Bold));
        Assert.True( bold.Has(MarkKind.Code, 14, 18));
        Editor.Flush();
        Assert.Equal("My page", View.Workspace.Pages[View.Current].Title);
        Assert.Contains(View.Workspace.Content(View.Current), b => b.Text.Text == "wise words");
    });

    [Fact]
    public Task Slash_menu_undo_and_format_bar() => Run(async () =>
    {
        await NewPage("Slash");
        await Type("/");
        Shot("04-slash");
        await Type("head");
        Assert.True(Has("Heading 1"));
        Assert.False(Has("To-do"));
        await Press(Key.Down); await Press(Key.Enter);
        await Type("Title");
        Assert.Equal("Heading2:Title\nText", Outline());
        await Press(Key.Z, Cmd);
        Assert.Equal("Heading2\nText", Outline());
        await Press(Key.Z, Cmd | RawInputModifiers.Shift);
        Assert.Equal("Heading2:Title\nText", Outline());
        await Press(Key.Left, RawInputModifiers.Shift); await Press(Key.Left, RawInputModifiers.Shift);
        Shot("05-formatbar");
        // The bar must not float above another program, and is there again afterwards.
        var system = typeof(TopLevel).GetProperty("PlatformImpl")!.GetValue(_w)!;
        async Task Window(string happens) { ((Action?)system.GetType().GetProperty(happens)!.GetValue(system))?.Invoke(); await Settle(); }
        Assert.True(Has(Keys.Label("Bold  Cmd+B")));
        
        await Window("Deactivated"); Assert.False(Has(Keys.Label("Bold  Cmd+B")));
        await Window("Activated"); Assert.True(Has(Keys.Label("Bold  Cmd+B")));
        // The menus of the bar stay open although the text loses the focus to them.
        await Click("Turn into another block"); await Settle(200); Shot("05-turninto"); await Click("Heading 3"); await Settle(200);
        Assert.Equal("Heading3:Title\nText", Outline());
        await Press(Key.Z, Cmd); await Settle(200);
        Assert.Equal("Heading2:Title\nText", Outline());
        Editor.FocusBlock(Editor.Blocks[0], 5); await Press(Key.Left, RawInputModifiers.Shift); await Press(Key.Left, RawInputModifiers.Shift);
        await Click("Colour"); await Settle(200); await Click("Coral"); await Settle(200);
        Assert.True(Editor.Blocks[0].Text.Has(MarkKind.Color, 3, 5));
        Assert.True(Has(Keys.Label("Bold  Cmd+B")), "bar is there after the menu");
        await Click("Colour"); await Settle(200); await Window("Deactivated"); await Settle(200);
        Assert.False(Has("Coral")); Assert.False(Has(Keys.Label("Bold  Cmd+B")), "bar is gone with the window");
        await Window("Activated"); await Settle(200);
        await Click("Colour"); await Settle(200); await Click(Box("Page title")); await Settle(200);
        Assert.False(Has("Coral")); Assert.False(Has(Keys.Label("Bold  Cmd+B")), "bar is gone with the focus");
        Editor.FocusBlock(Editor.Blocks[0], 5);
        await Press(Key.Z, Cmd); await Settle();
        Editor.FocusBlock(Editor.Blocks[0], 5); await Press(Key.Left, RawInputModifiers.Shift); await Press(Key.Left, RawInputModifiers.Shift);
        await Press(Key.B, Cmd);
        Assert.True(Editor.Blocks[0].Text.Has(MarkKind.Bold, 3, 5));
        await Press(Key.Right);
        await Press(Key.Enter);
        await Type("See @welc");
        Shot("06-mention");
        await Press(Key.Enter);
        Assert.Contains(Editor.Blocks[1].Text.Marks, m => m.Kind == MarkKind.Page);
        await Press(Key.Enter);
        await Type("/simple"); await Press(Key.Enter);
        await Type("Name"); await Press(Key.Tab); await Type("Age");
        Shot("07-table");
        Assert.Equal("Name Age", string.Join(' ', Editor.Blocks[2].Cells![0].Take(2).Select(c => c.Text)));
    });

    [Fact]
    public Task Blocks_move_select_and_copy() => Run(async () =>
    {
        await NewPage("Move");
        foreach (var x in new[] { "alpha", "beta", "gamma" }) { await Type(x); await Press(Key.Enter); }
        // Drag the last line above the first.
        await Click(Line("gamma"));
        var target = Line("alpha");
        var top = target.TranslatePoint(new(40, 1), _w)!.Value;
        await DragTo(Middle(Grip("gamma")), top);
        Assert.Equal("Text:gamma\nText:alpha\nText:beta\nText", Outline());
        await Press(Key.Z, Cmd);
        Assert.Equal("Text:alpha\nText:beta\nText:gamma\nText", Outline());
        // Drop at the right edge makes columns.
        var edge = Line("alpha").TranslatePoint(new(Line("alpha").Bounds.Width - 8, 12), _w)!.Value;
        await DragTo(Middle(Grip("beta")), edge);
        Assert.Equal("Columns\n  Column\n    Text:alpha\n  Column\n    Text:beta\nText:gamma\nText", Outline());
        Shot("08-columns");
        await Press(Key.Z, Cmd);
        // Escape selects the block; keys then work on whole blocks.
        await Click(Line("alpha"));
        await Press(Key.Escape); await Press(Key.Down, RawInputModifiers.Shift);
        Assert.Equal(2, Editor.Selected.Count);
        Shot("09-selected");
        await Press(Key.C, Cmd);
        await Click(Line("gamma")); await Press(Key.End); await Press(Key.Enter); await Press(Key.V, Cmd);
        Assert.Equal("Text:alpha\nText:beta\nText:gamma\nText:alpha\nText:beta\nText", Outline());
        await Click(Grip("gamma"));
        Shot("10-blockmenu");
        await Click("Delete");
        Assert.Equal("Text:alpha\nText:beta\nText:alpha\nText:beta\nText", Outline());
    });

    [Fact]
    public Task Databases_have_every_view() => Run(async () =>
    {
        await NewPage("Work");
        await Type("/board"); await Press(Key.Enter);
        Shot("11-board-inline");
        await Click("Templates");
        Shot("12-templates");
        await Click("Projects");
        Shot("13-projects");
        foreach (var v in Enum.GetValues<ViewType>())
        {
            await Click("Add a view"); await Click(v.ToString()); await Settle(200);
            Shot("14-" + v);
            Assert.True(v == ViewType.Chart ? Has("Waiting") : Has("Website") || All().OfType<TextBlock>().Any(x => x.Text?.Contains("ebsite") == true), v + " shows no rows");
        }
    });

    [Fact]
    public Task Look_around() => Run(async () =>
    {
        await Click("Home"); Shot("20-home");
        await Click("Settings"); Shot("21-settings");
        await Click("Team"); Shot("22-team");
        await Click("Data"); Shot("23-data");
        await Click("Shortcuts"); Shot("24-shortcuts");
        await Press(Key.Escape);
        await Click("Trash"); Shot("25-trash");
        await Press(Key.Escape);
        await Click("Import"); Shot("26-import");
        await Press(Key.Escape);
        await Click("My workspace"); Shot("27-places");
    });

    Model.Page Row(string title) => View.Workspace.Pages.Values.Single(p => p.Title == title);
    string Value(string row, string prop) { var r = Row(row); return r.Props.GetValueOrDefault(View.Workspace.Pages[r.ParentId!].Schema!.Properties.Single(p => p.Name == prop).Id, ""); }
    bool HasText(string part) => All().OfType<TextBlock>().Any(t => t.Text?.Contains(part) == true);

    [Fact]
    public Task Working_in_a_database() => Run(async () =>
    {
        await Click("Templates"); await Click("Projects"); await Settle(200);
        // A card dragged to another column changes its stage.
        var active = Named("Waiting").TranslatePoint(new(20, 60), _w)!.Value;
        await DragTo(Middle(Named("Customer survey")), active);
        Assert.Equal(Value("Office move", "Stage"), Value("Customer survey", "Stage"));
        await Click("All"); await Settle(200);
        // Edit a number in its cell.
        var budgets = All().Where(c => AutomationProperties.GetName(c) == "Budget" && c is Button).ToList();
        await Click(budgets[1]); Shot("30-cell");
        await Press(Key.A, Cmd); await Type("1234.5"); await Press(Key.Enter); await Settle(200);
        Assert.Equal("1234.5", Value("New website", "Budget"));
        // Choose an option, and make a new one by typing.
        await Click(All().Where(c => AutomationProperties.GetName(c) == "Priority" && c is Button).ElementAt(1)); Shot("31-select");
        await Type("Urgent"); await Press(Key.Enter); await Press(Key.Escape); await Settle(200);
        Assert.True(Has("Urgent"));
        await Click("New row"); await Settle(200); Shot("32-newrow");
        Assert.Equal(4, View.Workspace.Children(Row("New website").ParentId!).Count());
        await Click(Named("New website")); await Settle(); Shot("33-titlecell"); await Press(Key.Escape);
        await Click("Add a property"); Shot("34-addprop"); await Press(Key.Escape);
        await Click("Filter"); Shot("35-filter"); await Press(Key.Escape);
        await Click("Sort"); Shot("36-sort"); await Press(Key.Escape);
        await Click("Properties"); Shot("37-props"); await Press(Key.Escape);
        await Click("Priority"); Shot("38-propmenu"); await Press(Key.Escape);
        await Click("Stages"); await Settle(200);
        await Click("New website"); await Settle(200); Shot("39-peek");
    });

    [Fact]
    public Task Sidebar_trash_and_dark_mode() => Run(async () =>
    {
        await NewPage("Parent");
        await NewPage("Child");
        // Drag the page onto another one to nest it.
        await DragTo(Middle(Named("Child")), Middle(Named("Parent")));
        Assert.Equal(Row("Parent").Id, Row("Child").ParentId);
        Shot("40-tree");
        await Click("Add to favourites"); await Settle();
        Assert.True(Row("Child").Favorite); Shot("41-favourite");
        await Click(All().First(c => AutomationProperties.GetName(c) == "Child"), MouseButton.Right); Shot("42-pagemenu");
        await Press(Key.Escape);
        await Press(Key.L, Cmd | RawInputModifiers.Shift); await Settle(200); Shot("43-dark");
        await Click("Templates"); await Click("Projects"); await Settle(250); Shot("44-dark-board");
        await Press(Key.L, Cmd | RawInputModifiers.Shift); await Settle(200); Shot("45-light-again");
        await Press(Key.F, Cmd); Shot("46-find");
    });

    TextBox Box(string hint) => All().OfType<TextBox>().First(b => AutomationProperties.GetName(b)?.StartsWith(hint) == true);
    async Task Fill(string hint, string text) { Box(hint).Focus(); await Type(text); }
    async Task Until(Func<bool> done, string what) { for (int i = 0; i < 100 && !done(); i++) await Settle(50); if (!done()) Shot("failed"); Assert.True(done(), what); }

    [Fact]
    public Task Sharing_with_a_second_person() => Run(async () =>
    {
        await using var app = server::App.Build(System.IO.Path.Combine(_dir, "server"), "http://127.0.0.1:0");
        var setup = ((server::Tessera.Server.Store)app.Services.GetService(typeof(server::Tessera.Server.Store))!).SetupCode!;
        // As slow as a server somewhere else, on the way there and on the way back.
        app.Use(async (c, next) =>
        {
            if (c.WebSockets.IsWebSocketRequest) { await next(c); return; }
            var (wire, held) = (c.Response.Body, new MemoryStream());
            c.Response.Body = held;
            await Task.Delay(70); await next(c); await Task.Delay(70);
            c.Response.Body = wire;
            await wire.WriteAsync(held.ToArray());
        });
        await app.StartAsync();
        var url = app.Urls.First();
        await NewPage("Plan"); await Type("from Anna"); await Settle(500);

        await Click("Settings"); await Click("Team"); await Click("Share this workspace…");
        await Click("I have a code"); Shot("50-account");
        await Fill("notes.example", url); await Fill("Setup code", setup); await Fill("Your name", "Anna Berg"); await Fill("Email", "anna@example.org"); await Fill("Password", "long enough password");
        await Click("Create account"); await Until(() => Has("Share this workspace"), "signed in"); Shot("51-share");
        await Click("Share this workspace"); await Until(() => Has("Create invitation"), "shared"); Shot("52-team");
        // The button that was clicked last is gone and nothing has the focus; Escape still closes the dialog.
        await Press(Key.Escape); Assert.False(Has("Create invitation"));
        await Press(Key.OemComma, Cmd); await Click("Team");
        await Click("Create invitation"); await Until(() => All().OfType<TextBox>().Any(b => b.Text?.Contains("Code:") == true), "invited"); Shot("53-invited");
        var code = Box("Invitation").Text!.Split("Code: ")[1].Split('\n')[0];
        await Press(Key.Escape);

        using var anonymous = new Sync.Server(url);
        var ben = await anonymous.Register(new("ben@example.org", "Ben Ito", "long enough password", code));
        using var server = new Sync.Server(url, ben.Token);
        var id = (await server.Me()).Workspaces.Single().Id;
        using var ws = new Workspace(System.IO.Path.Combine(_dir, "ben"));
        using var sync = new Sync.SyncClient(ws, server, id, ben.User.Id);
        await sync.Sync();
        var page = ws.Pages.Values.Single(p => p.Title == "Plan");
        var blocks = ws.Content(page.Id);
        Assert.Equal("from Anna", blocks[0].Text.Text);
        // Ben's change appears in Anna's open page without her doing anything.
        blocks[0].Text.Insert(9, " and Ben");
        ws.SaveContent(page, blocks);
        await sync.Sync();
        sync.Start(); sync.Viewing(page.Id);
        await Until(() => Editor.Blocks[0].Text.Text == "from Anna and Ben", "change arrived");
        await Settle(300); Shot("54-together");

        // Ben's picture, file and cover reach the open page: first the page, then, after a while, the files.
        var picture = System.IO.Path.Combine(_dir, "photo.png");
        using (var drawn = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(40, 30))) drawn.Save(picture);
        var document = System.IO.Path.Combine(_dir, "plan.pdf");
        File.WriteAllBytes(document, new byte[5000]);
        var pages = ws.Content(page.Id);
        pages.Add(new Block(BlockType.Image) { Ref = ws.Attach(picture) });
        pages.Add(new Block(BlockType.File, "plan.pdf") { Ref = ws.Attach(document) });
        ws.SaveContent(page, pages);
        page.Cover = ws.Attach(picture);
        ws.Save(page);
        await sync.Sync();
        await Until(() => HasText("4 KB") && All().OfType<Image>().Count(i => i.Source?.Size.Width == 40) == 2, "files arrived");
        Shot("55-files");
        var without = ws.Content(page.Id);
        without.RemoveRange(1, 2);
        ws.SaveContent(page, without);
        await sync.Sync();
        await Until(() => Editor.Blocks.Count == 1, "files gone");

        // Ben's comment shows up while Anna writes one, and hers stays as it is.
        await Click("Comments"); await Type("draft");
        ws.AddComment(page, "Ben's comment");
        await sync.Sync();
        await Until(() => HasText("Ben's comment"), "comment arrived");
        await Type("ed"); await Press(Key.Enter);
        await Until(() => ws.Comments(page).Any(c => c.Text == "drafted"), "comment sent");
        Assert.Equal("", Box("Write a comment").Text);

        // Both type in the same page at the same time, each in another line.
        Editor.FocusEnd(); await Press(Key.Enter);
        await Until(() => ws.Content(page.Id).Count == 2, "new line arrived");
        string anna = "", bens = "";
        for (int i = 0; i < 120; i++)
        {
            var c = (char)('a' + i % 26);
            anna += c; _w.KeyTextInput(c.ToString());
            if (i % 2 == 0)
            {
                bens += c;
                var now = ws.Content(page.Id);
                now[0].Text.Insert(now[0].Text.Length, c.ToString());
                ws.SaveContent(page, now);
            }
            await Settle(30);
        }
        await Until(() => Editor.Blocks[0].Text.Text == "from Anna and Ben" + bens && Editor.Blocks[1].Text.Text == anna, "nothing lost: " + Outline());
        await Until(() => Outline(ws.Content(page.Id), 0).TrimEnd() == Outline(), "same on both sides");
    });

    [Fact]
    public Task Formula_filter_comment_find_trash_and_tabs() => Run(async () =>
    {
        await Click("Templates"); await Click("Projects"); await Settle(200);
        await Click("New website"); await Settle(200);
        await Click("Add a property");
        await Fill("Name of the property", "With tax"); await Click("Formula"); Shot("60-formula");
        await Fill("Formula", "round(prop(\"Budget\") * 1.19, 2)"); await Press(Key.Escape); await Settle(200);
        Assert.True(HasText("5712") || HasText("5.712"), "formula result"); Shot("61-formula-result");
        await Press(Key.Escape); await Settle(200);
        await Click("All"); await Settle(200);
        await Click("Filter"); await Click("Add condition"); Shot("62-condition"); await Press(Key.Escape); await Press(Key.Escape); await Settle(200);

        await NewPage("Notes"); await Type("needle in a haystack"); await Press(Key.Enter); await Type("another needle");
        await Press(Key.F, Cmd); await Type("needle"); Shot("63-find");
        Assert.True(HasText("1 of 2") || HasText("2"), "hit count");
        await Press(Key.Escape);
        await Click("Comments"); await Settle();
        await Type("Looks good"); await Press(Key.Enter); await Settle(); Shot("64-comment");
        Assert.Single(View.Workspace.Comments(Row("Notes")));

        await Press(Key.T, Cmd); Shot("65-newtab"); await Press(Key.W, Cmd); await Settle();
        Assert.Equal("Notes", View.Workspace.Pages[View.Current].Title);
        await Click(All().First(c => AutomationProperties.GetName(c) == "Notes"), MouseButton.Right); await Click("Move to trash"); await Settle(200);
        Assert.True(View.Workspace.IsTrashed(Row("Notes"))); Shot("66-trashed");
        await Click("Trash"); await Settle(); Shot("67-trash"); await Click("Restore Notes"); await Settle();
        Assert.False(View.Workspace.IsTrashed(Row("Notes")));
    });

    [Fact]
    public Task Everything_is_there_after_a_restart() => Run(async () =>
    {
        await NewPage("Kept"); await Type("still here");
        Assert.Equal(View.Current, View.Workspace["tabs"]);
        _w.Close();
        _w = App.Start(); _w.Show(); await Settle();
        Assert.Equal("Kept", View.Workspace.Pages[View.Current].Title);
        Assert.Equal("still here", Editor.Blocks[0].Text.Text);
    });

    // ---- phone

    /// <summary>Does to the text what Avalonia's input connection does for an Android keyboard: every letter replaces the whole word.</summary>
    sealed class ScreenKeyboard(UiTests t)
    {
        (int Start, int End)? _word;
        TextInputMethodClient? _last;
        public static TextInputMethodClient Client(UiTests t)
        {
            var e = new TextInputMethodClientRequestedEventArgs { RoutedEvent = InputElement.TextInputMethodClientRequestedEvent };
            (TopLevel.GetTopLevel(t._w)!.FocusManager!.GetFocusedElement() as InputElement)!.RaiseEvent(e);
            return e.Client!;
        }
        void Delete() { t._w.KeyPress(Key.Delete, 0, PhysicalKey.None, null); }
        void Replace(int start, int end, string text)
        {
            var c = Client(t);
            if (end > start) { c.Selection = new(start, end); Delete(); }
            t._w.KeyTextInput(text);
            c.Selection = new(start + text.Length, start + text.Length);
        }
        public async Task Word(string word)
        {
            for (int i = 1; i <= word.Length; i++)
            {
                // The caret was put somewhere else: the word so far is finished.
                if (Client(t) != _last || _word is { } w && Client(t).Selection != new TextSelection(w.End, w.End)) _word = null;
                _last = Client(t);
                var (start, end) = _word ?? (Client(t).Selection.Start, Client(t).Selection.End);
                Replace(start, end, word[..i]);
                _word = (start, start + i);
                await Settle(5);
            }
            await Settle();
        }
        /// <summary>A space or sign ends the word.</summary>
        public async Task Sign(string s) { _word = null; var c = Client(t).Selection; Replace(c.Start, c.End, s); await Settle(); }
        public async Task Back()
        {
            _word = null;
            var c = Client(t);
            int at = c.Selection.Start, from = Math.Max(0, at - 1);
            c.Selection = new(from, at);
            if (at > from) Delete();
            c.Selection = new(from, from);
            await Settle();
        }
    }

    async Task Tap(Control c) { c.BringIntoView(); await Settle(); var p = Middle(c); var finger = _w.TouchBegin(p); await Settle(30); _w.TouchEnd(finger, p); await Settle(); }
    async Task Tap(string name) => await Tap(Named(name));

    [Fact]
    public Task Phone_keyboard_keeps_its_word_when_others_edit() => RunPhone(async () =>
    {
        await Tap("Open the sidebar"); await Tap("New page"); await Type("Plan"); await Press(Key.Enter);
        await Type("theirs"); await Press(Key.Enter); await Type("mine");
        Editor.Flush();
        var ws = View.Workspace;
        var (page, line, resets) = (Editor.Page, Line("mine"), 0);
        ScreenKeyboard.Client(this).ResetRequested += (_, _) => resets++;
        async Task Remote(int block, string text)
        {
            var sent = ws.PendingChanges().Single(p => p.Id == page.Id);
            ws.Accepted(sent, ++_rev);
            var data = (System.Text.Json.Nodes.JsonObject)sent.Data!.DeepClone();
            data["content"]![block]!["Text"]!["Text"] = text;
            ws.Apply([new("page", page.Id, ++_rev, false, data, null)]);
            await Settle();
        }
        await Remote(0, "theirs, changed");
        Assert.Equal("Text:theirs, changed\nText:mine", Outline());
        Assert.True(line.IsFocused);
        Assert.Equal((0, 4), (resets, line.Caret));
        await Type("!"); Editor.Flush();
        Assert.Equal("Text:theirs, changed\nText:mine!", Outline());
        // A change in the same line needs one fresh start, but the line and with it the keyboard stay. It waits for a pause in typing.
        await Remote(1, "all mine!");
        Assert.Equal((0, "Text:theirs, changed\nText:mine!"), (resets, Outline()));
        await Until(() => resets == 1, "shown after the pause");
        Assert.Equal("Text:theirs, changed\nText:all mine!", Outline());
        Assert.True(line.IsFocused);
        Assert.Equal((1, 9), (resets, line.Caret));
        await new ScreenKeyboard(this).Word("yes");
        Assert.Equal("Text:theirs, changed\nText:all mine!yes", Outline());
        // What is typed while a change waits is saved together with it, and a file that arrives throws nothing away.
        Editor.Flush();
        await Remote(1, "so all mine!yes");
        await Type("?"); Editor.Flush();
        Assert.Equal("so all mine!yes?", ws.Content(page.Id)[1].Text.Text);
        await Type("?"); ws.FileFetched();
        Assert.Equal("so all mine!yes??", ws.Content(page.Id)[1].Text.Text);
        await Until(() => Outline() == "Text:theirs, changed\nText:so all mine!yes??", "caught up: " + Outline());
        Assert.Equal((2, 17), (resets, line.Caret));
    });
    long _rev;

    [Fact]
    public Task Phone_pages_and_sidebar() => RunPhone(async () =>
    {
        Shot("60-phone-welcome");
        Assert.False(Has("Trash"));
        await Tap("Open the sidebar");
        Shot("61-phone-sidebar");
        await Tap("Home");
        Assert.False(Has("Trash"));
        Shot("62-phone-home");
        await Tap("Open the sidebar"); await Tap("Templates"); Shot("63-phone-templates");
        await Tap("Projects"); Shot("64-phone-database");
        await Tap("New website"); Shot("65-phone-row");
        Assert.True(View.Back());
        await Settle();
        await Tap("Open the sidebar"); await Tap("Settings"); Shot("66-phone-settings");
        await Tap("Team"); Shot("67-phone-team");
        Assert.True(View.Back());
        await Settle();
        Assert.False(Has("Team"));
        await Tap("Open the sidebar"); await Tap("Find"); Shot("68-phone-find");
        Assert.True(View.Back());
    });

    [Fact]
    public Task Phone_typing_with_the_screen_keyboard() => RunPhone(async () =>
    {
        var keys = new ScreenKeyboard(this);
        await Tap("Open the sidebar"); await Tap("New page");
        await Press(Key.Enter);
        await keys.Word("Hello"); await keys.Sign(" ");
        await Tap("Bold");
        await keys.Word("strong"); await keys.Sign(" ");
        await Tap("Bold");
        await keys.Word("rest");
        Assert.Equal("Text:Hello strong rest", Outline());
        Assert.Equal(new Mark(6, 13, MarkKind.Bold), Assert.Single(Editor.Blocks[0].Text.Marks));
        Shot("70-phone-typing");
        // Enter on the screen starts a line, Backspace at its start joins it again.
        await keys.Sign("\n");
        await keys.Word("Next");
        Assert.Equal("Text:Hello strong rest\nText:Next", Outline());
        for (int i = 0; i < 4; i++) await keys.Back();
        Assert.Equal("Text:Hello strong rest\nText", Outline());
        await keys.Back();
        Assert.Equal("Text:Hello strong rest", Outline());
        await keys.Sign("\n");
        await keys.Sign("-"); await keys.Sign(" ");
        await keys.Word("milk");
        Assert.Equal("Text:Hello strong rest\nBullet:milk\nText", Outline());
        await keys.Sign("\n"); await keys.Word("eggs");
        await Tap("Move in");
        Assert.Equal("Text:Hello strong rest\nBullet:milk\n  Bullet:eggs\nText", Outline());
        await Tap("Turn into another block"); Shot("71-phone-turn");
        await Tap("To-do");
        Assert.Equal("Text:Hello strong rest\nBullet:milk\n  Todo:eggs\nText", Outline());
        await Tap("Undo");
        Assert.Equal("Text:Hello strong rest\nBullet:milk\n  Bullet:eggs\nText", Outline());
        await Tap("Add a block"); await keys.Word("head"); Shot("72-phone-add");
        await Tap("Heading 1");
        await keys.Word("Title");
        Assert.Contains("Heading1:Title", Outline());
        await Tap("More for this block"); Shot("73-phone-block");
        await Tap("Delete");
        Assert.DoesNotContain("Title", Outline());
    });

    [Fact]
    public Task Phone_with_little_room() => RunPhone(async () =>
    {
        var keys = new ScreenKeyboard(this);
        await Tap("Open the sidebar"); await Tap("New page");
        await Press(Key.Enter);
        for (int i = 0; i < 17; i++) await keys.Sign("\n");
        // The list of blocks takes its place from the text, and the line being written stays in view.
        await Tap("Add a block");
        var edit = Editor.Focused!.Edit!;
        var scroll = edit.FindAncestorOfType<ScrollViewer>()!;
        double y = edit.TranslatePoint(edit.CaretRect(edit.Caret).Center, scroll)!.Value.Y;
        Shot("74-phone-add-low");
        Assert.InRange(y, 0, scroll.Bounds.Height);
        Assert.True(View.Back());
        // Held sideways, the pages are reached by scrolling.
        _w.Height = 340; await Settle();
        await Tap("Open the sidebar"); Shot("75-phone-low-sidebar");
        await Tap("Settings");
        Assert.True(Has("Team"));
    });
}
