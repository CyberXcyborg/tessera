using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tessera.Database;
using Tessera.Model;
using Tessera.UI;

namespace Tessera.Editor;

public sealed record Command(string Title, string Hint, Control Icon, string Words, Action Run);

/// <summary>The list that follows the caret after "/" (blocks) and "@" or "[[" (pages, people, dates).</summary>
public sealed class Suggest
{
    readonly BlockEditor _editor;
    readonly StackPanel _list = new() { Spacing = 1 };
    readonly ScrollViewer _scroll;
    List<Command> _shown = [];
    BlockRow? _row;
    RichEdit? _edit;
    string _trigger = "";
    int _start, _index;

    public Popup Popup { get; }
    /// <summary>Takes the place of the popup on phones: there the list sits above the keyboard.</summary>
    public Border? Panel { get; }
    public bool IsOpen => Panel?.IsVisible ?? Popup.IsOpen;
    void Show(bool open) { if (Panel is not null) Panel.IsVisible = open; else Popup.IsOpen = open; }

    public Suggest(BlockEditor editor)
    {
        _editor = editor;
        _scroll = new ScrollViewer { Content = _list, MaxHeight = 330, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        if (Ui.Touch)
        {
            _scroll.MaxHeight = 210;
            Panel = new Border { Background = Look.Raised, BorderBrush = Look.Line, BorderThickness = new(0, 1, 0, 0), Padding = new(8, 4), IsVisible = false, Child = _scroll };
        }
        Popup = new Popup
        {
            Child = Ui.Touch ? null : new Border { Width = 320, Classes = { "popup" }, Padding = new(5), Child = _scroll }, Placement = PlacementMode.BottomEdgeAlignedLeft,
            IsLightDismissEnabled = false, WindowManagerAddShadowHint = false,
        };
    }

    public void Close() { Show(false); _edit = null; }

    public void Start(BlockRow row, RichEdit edit, string typed)
    {
        if (IsOpen || typed.Length == 0 || edit.Plain || edit.ReadOnly) return;
        string before = edit.Doc.Text[..edit.Caret];
        string? trigger = before.EndsWith("[[") ? "[[" : before.EndsWith('@') ? "@" : before.EndsWith('/') && edit == row.Edit ? "/" : null;
        if (trigger is null || (trigger != "[[" && before.Length > 1 && !char.IsWhiteSpace(before[^2]))) return;
        (_row, _edit, _trigger, _start) = (row, edit, trigger, edit.Caret - trigger.Length);
        Popup.PlacementTarget = edit;
        Popup.PlacementRect = edit.CaretRect(_start);
        Match(row, edit);
        if (_shown.Count > 0) Show(true);
    }

    IDisposable? _later;
    public void Update(BlockRow row, RichEdit edit)
    {
        if (!Ui.Touch) { Match(row, edit); return; }
        // A keyboard on the screen selects and deletes the whole word for every letter; only the result counts.
        _later?.Dispose();
        _later = DispatcherTimer.RunOnce(() => { if (IsOpen) Match(row, edit); }, TimeSpan.FromMilliseconds(40));
    }

    void Match(BlockRow row, RichEdit edit)
    {
        if (edit != _edit) return;
        if (_trigger.Length == 0) { Close(); return; }
        int from = _start + _trigger.Length;
        if (edit.Caret < from || edit.HasSelection || edit.Doc.Length < from || edit.Doc.Text[_start..from] != _trigger) { Close(); return; }
        string query = edit.Doc.Text[from..edit.Caret];
        _shown = _trigger == "/" ? Commands(row).Where(c => Matches(c, query)).ToList() : Mentions(query);
        if (_shown.Count == 0) { Close(); return; }
        Fill();
    }

    /// <summary>Shows a fixed list that does not follow typed text.</summary>
    public void Offer(BlockRow row, List<Command> commands)
    {
        if (row.Edit is not { } edit) return;
        if (IsOpen) { Close(); return; }
        (_row, _edit, _trigger, _start, _shown) = (row, edit, "", edit.Caret, commands);
        Fill();
        Show(true);
    }

    void Fill()
    {
        _index = 0;
        _list.Children.Clear();
        for (int i = 0; i < _shown.Count; i++)
        {
            int at = i;
            var c = _shown[i];
            var item = Ui.Button(Ui.Row(10, new Border { Width = 30, Height = 30, CornerRadius = new(5), Background = Look.Sunken, Child = c.Icon },
                c.Hint.Length == 0 ? Ui.Text(c.Title, 13.5) : Ui.Column(0, Ui.Text(c.Title, 13.5), Ui.Text(c.Hint, 11.5, Look.Faint)).With(x => x.VerticalAlignment = VerticalAlignment.Center)), () => Run(at));
            AutomationProperties.SetName(item, c.Title);
            (item.Focusable, item.HorizontalAlignment, item.HorizontalContentAlignment, item.Padding) = (false, HorizontalAlignment.Stretch, HorizontalAlignment.Left, new(6, 4));
            _list.Children.Add(item);
        }
        Mark();
    }

    static bool Matches(Command c, string q) => q.Length == 0 || $"{c.Title} {c.Words}".Split(' ').Any(w => w.StartsWith(q.Trim(), StringComparison.OrdinalIgnoreCase))
        || c.Title.Contains(q, StringComparison.OrdinalIgnoreCase);

    void Mark()
    {
        for (int i = 0; i < _list.Children.Count; i++) ((Button)_list.Children[i]).Classes.Set("active", i == _index);
        if (_list.Children.ElementAtOrDefault(_index) is { } c) Dispatcher.UIThread.Post(() => c.BringIntoView());
    }

    public bool OnKey(KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Up: _index = (_index + _shown.Count - 1) % _shown.Count; Mark(); return true;
            case Key.Down: _index = (_index + 1) % _shown.Count; Mark(); return true;
            case Key.Enter or Key.Tab: Run(_index); return true;
            case Key.Escape: Close(); return true;
            default: return false;
        }
    }

    void Run(int index)
    {
        if (_edit is not { } edit) return;
        var command = _shown[index];
        int start = _start, end = edit.Caret;
        bool typed = _trigger.Length > 0;
        Close();
        if (!typed) { command.Run(); return; }
        _editor.Before();
        edit.Doc.Delete(start, end - start);
        edit.Refresh();
        edit.Select(start, start);
        _editor.Touched();
        command.Run();
        edit.KeyboardStartsOver();
    }

    List<Command> Commands(BlockRow row)
    {
        var (ed, b) = (_editor, row.Block);
        static Control I(string name) => Ui.Icon(name, 17, Look.Text);
        Command Kind(string title, string hint, string icon, BlockType type, string words = "") => new(title, hint, I(icon), words, () =>
        {
            if (b.HasText && b.Text.Length == 0) ed.TurnInto([b], type); else ed.AddAfter(b, new Block(type) { Extra = type == BlockType.Callout ? "💡" : null });
        });
        Command Columns(int n) => new($"{n} columns", "Blocks side by side", I("columns"), "layout", () =>
        {
            var columns = new Block(BlockType.Columns) { Children = [.. Enumerable.Range(0, n).Select(_ => new Block(BlockType.Column) { Children = [new Block()] })] };
            ed.Put(b, columns, false);
            ed.FocusBlock(columns.Children[0].Children[0]);
        });
        Command Data(ViewType v, string hint) => new(v == ViewType.Table ? "Table database" : v.ToString(), hint, I(Icons.For(v)), "database " + v, () =>
        {
            var db = ed.Ws.Create(ed.Page.Id, "", Schema.Default(v));
            for (int i = 0; i < 3; i++) ed.Ws.Create(db.Id);
            ed.Put(b, new Block(BlockType.Database) { Ref = db.Id }, false);
        });
        return
        [
            Kind("Text", "Plain paragraph", "text", BlockType.Text, "paragraph"),
            Kind("Heading 1", "Large section title", "h1", BlockType.Heading1, "h1 title"),
            Kind("Heading 2", "Medium section title", "h2", BlockType.Heading2, "h2"),
            Kind("Heading 3", "Small section title", "h3", BlockType.Heading3, "h3"),
            Kind("To-do", "Something to tick off", "todo", BlockType.Todo, "task checkbox"),
            Kind("Bulleted list", "Items with dots", "bullet", BlockType.Bullet, "ul"),
            Kind("Numbered list", "Items in order", "number", BlockType.Number, "ol"),
            Kind("Toggle", "Hides what is below it", "toggle", BlockType.Toggle, "fold collapse"),
            Kind("Quote", "Text with a side line", "quote", BlockType.Quote),
            Kind("Note box", "Stands out with a symbol", "callout", BlockType.Callout, "callout info"),
            Kind("Code", "With coloured syntax", "code", BlockType.Code, "snippet"),
            new("Divider", "A line across the page", I("divider"), "line hr", () => ed.Put(b, new Block(BlockType.Divider))),
            new("New page", "A page inside this one", I("page"), "subpage", () =>
            {
                var p = ed.Ws.Create(ed.Page.Id);
                ed.Put(b, new Block(BlockType.Page) { Ref = p.Id }, false);
                ed.Shell.Open(p);
            }),
            new("Link to page", "Point to an existing page", I("relation"), "mention", () => PagePicker.Open(row, ed.Shell, p => ed.Put(b, new Block(BlockType.Page) { Ref = p!.Id }))),
            new("Picture", "From a file", I("image"), "image photo", () => ed.PickFiles(b, true)),
            new("File", "Attach any file", I("file"), "attachment upload", () => ed.PickFiles(b, false)),
            new("Bookmark", "Card for a web address", I("link"), "url web embed", () => ed.Put(b, new Block(BlockType.Bookmark), false)),
            new("Simple table", "Rows and columns of text", I("table"), "grid", () => ed.Put(b, new Block(BlockType.Table) { Checked = true, Cells = [.. Enumerable.Range(0, 3).Select(_ => Enumerable.Range(0, 3).Select(_ => new RichText()).ToList())] }, false)),
            new("Table of contents", "Links to the headings", I("contents"), "toc outline", () => ed.Put(b, new Block(BlockType.Contents), false)),
            Columns(2), Columns(3),
            Data(ViewType.Table, "Items with properties"), Data(ViewType.Board, "Cards in columns by status"), Data(ViewType.List, "Compact list of items"),
            Data(ViewType.Gallery, "Cards with pictures"), Data(ViewType.Calendar, "Items by date"), Data(ViewType.Timeline, "Items as bars over time"), Data(ViewType.Chart, "Count items by group"),
            new("Existing database", "Show one you already have", I("database"), "linked view", () => PagePicker.Open(row, ed.Shell, p => ed.Put(b, new Block(BlockType.Database) { Ref = p!.Id }, false), p => p.IsDatabase)),
            new("Today", DateTime.Today.ToString("d MMMM yyyy"), I("calendar"), "date", () => row.Edit?.Replace(DateTime.Today.ToString("d MMMM yyyy"))),
            new("Emoji", "Insert a symbol", new TextBlock { Text = "🙂", FontSize = 16, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }, "smiley", () => EmojiPicker.Open(row, s => { if (s is not null) row.Edit?.Replace(s); })),
        ];
    }

    List<Command> Mentions(string query)
    {
        var edit = _edit!;
        void Insert(string text, MarkKind kind, string value)
        {
            var t = new RichText(text);
            t.Add(kind, 0, text.Length, value);
            t.Append(new RichText(" "));
            edit.Replace(t);
        }
        Command Page(Page p) => new(p.Name, _editor.Ws.Parent(p)?.Name ?? "", new Border { Child = Ui.PageIcon(p, 17, Look.Text), HorizontalAlignment = HorizontalAlignment.Center }, "", () => Insert(p.Name, MarkKind.Page, p.Id));
        var result = new List<Command>();
        if (_trigger == "@")
        {
            foreach (var (name, day) in new[] { ("Today", 0), ("Tomorrow", 1), ("Yesterday", -1) })
                if (query.Length > 0 && name.StartsWith(query, StringComparison.OrdinalIgnoreCase))
                    result.Add(new(name, DateTime.Today.AddDays(day).ToString("d MMMM yyyy"), Ui.Icon("calendar", 17, Look.Text), "", () => edit.Replace(DateTime.Today.AddDays(day).ToString("d MMMM yyyy") + " ")));
            result.AddRange(_editor.Ws.Members.Where(m => m.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)).Take(5)
                .Select(m => new Command(m.Name, m.Email, Ui.Avatar(m.Name), "", () => Insert("@" + m.Name, MarkKind.Color, "teal"))));
        }
        var pages = query.Trim().Length == 0 ? _editor.Ws.Search("").Select(h => h.Page)
            : _editor.Ws.Pages.Values.Where(p => p.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase) && !_editor.Ws.IsTrashed(p)).OrderBy(p => p.Title.Length);
        result.AddRange(pages.Where(p => p != _editor.Page).Take(8).Select(Page));
        if (_trigger == "[[" && query.Trim() is { Length: > 0 } name2)
            result.Add(new($"New page “{name2}”", "", Ui.Icon("plus", 17, Look.Text), "", () => { var p = _editor.Ws.Create(_editor.Page.Id, name2); Insert(p.Name, MarkKind.Page, p.Id); }));
        return result;
    }
}

/// <summary>Formatting buttons that float above selected text.</summary>
public sealed class FormatBar
{
    readonly BlockEditor _editor;
    readonly Dictionary<MarkKind, Button> _toggles = [];
    BlockRow? _row;
    RichEdit? _edit;
    public Popup Popup { get; }

    public FormatBar(BlockEditor editor)
    {
        _editor = editor;
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 1 };
        Button Add(Control content, string name, Action run)
        {
            var b = Ui.Button(content, run, name);
            (b.Focusable, b.Padding, b.MinWidth) = (false, new(7, 5), 30);
            bar.Children.Add(b);
            return b;
        }
        void Mark(string letter, string name, MarkKind kind, Action<TextBlock>? look = null) =>
            _toggles[kind] = Add(Ui.Text(letter, 14).With(t => { t.HorizontalAlignment = HorizontalAlignment.Center; look?.Invoke(t); }), name, () => _edit?.Format(kind));
        Button turn = null!, color = null!;
        turn = Add(Ui.Row(2, Ui.Text("Turn into"), Ui.Icon("down", 12)), "Turn into another block", () => { if (_row is { } r) Menu(turn, [.. BlockMenu.TurnItems(_editor, [r.Block])]); });
        Mark("B", Keys.Label("Bold  Cmd+B"), MarkKind.Bold, t => t.FontWeight = FontWeight.Bold);
        Mark("I", Keys.Label("Italic  Cmd+I"), MarkKind.Italic, t => t.FontStyle = FontStyle.Italic);
        Mark("U", Keys.Label("Underline  Cmd+U"), MarkKind.Underline, t => t.TextDecorations = TextDecorations.Underline);
        Mark("S", Keys.Label("Strike through  Cmd+Shift+S"), MarkKind.Strike, t => t.TextDecorations = TextDecorations.Strikethrough);
        Mark("<>", Keys.Label("Code  Cmd+E"), MarkKind.Code, t => (t.FontFamily, t.FontSize) = (Ui.Mono, 12));
        _toggles[MarkKind.Link] = Add(Ui.Icon("link", 15, Look.Text), Keys.Label("Link  Cmd+K"), () => { if (_edit is { } e) AskLink(e); });
        color = Add(Ui.Row(2, Ui.Icon("color", 15, Look.Text), Ui.Icon("down", 12)), "Colour", () =>
        {
            if (_edit is not { } e) return;
            Menu(color, [Ui.Item("Normal", () => { e.Format(MarkKind.Color); e.Format(MarkKind.Highlight); }), null,
                .. Palette.Names.Select(n => new MenuItem { Header = Ui.Text(char.ToUpper(n[0]) + n[1..], 13, Palette.Text(n), FontWeight.Medium) }.With(m => m.Click += (_, _) => e.Format(MarkKind.Color, n))), null,
                .. Palette.Names.Select(n => new MenuItem { Header = Ui.Tag("Highlight " + n, n) }.With(m => m.Click += (_, _) => e.Format(MarkKind.Highlight, n)))]);
        });
        Popup = new Popup { Child = new Border { Classes = { "popup" }, Padding = new(4), Child = bar }, Placement = PlacementMode.Top, VerticalOffset = -6, IsLightDismissEnabled = false, WindowManagerAddShadowHint = false };
    }

    public void Hide() => Popup.IsOpen = false;

    /// <summary>Opens a menu of the bar. Afterwards the text has the focus again.</summary>
    void Menu(Control at, Control?[] items)
    {
        if (_row is not { } row || _edit is not { } edit || TopLevel.GetTopLevel(_editor) is not { } top) return;
        var menu = Ui.Menu(at, items);
        // A menu inside another popup does not notice clicks in the window by itself.
        void Elsewhere(object? sender, PointerPressedEventArgs e) { if ((e.Source as Visual)?.FindAncestorOfType<OverlayPopupHost>(true) is null) menu.Hide(); }
        top.AddHandler(InputElement.PointerPressedEvent, Elsewhere, RoutingStrategies.Tunnel);
        menu.Closed += (_, _) =>
        {
            top.RemoveHandler(InputElement.PointerPressedEvent, Elsewhere);
            // A click into other text has moved the focus there on purpose.
            Dispatcher.UIThread.Post(() => { if (top.FocusManager?.GetFocusedElement() is not (RichEdit or TextBox)) edit.Focus(); Update(row, edit); });
        };
    }

    public void Update(BlockRow row, RichEdit edit)
    {
        if (!edit.HasSelection || edit.Plain || edit.ReadOnly || !edit.IsFocused || TopLevel.GetTopLevel(edit) is Window { IsActive: false }) { Hide(); return; }
        (_row, _edit) = (row, edit);
        foreach (var (kind, b) in _toggles) b.Classes.Set("active", edit.Doc.Has(kind, edit.Start, edit.End));
        Popup.PlacementTarget = edit;
        var (a, z) = (edit.CaretRect(edit.Start), edit.CaretRect(edit.End));
        Popup.PlacementRect = a.Y == z.Y ? a.Union(z) : new Rect(0, a.Y, edit.Bounds.Width, a.Height);
        Popup.IsOpen = true;
    }

    public void AskLink(RichEdit edit)
    {
        Hide();
        Action close = null!;
        string current = edit.Doc.At(edit.Start, MarkKind.Link)?.Value ?? "";
        void Set(string? url) { close(); edit.Focus(); edit.Format(MarkKind.Link, url?.Trim() is { Length: > 0 } u ? u.Contains(':') ? u : "https://" + u : null); }
        var input = Ui.Input(current, "Web address", enter: Set);
        close = Ui.Popup(edit, current.Length == 0 ? new Border { Child = input } : Ui.Column(6, input, Ui.TextButton("Remove link", () => Set(null), "trash")), 320);
    }
}

public static class BlockMenu
{
    static readonly (BlockType Type, string Name, string Icon)[] Kinds =
    [
        (BlockType.Text, "Text", "text"), (BlockType.Heading1, "Heading 1", "h1"), (BlockType.Heading2, "Heading 2", "h2"), (BlockType.Heading3, "Heading 3", "h3"), (BlockType.Todo, "To-do", "todo"),
        (BlockType.Bullet, "Bulleted list", "bullet"), (BlockType.Number, "Numbered list", "number"), (BlockType.Toggle, "Toggle", "toggle"), (BlockType.Quote, "Quote", "quote"),
        (BlockType.Callout, "Note box", "callout"), (BlockType.Code, "Code", "code"),
    ];

    public static IEnumerable<Control> TurnItems(BlockEditor ed, List<Block> blocks) => Kinds.Select(k => Ui.Item(k.Name, () => ed.TurnInto(blocks, k.Type), k.Icon));

    public static List<Command> TurnCommands(BlockEditor ed, Block b) => [.. Kinds.Select(k => new Command(k.Name, "", Ui.Icon(k.Icon, 17, Look.Text), "", () => ed.TurnInto([b], k.Type)))];

    public static IEnumerable<Control> Colors(BlockEditor ed, List<Block> blocks) => Palette.Names.Select(n => (Control)new MenuItem { Header = Ui.Tag(char.ToUpper(n[0]) + n[1..], n) }.With(m => m.Click += (_, _) => ed.SetColor(blocks, n)))
        .Prepend(Ui.Item("None", () => ed.SetColor(blocks, null)));

    public static void Open(BlockEditor ed, Control at)
    {
        var blocks = ed.SelectedBlocks;
        if (blocks.Count == 0) return;
        bool text = blocks.Any(b => b.HasText);
        Ui.Menu(at,
            text ? Ui.Sub("Turn into", "undo", [.. TurnItems(ed, blocks), .. blocks.Count == 1 ? [new Separator(), Ui.Item("Page", () => ed.TurnIntoPage(blocks[0]), "page")] : Array.Empty<Control>()]) : null,
            Ui.Sub("Background", "color", Colors(ed, blocks)),
            null,
            Ui.Item("Duplicate", () => ed.Duplicate(blocks), "copy", "Cmd+D"),
            Ui.Item("Copy", () => ed.Copy(blocks), "copy", "Cmd+C"),
            Ui.Item("Move to page…", () => PagePicker.Open(at, ed.Shell, p => ed.MoveToPage(blocks, p!), p => !p.IsDatabase && p != ed.Page), "move"),
            null,
            Ui.Item("Delete", () => ed.Delete(blocks), "trash", "Del", danger: true));
    }
}

/// <summary>Search box with a list of pages to choose from.</summary>
public static class PagePicker
{
    public static void Open(Control at, IShell shell, Action<Page?> picked, Func<Page, bool>? filter = null, string? none = null)
    {
        var ws = shell.Workspace;
        var list = new StackPanel();
        Action close = null!;
        void Fill(string q)
        {
            list.Children.Clear();
            void Add(Control content, Page? p) => list.Children.Add(Ui.Button(content, () => { close(); picked(p); }).With(b => (b.HorizontalAlignment, b.HorizontalContentAlignment) = (HorizontalAlignment.Stretch, HorizontalAlignment.Left)));
            if (none is not null && q.Length == 0) Add(Ui.Text(none), null);
            foreach (var p in ws.Pages.Values.Where(p => !ws.IsTrashed(p) && filter?.Invoke(p) != false && p.Title.Contains(q, StringComparison.CurrentCultureIgnoreCase)).OrderByDescending(p => p.Updated).Take(40))
                Add(Ui.Row(7, Ui.PageIcon(p), Ui.Text(p.Name), Ui.Text(ws.Parent(p)?.Name ?? "", 11, Look.Faint)), p);
            if (list.Children.Count == 0) list.Children.Add(Ui.Text("No pages found", 13, Look.Faint).With(t => t.Margin = new(8)));
        }
        Fill("");
        close = Ui.Popup(at, Ui.Column(6, Ui.Input("", "Search pages", Fill), Ui.Scroll(list)), 320);
    }
}

public static class EmojiPicker
{
    const string All = """
        📄 page document|📝 note write|📓 notebook|📚 books read library|📖 book open|🔖 bookmark|📌 pin|📎 clip|🗂 folder files|📁 folder|📅 calendar date|🗓 calendar plan|✅ done check|☑️ check|⭐ star favourite|🌟 star shine
        💡 idea light|🔥 fire hot|⚡ energy fast|🎯 goal target|🚀 launch rocket start|🏆 win trophy|🥇 medal first|🎉 party celebrate|🎁 gift present|🎂 birthday cake|🎈 balloon|🔔 bell reminder|📣 announce|💬 chat talk|💭 thought
        ❤️ love heart|💛 heart yellow|💚 heart green|💙 heart blue|💜 heart purple|🖤 heart black|😀 smile happy|😂 laugh|😊 happy|😍 love|😎 cool|🤔 think|😴 sleep tired|😢 sad cry|😡 angry|🤯 wow mind|🥳 party|😇 angel|🤖 robot bot|👻 ghost|💀 skull
        👋 hello wave|👍 good yes thumb|👎 bad no|👏 clap|🙏 thanks please|💪 strong sport|🤝 deal hands|✍️ write|👀 look eyes|🧠 brain mind|👤 person|👥 people team|👨‍👩‍👧 family|🧑‍💻 developer computer|🧑‍🍳 cook|🧑‍🎓 student
        🏠 home house|🏢 office company|🏫 school|🏥 hospital|🏦 bank|🏭 factory|🏖 beach holiday|⛰ mountain|🏕 camp|🌍 world earth|🗺 map|🧭 compass|✈️ plane travel flight|🚗 car|🚆 train|🚲 bike|🛳 ship
        ☀️ sun|🌙 moon night|☁️ cloud|🌧 rain|❄️ snow winter|🌈 rainbow|🌊 sea wave water|🌱 plant grow|🌳 tree|🌸 flower spring|🌻 sunflower|🍀 luck|🍂 autumn|🌵 cactus
        🐶 dog|🐱 cat|🦊 fox|🐻 bear|🐼 panda|🦁 lion|🐸 frog|🐧 penguin|🦉 owl|🐝 bee|🦋 butterfly|🐢 turtle|🐬 dolphin|🐙 octopus
        🍎 apple fruit|🍋 lemon|🍓 strawberry|🥑 avocado|🥕 carrot|🍕 pizza|🍔 burger|🍜 soup noodle|🍣 sushi|🥗 salad|🍰 cake|🍪 cookie|☕ coffee|🍵 tea|🍷 wine|🍺 beer|🍽 food meal
        💻 laptop computer|🖥 computer screen|📱 phone mobile|⌨️ keyboard|🖨 printer|📷 camera photo|🎥 film video|🎬 movie|🎧 music headphones|🎵 music note|🎸 guitar|🎹 piano|🎮 game|🎲 dice game|♟ chess|🎨 art design paint|🧵 sew
        ⚽ football soccer|🏀 basketball|🎾 tennis|🏃 run|🏊 swim|🚴 cycle|🧘 yoga|🏋️ gym weight|⛷ ski
        💰 money|💶 euro money|💳 card pay|🧾 receipt invoice|📈 chart up growth|📉 chart down|📊 chart statistics|🧮 count|💼 work job business|🛒 shopping cart|🛍 shopping|📦 package box|🚚 delivery|🏷 tag label
        🔧 tool repair|🔨 hammer build|🛠 tools|⚙️ settings gear|🔩 screw|🧰 toolbox|🔌 plug electric|🔋 battery|🧪 test science|🔬 science|🔭 telescope|🧬 dna|💊 medicine pill|🩺 doctor health|🧯 safety|🔒 lock secret|🔑 key password|🛡 shield security
        ❓ question|❗ important|⚠️ warning|🚫 no forbidden|⛔ stop|♻️ recycle|🔁 repeat habit|⏰ alarm time|⏳ wait time|⌛ time|🕐 clock|🏁 finish flag|🚩 flag|🧩 puzzle piece|🪄 magic|🔮 future|💎 gem|👑 crown|🕯 candle|🪴 plant
        """;
    static readonly (string Symbol, string Words)[] Items = [.. All.Split(['|', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(x => (x[..x.IndexOf(' ')], x[x.IndexOf(' ')..]))];

    /// <summary>Calls back with the chosen symbol, or null for "none".</summary>
    public static void Open(Control at, Action<string?> picked, bool removable = false)
    {
        var grid = new WrapPanel();
        Action close = null!;
        void Fill(string q)
        {
            grid.Children.Clear();
            foreach (var (symbol, words) in Items.Where(i => i.Words.Contains(q.Trim(), StringComparison.OrdinalIgnoreCase) || i.Symbol == q.Trim()))
                grid.Children.Add(Ui.Button(new TextBlock { Text = symbol, FontSize = 20, FontFamily = Ui.Sans, TextAlignment = TextAlignment.Center }, () => { close(); picked(symbol); }, words.Trim()).With(b => (b.Width, b.Height, b.Padding) = (36, 36, default)));
        }
        Fill("");
        var head = Ui.Spread(Ui.Input("", "Search, or type your own symbol", Fill, t => { if (t.Trim().Length is > 0 and < 12) { close(); picked(grid.Children.Count == 0 || t.Any(c => c > 0x2000) ? t.Trim() : Items.First(i => i.Words.Contains(t.Trim(), StringComparison.OrdinalIgnoreCase)).Symbol); } }),
            [.. removable ? [Ui.TextButton("Remove", () => { close(); picked(null); })] : Array.Empty<Control>(),
             Ui.TextButton("Surprise me", () => { close(); picked(Items[Random.Shared.Next(Items.Length)].Symbol); })]);
        close = Ui.Popup(at, Ui.Column(8, head, Ui.Scroll(grid, 280)), 380);
    }
}
