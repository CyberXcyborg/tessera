using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Tessera.Editor;
using Tessera.Model;
using Tessera.Storage;
using Tessera.UI;

namespace Tessera.Database;

/// <summary>A database with its view tabs, tools and the selected view.</summary>
public sealed class DatabaseView : DockPanel
{
    readonly IShell _shell;
    readonly Page _db;
    readonly Rows _rows;
    readonly bool _inline;
    readonly Border _body = new();
    Action? _fit;
    readonly DockPanel _tools = new() { Margin = new(0, 2, 0, 6) };
    readonly DispatcherTimer _later = new() { Interval = TimeSpan.FromMilliseconds(60) };
    string _viewId, _search = "";
    DateTime _month = DateTime.Today, _from = DateTime.Today.AddDays(-7);
    double _day = 34;
    Vector _scrolled;
    Dictionary<ViewType, string> ViewNames => Enum.GetValues<ViewType>().ToDictionary(v => v, v => v.ToString());

    Schema Schema => _db.Schema!;
    Workspace Ws => _shell.Workspace;
    View View => Schema.Views.FirstOrDefault(v => v.Id == _viewId) ?? Schema.Views[0];
    bool Locked => Ws.ReadOnly || _db.Locked;

    public DatabaseView(IShell shell, Page db, bool inline = false)
    {
        (_shell, _db, _inline) = (shell, db, inline);
        _rows = new Rows(Ws, db);
        if (Schema.Views.Count == 0) Schema.Views.Add(new View { Name = "Table" });
        _viewId = Ws["view:" + db.Id] ?? Schema.Views[0].Id;
        if (inline)
        {
            var title = Ui.Button(Ui.Row(6, Ui.PageIcon(db, 17), Ui.Text(db.Name, 17, weight: FontWeight.SemiBold)), () => shell.Open(db), "Open as page").With(b => b.Padding = new(4, 2));
            var rename = Ui.IconButton("text", "Rename", () => Ui.Popup(title, new Border { Child = Ui.Input(db.Title, "Name", changed: t => { db.Title = t; Ws.Save(db); title.Content = Ui.Row(6, Ui.PageIcon(db, 17), Ui.Text(db.Name, 17, weight: FontWeight.SemiBold)); }) }), 13);
            SetDock(Ui.Row(2, title, rename).With(r => { SetDock(r, Dock.Top); Children.Add(r); }), Dock.Top);
        }
        SetDock(_tools, Dock.Top);
        Children.Add(_tools);
        Children.Add(_body);
        _body.SizeChanged += (_, _) => _fit?.Invoke();
        _later.Tick += (_, _) => { _later.Stop(); Draw(); };
        AttachedToVisualTree += (_, _) => { Ws.Changed += Later; Draw(); };
        DetachedFromVisualTree += (_, _) => { Ws.Changed -= Later; _later.Stop(); };
    }

    void Later() { if (!_later.IsEnabled) _later.Start(); }
    void SaveView() { Ws.Save(_db); Draw(); }

    List<Page> Visible() => [.. _rows.For(View).Where(r => _search.Length == 0 || Schema.Properties.Any(p => _rows.Text(r, p).Contains(_search, StringComparison.CurrentCultureIgnoreCase)))];
    List<Property> Shown() => [.. Schema.Properties.Where(p => !View.Hidden.Contains(p.Id))];

    void Draw()
    {
        // A value being edited in a popup belongs to a control of this view, so it must not be replaced now.
        if (Flyouts.Open > 0 || Flyouts.Pressed) { Later(); return; }
        DrawTools();
        DrawBody();
    }

    void DrawBody()
    {
        _fit = null;
        var rows = Visible();
        _body.Child = View.Type switch
        {
            ViewType.Board => Board(rows), ViewType.List => List(rows), ViewType.Gallery => Gallery(rows), ViewType.Calendar => Month(rows),
            ViewType.Timeline => Timeline(rows), ViewType.Chart => Chart(rows), _ => Table(rows),
        };
        _body.MaxHeight = _inline && View.Type is ViewType.Table or ViewType.Board or ViewType.Timeline ? 560 : double.PositiveInfinity;
    }

    // ---- tabs and tools

    void DrawTools()
    {
        _tools.Children.Clear();
        var tabs = new WrapPanel();
        foreach (var v in Schema.Views)
        {
            Button tab = null!;
            tab = Ui.Button(Ui.Row(5, Ui.Icon(Icons.For(v.Type), 14, v == View ? Look.Text : null), Ui.Text(v.Name, 13, v == View ? Look.Text : Look.Muted, v == View ? FontWeight.SemiBold : FontWeight.Normal)), () =>
            {
                if (v != View) { _viewId = v.Id; Ws["view:" + _db.Id] = v.Id; Draw(); }
                else if (!Locked) ViewMenu(tab, v);
            }, v.Name);
            tab.Classes.Set("active", v == View);
            tabs.Children.Add(tab);
        }
        Button add = null!;
        add = Ui.IconButton("plus", "Add a view", () => Ui.Menu(add, [.. ViewNames.Select(n => Ui.Item(n.Value, () =>
        {
            var v = new View { Name = n.Value, Type = n.Key };
            Schema.Views.Add(v);
            _viewId = v.Id;
            SaveView();
        }, Icons.For(n.Key)))]), 14);
        if (!Locked) tabs.Children.Add(add);

        Button filter = null!, sort = null!, props = null!, more = null!;
        var search = Ui.Input(_search, "Search", t => { _search = t; DrawBody(); });
        (search.Width, search.IsVisible) = (150, _search.Length > 0);
        filter = Ui.IconButton("filter", "Filter", () => FilterPopup(filter), 15, View.Filters.Count > 0 ? Look.Accent : null);
        sort = Ui.IconButton("sort", "Sort", () => SortPopup(sort), 15, View.Sorts.Count > 0 ? Look.Accent : null);
        props = Ui.IconButton("eye", "Properties", () => PropertiesPopup(props), 15);
        more = Ui.IconButton("dots", "More", () => Ui.Menu(more,
            Ui.Item("Import CSV into this database…", Locked ? null : ImportCsv, "import"), Ui.Item("Export this view as CSV…", ExportCsv, "export"), null,
            Ui.Item("Open as page", _inline ? () => _shell.Open(_db) : null, "expand")), 15);
        var add2 = Ui.TextButton("New", () => Create(null, ""), "plus", style: "primary");
        add2.IsVisible = !Locked;
        var right = Ui.Row(2, search, Ui.IconButton("search", "Search in this database", () => { search.IsVisible = !search.IsVisible; if (search.IsVisible) search.Focus(); else if (_search.Length > 0) { _search = ""; Draw(); } }, 15), filter, sort, props, more, add2.With(b => b.Margin = new(6, 0, 0, 0)));
        if (Locked) (filter.IsVisible, sort.IsVisible, props.IsVisible) = (false, false, false);
        right.VerticalAlignment = VerticalAlignment.Top;
        SetDock(right, Ui.Narrow ? Dock.Bottom : Dock.Right);
        _tools.Children.Add(right);
        _tools.Children.Add(tabs);
    }

    void ViewMenu(Control at, View v) => Ui.Menu(at,
        Ui.Item("Rename…", () => { Action close = null!; close = Ui.Popup(at, new Border { Child = Ui.Input(v.Name, "Name", enter: t => { close(); if (t.Trim().Length > 0) { v.Name = t.Trim(); SaveView(); } }) }); }, "text"),
        Ui.Sub("Show as", Icons.For(v.Type), ViewNames.Select(n => Ui.Item(n.Value, () => { v.Type = n.Key; SaveView(); }, Icons.For(n.Key)))),
        v.Type is ViewType.Board or ViewType.Chart ? Ui.Sub("Group by", "board", Schema.Properties.Where(Rows.CanGroup).Select(p => Ui.Item(p.Name, () => { v.GroupBy = p.Id; SaveView(); }, p == _rows.GroupProperty(v) ? "check" : null))) : null,
        v.Type is ViewType.Calendar or ViewType.Timeline ? Ui.Sub("Use date", "calendar", Schema.Properties.Where(p => p.Type == PropType.Date).Select(p => Ui.Item(p.Name, () => { v.DateProperty = p.Id; SaveView(); }, p == _rows.DateProperty(v) ? "check" : null))) : null,
        Ui.Item("Duplicate", () => { var c = Json.Read<View>(Json.Write(v)); (c.Id, c.Name) = (Ids.New(), v.Name + " (copy)"); Schema.Views.Add(c); _viewId = c.Id; SaveView(); }, "copy"), null,
        Ui.Item("Delete view", Schema.Views.Count > 1 ? () => { Schema.Views.Remove(v); SaveView(); } : null, "trash", danger: true));

    void Create(Property? preset, string value, bool open = true)
    {
        if (Locked) return;
        var row = _rows.Add(View, "", preset, value);
        if (open) _shell.Peek(row);
    }

    void FilterPopup(Control at)
    {
        var list = new StackPanel { Spacing = 6 };
        void Done() { Ws.Save(_db); Fill(); }
        void Fill()
        {
            list.Children.Clear();
            if (View.Filters.Count > 1) list.Children.Add(Ui.Choice([("All conditions must match", false), ("Any condition may match", true)], View.MatchAny, v => { View.MatchAny = v; Ws.Save(_db); }));
            foreach (var f in View.Filters.ToList())
            {
                if (Schema.Find(f.Property) is not { } p) { View.Filters.Remove(f); continue; }
                var line = new WrapPanel { ItemSpacing = 5, LineSpacing = 4 };
                line.Children.Add(Ui.Choice(Schema.Properties.Select(x => (x.Name, x.Id)), f.Property, v => { f.Property = v; f.Op = Rows.Operators(Schema.Find(v)!.Type)[0]; f.Value = ""; Done(); }));
                line.Children.Add(Ui.Choice(Rows.Operators(p.Type).Select(o => (o, o)), f.Op, v => { f.Op = v; Done(); }));
                if (Rows.NeedsValue(f.Op))
                    line.Children.Add(p.HasOptions && f.Op is "is" or "is not" && p.HasOptions ? Ui.Choice(p.Options.Select(o => (o.Name, o.Id)), f.Value, v => { f.Value = v; Ws.Save(_db); })
                        : Ui.Input(f.Value, p.Type is PropType.Date or PropType.Created or PropType.Updated ? "today or 2026-01-31" : "Value", v => { f.Value = v; Ws.Save(_db); }).With(t => t.Width = 150));
                line.Children.Add(Ui.IconButton("close", "Remove condition", () => { View.Filters.Remove(f); Done(); }, 13));
                list.Children.Add(line);
            }
            list.Children.Add(Ui.TextButton("Add condition", () => { var p = Schema.Properties[0]; View.Filters.Add(new Filter { Property = p.Id, Op = Rows.Operators(p.Type)[0] }); Done(); }, "plus"));
        }
        Fill();
        Ui.Popup(at, Ui.Scroll(list, 380), 460, Draw, PlacementMode.BottomEdgeAlignedRight);
    }

    void SortPopup(Control at)
    {
        var list = new StackPanel { Spacing = 6 };
        void Done() { Ws.Save(_db); Fill(); }
        void Fill()
        {
            list.Children.Clear();
            foreach (var s in View.Sorts.ToList())
                list.Children.Add(Ui.Row(5, Ui.Choice(Schema.Properties.Select(x => (x.Name, x.Id)), s.Property, v => { s.Property = v; Ws.Save(_db); }),
                    Ui.Choice([("Ascending", false), ("Descending", true)], s.Descending, v => { s.Descending = v; Ws.Save(_db); }), Ui.IconButton("close", "Remove", () => { View.Sorts.Remove(s); Done(); }, 13)));
            list.Children.Add(Ui.TextButton("Add sorting", () => { View.Sorts.Add(new SortRule { Property = Schema.Properties[0].Id }); Done(); }, "plus"));
        }
        Fill();
        Ui.Popup(at, list, 360, Draw, PlacementMode.BottomEdgeAlignedRight);
    }

    void PropertiesPopup(Control at)
    {
        var list = new StackPanel();
        Action close = null!;
        void Fill()
        {
            list.Children.Clear();
            foreach (var p in Schema.Properties)
            {
                bool hidden = View.Hidden.Contains(p.Id);
                Button settings = null!;
                settings = Ui.IconButton("settings", "Change " + p.Name, () => { close(); Dispatcher.UIThread.Post(() => PropertyMenu.Open(at, _shell, _rows, p, SaveView)); }, 13);
                var item = new CheckBox { IsChecked = !hidden, IsEnabled = p.Type != PropType.Title, FontSize = 13, MinHeight = 28, Content = Ui.Row(6, Ui.Icon(Icons.For(p.Type), 14), Ui.Text(p.Name)) };
                AutomationProperties.SetName(item, "Show " + p.Name);
                item.IsCheckedChanged += (_, _) => { if (item.IsChecked == true) View.Hidden.Remove(p.Id); else View.Hidden.Add(p.Id); Ws.Save(_db); };
                list.Children.Add(Ui.Spread(item, settings));
            }
            list.Children.Add(Ui.TextButton("Add property", () => { close(); Dispatcher.UIThread.Post(() => PropertyMenu.Add(at, _shell, _rows, SaveView)); }, "plus"));
        }
        Fill();
        close = Ui.Popup(at, Ui.Scroll(list, 400), 270, Draw, PlacementMode.BottomEdgeAlignedRight);
    }

    async void ExportCsv()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
        if (await storage.SaveFilePickerAsync(new() { SuggestedFileName = _db.Name + ".csv", DefaultExtension = Ui.Touch ? null : "csv" /* Android would add it a second time */ }) is not { } file) return;
        await using var w = new StreamWriter(await file.OpenWriteAsync(), new System.Text.UTF8Encoding(true));
        await w.WriteAsync(_rows.ToCsv(View));
        _shell.Toast("Exported");
    }

    async void ImportCsv()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
        if (await storage.OpenFilePickerAsync(new() { FileTypeFilter = [new("CSV") { Patterns = ["*.csv"] }] }) is not [var file]) return;
        using var r = new StreamReader(await file.OpenReadAsync());
        var data = Csv.Parse(await r.ReadToEndAsync());
        if (data.Count < 2) { _shell.Toast("This file has no rows"); return; }
        var columns = data[0].Select(h => Schema.Properties.FirstOrDefault(p => p.Name.Equals(h.Trim(), StringComparison.CurrentCultureIgnoreCase) && !p.ReadOnly)).ToList();
        if (!columns.Contains(Schema.Title)) columns[0] = Schema.Title;
        foreach (var line in data.Skip(1))
        {
            var (title, props) = ("", new Dictionary<string, string>());
            for (int i = 0; i < Math.Min(line.Count, columns.Count); i++)
                if (columns[i] is { Type: PropType.Title }) title = line[i];
                else if (columns[i] is { } p && Rows.Import(p, line[i]) is { Length: > 0 } v) props[p.Id] = v;
            Ws.Create(_db.Id, title, props: props);
        }
        Ws.Save(_db);
        _shell.Toast($"{data.Count - 1} rows imported");
    }

    void RowMenu(Control at, Page r) => Ui.Menu(at,
        Ui.Item("Open", () => _shell.Open(r), "expand"), Ui.Item("Open at the side", () => _shell.Peek(r), "sidebar"), Ui.Item("Open in new tab", () => _shell.Open(r, true), "page"), null,
        Ui.Item("Duplicate", Locked ? null : () => Ws.Duplicate(r), "copy"),
        Ui.Item("Move to trash", Locked ? null : () => { Ws.SetTrashed(r, true); _shell.Toast($"{r.Name} moved to trash", "Undo", () => Ws.SetTrashed(r, false)); }, "trash", danger: true));

    static void OnRightClick(Control c, Action run) => c.ContextRequested += (_, e) => { e.Handled = true; run(); };

    // ---- table

    Control Table(List<Page> rows)
    {
        double handle = Ui.Touch ? 0 : 30;
        var props = Shown();
        double Width(Property p) => View.Widths.GetValueOrDefault(p.Id, p.Type == PropType.Title ? 260 : p.Type == PropType.Checkbox ? 90 : 165);
        var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(handle, 0, 0, 0) };
        foreach (var p in props)
        {
            Button name = null!;
            name = Ui.Button(Ui.Row(6, Ui.Icon(Icons.For(p.Type), 14), Ui.Text(p.Name, 12.5, Look.Muted)), () => { if (!Locked) PropertyMenu.Open(name, _shell, _rows, p, SaveView, View); }, p.Name);
            (name.HorizontalAlignment, name.HorizontalContentAlignment) = (HorizontalAlignment.Stretch, HorizontalAlignment.Left);
            Drag.Enable(name, p, p.Name, _shell);
            var grip = new Border { Width = 7, Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.SizeWestEast), HorizontalAlignment = HorizontalAlignment.Right };
            var cell = new DropZone { Width = Width(p), BorderBrush = Look.Line, BorderThickness = new(0, 0, 1, 0), Child = new Panel { Children = { name, grip } } };
            cell.Over = (o, _) => { bool ok = o is Property q && q != p && !Locked; cell.Background = ok ? Look.Selection : null; return ok; };
            cell.Left = () => cell.Background = null;
            cell.Dropped = (o, at) => { var q = (Property)o; Schema.Properties.Remove(q); Schema.Properties.Insert(Schema.Properties.IndexOf(p) + (at.X > cell.Width / 2 ? 1 : 0), q); SaveView(); };
            double? from = null;
            grip.PointerPressed += (_, e) => { from = e.GetPosition(this).X - cell.Width; e.Pointer.Capture(grip); e.Handled = true; };
            grip.PointerMoved += (_, e) => { if (from is { } x) cell.Width = Math.Clamp(e.GetPosition(this).X - x, 60, 900); };
            grip.PointerReleased += (_, e) => { if (from is null) return; from = null; e.Pointer.Capture(null); View.Widths[p.Id] = Math.Round(cell.Width); SaveView(); };
            head.Children.Add(cell);
        }
        Button addProp = null!;
        addProp = Ui.IconButton("plus", "Add a property", () => PropertyMenu.Add(addProp, _shell, _rows, SaveView), 14);
        if (!Locked) head.Children.Add(addProp);

        double total = handle + props.Sum(Width);
        bool sorted = View.Sorts.Count > 0;
        Control Line(Page r)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, MinHeight = 34 };
            Button grip = null!;
            grip = Ui.IconButton("grip", "Row options, drag to move", () => RowMenu(grip, r), 13);
            (grip.Width, grip.Opacity, grip.Padding) = (handle, 0, new(3));
            Drag.Enable(grip, r, r.Name, _shell);
            line.Children.Add(grip);
            foreach (var p in props)
            {
                Control content = Cells.Cell(_shell, _rows, r, p);
                if (p.Type == PropType.Number && content is Button number) number.HorizontalContentAlignment = HorizontalAlignment.Right;
                if (p.Type == PropType.Title)
                {
                    var open = Ui.TextButton("Open", () => _shell.Peek(r), "expand").With(b => (b.Opacity, b.Padding, b.VerticalAlignment) = (Ui.Touch ? 1 : 0, new(5, 2), VerticalAlignment.Center));
                    if (!Ui.Touch)
                    {
                        open.GotFocus += (_, _) => open.Opacity = 1;
                        open.LostFocus += (_, _) => open.Opacity = 0;
                        line.PointerEntered += (_, _) => open.Opacity = 1;
                        line.PointerExited += (_, _) => open.Opacity = 0;
                    }
                    content = Ui.Spread(Ui.Row(0, Ui.PageIcon(r, 15).With(i => (i.Margin, i.IsVisible) = (new(8, 0, 0, 0), r.Icon is not null)), content), open).With(d => d.HorizontalSpacing = 0);
                }
                line.Children.Add(new Border { Width = Width(p), BorderBrush = Look.Line, BorderThickness = new(0, 0, 1, 1), Child = content });
            }
            line.PointerEntered += (_, _) => grip.Opacity = 1;
            line.PointerExited += (_, _) => grip.Opacity = 0;
            var zone = new DropZone { Child = line, Background = Brushes.Transparent, BorderThickness = new(0, 2, 0, 0), Margin = new(0, -2, 0, 0) };
            zone.Over = (o, _) => { bool ok = o is Page q && q != r && q.ParentId == _db.Id && !sorted && !Locked; zone.BorderBrush = ok ? Look.Accent : null; return ok; };
            zone.Left = () => zone.BorderBrush = null;
            zone.Dropped = (o, _) => Ws.Move((Page)o, _db.Id, r);
            OnRightClick(zone, () => RowMenu(grip, r));
            return zone;
        }
        // Only the rows in sight exist as controls, so large databases stay quick.
        var items = new ItemsControl { ItemsSource = rows, ItemTemplate = new FuncDataTemplate<Page>((r, _) => r is null ? new Border() : Line(r)), ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel()), MinWidth = total, Margin = new(0, 0, 0, 8) };
        var scroll = new ScrollViewer { Content = items, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
        var foot = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(handle, 0, 0, 0), MinHeight = 30 };
        foreach (var p in props)
        {
            Button b = null!;
            var f = View.Totals.GetValueOrDefault(p.Id);
            b = Ui.Button(Ui.Row(5, Ui.Text(f ?? "Calculate", 11.5, Look.Faint), Ui.Text(f is null ? "" : _rows.Total(rows, p, f), 12.5, weight: FontWeight.Medium)), () => Ui.Menu(b, [Ui.Item("None", () => { View.Totals.Remove(p.Id); SaveView(); }), null,
                .. Rows.Functions.Where(x => x != "list").Select(x => Ui.Item(char.ToUpper(x[0]) + x[1..], () => { View.Totals[p.Id] = x; SaveView(); }, x == f ? "check" : null))]), "Calculate " + p.Name);
            (b.Width, b.HorizontalContentAlignment, b.IsEnabled, b.Opacity) = (Width(p), HorizontalAlignment.Right, !Locked, f is null && !Ui.Touch ? 0 : 1);
            b.PointerEntered += (_, _) => b.Opacity = 1;
            b.PointerExited += (_, _) => b.Opacity = View.Totals.ContainsKey(p.Id) || Ui.Touch ? 1 : 0;
            foot.Children.Add(b);
        }
        // Header and totals follow the rows sideways.
        var (headShift, footShift) = (new TranslateTransform(), new TranslateTransform());
        (head.RenderTransform, foot.RenderTransform) = (headShift, footShift);
        scroll.ScrollChanged += (_, _) => { headShift.X = footShift.X = -scroll.Offset.X; _scrolled = scroll.Offset; };
        var keep = _scrolled;
        scroll.Loaded += (_, _) => scroll.Offset = keep;
        var add = Ui.TextButton("New row", () => Create(null, "", open: false), "plus", Look.Muted).With(b => (b.IsVisible, b.Margin, b.HorizontalAlignment) = (!Locked, new(Math.Max(0, handle - 8), 0, 0, 0), HorizontalAlignment.Left));
        var grid = new Grid { RowDefinitions = new("Auto,Auto,Auto,Auto"), ClipToBounds = true, VerticalAlignment = VerticalAlignment.Top };
        Control[] parts = [new Border { BorderBrush = Look.Line, BorderThickness = new(0, 1), Child = head, ClipToBounds = true }, scroll, add, new Border { Child = foot, ClipToBounds = true }];
        for (int i = 0; i < parts.Length; i++) { Grid.SetRow(parts[i], i); grid.Children.Add(parts[i]); }
        // The rows take what is left between header and footer.
        _fit = () => scroll.MaxHeight = Math.Max(120, (_inline ? 560 : _body.Bounds.Height) - 110);
        scroll.MaxHeight = Math.Max(120, (_inline || _body.Bounds.Height < 200 ? 560 : _body.Bounds.Height) - 110);
        return grid;
    }

    // ---- cards

    Control Card(Page r, bool picture = false)
    {
        var body = new StackPanel { Spacing = 5, Margin = new(11, 9) };
        body.Children.Add(Ui.Row(5, Ui.PageIcon(r, 15).With(i => i.IsVisible = r.Icon is not null), Ui.Wrapped(r.Name, 13.5).With(t => (t.FontWeight, t.MaxWidth) = (FontWeight.Medium, 210))));
        foreach (var p in Shown().Where(p => p.Type != PropType.Title && _rows.Text(r, p).Length > 0 && !(p.Type == PropType.Checkbox && r.Props.GetValueOrDefault(p.Id) != "1")))
            body.Children.Add(Cells.Show(_rows, r, p, 12.5).With(c => { ToolTip.SetTip(c, p.Name); c.HorizontalAlignment = HorizontalAlignment.Left; }));
        var content = new StackPanel();
        if (picture) content.Children.Add(r.Cover is not null ? Ui.Cover(Ws, r.Cover, 110) : FirstPicture(r) is { } file ? Ui.Cover(Ws, file, 110)
            : new Border { Height = 110, Background = Look.Sunken, Child = Ui.PageIcon(r, 34).With(i => (i.HorizontalAlignment, i.VerticalAlignment, i.Opacity) = (HorizontalAlignment.Center, VerticalAlignment.Center, 0.7)) });
        content.Children.Add(body);
        var card = Ui.Button(content, () => _shell.Peek(r), r.Name, "card");
        ToolTip.SetTip(card, null);
        Drag.Enable(card, r, r.Name, _shell);
        OnRightClick(card, () => RowMenu(card, r));
        return card;
    }

    string? FirstPicture(Page r) => Block.Walk(Ws.Content(r.Id)).FirstOrDefault(b => b.Type == BlockType.Image)?.Ref;

    Control Hint(string text, string button, Action run) => Ui.Column(8, Ui.Wrapped(text, 13.5, Look.Muted), Ui.TextButton(button, run, "plus", style: "primary").With(b => (b.HorizontalAlignment, b.IsVisible) = (HorizontalAlignment.Left, !Locked))).With(c => c.Margin = new(8, 18));

    void AddProperty(string name, PropType type)
    {
        Schema.Properties.Add(new Property { Name = name, Type = type, Options = type == PropType.Status ? Schema.StatusOptions() : [] });
        SaveView();
    }

    Control Board(List<Page> rows)
    {
        if (_rows.GroupProperty(View) is not { } by) return Hint("A board groups items by a status or select property.", "Add a status property", () => AddProperty("Status", PropType.Status));
        var columns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        foreach (var g in Rows.Groups(by, rows))
        {
            if (g.Value == "" && g.Rows.Count == 0 && by.Type != PropType.Checkbox) continue;
            var cards = new StackPanel { Spacing = 7 };
            foreach (var r in g.Rows)
            {
                var slot = new DropZone { Child = Card(r), BorderThickness = new(0, 3, 0, 0), Margin = new(0, -3, 0, 0) };
                slot.Over = (o, _) => { bool ok = o is Page q && q != r && q.ParentId == _db.Id && !Locked; slot.BorderBrush = ok ? Look.Accent : null; return ok; };
                slot.Left = () => slot.BorderBrush = null;
                slot.Dropped = (o, _) => { PutInGroup((Page)o, by, g.Value); Ws.Move((Page)o, _db.Id, r); };
                cards.Children.Add(slot);
            }
            cards.Children.Add(Ui.TextButton("New", () => Create(by, g.Value), "plus", Look.Muted).With(b => (b.IsVisible, b.HorizontalAlignment) = (!Locked, HorizontalAlignment.Left)));
            var zone = new DropZone { Width = 264, Padding = new(8), CornerRadius = new(8), Background = Look.Sunken, VerticalAlignment = VerticalAlignment.Top };
            zone.Child = Ui.Column(8, Ui.Row(7, Ui.Tag(g.Name, g.Color), Ui.Text(g.Rows.Count.ToString(), 12, Look.Faint)), cards);
            zone.Over = (o, _) => { bool ok = o is Page q && q.ParentId == _db.Id && !Locked; zone.Background = ok ? Look.Selection : Look.Sunken; return ok; };
            zone.Left = () => zone.Background = Look.Sunken;
            zone.Dropped = (o, _) => PutInGroup((Page)o, by, g.Value);
            columns.Children.Add(zone);
        }
        return new ScrollViewer { Content = columns, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new(0, 0, 0, 12) };
    }

    void PutInGroup(Page r, Property by, string value)
    {
        // A card with several tags keeps its other tags.
        if (by.Type == PropType.MultiSelect && value.Length > 0) value = string.Join(',', Rows.List(r, by).Append(value).Distinct());
        _rows.Set(r, by, value);
    }

    Control Wrap(Control content) => _inline ? content : new ScrollViewer { Content = content, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };

    Control List(List<Page> rows)
    {
        var list = new StackPanel();
        foreach (var r in rows)
        {
            var values = Ui.Row(10, [.. Shown().Where(p => p.Type != PropType.Title && _rows.Text(r, p).Length > 0).Take(5).Select(p => Cells.Show(_rows, r, p, 12.5))]);
            var item = Ui.Button(Ui.Spread(Ui.Row(7, Ui.PageIcon(r), Ui.Text(r.Name, 14)), values), () => _shell.Peek(r), r.Name);
            (item.HorizontalAlignment, item.HorizontalContentAlignment) = (HorizontalAlignment.Stretch, HorizontalAlignment.Stretch);
            OnRightClick(item, () => RowMenu(item, r));
            list.Children.Add(item);
        }
        list.Children.Add(Ui.TextButton("New", () => Create(null, ""), "plus", Look.Muted).With(b => b.IsVisible = !Locked));
        return Wrap(list);
    }

    Control Gallery(List<Page> rows)
    {
        var wrap = new WrapPanel { ItemSpacing = 12, LineSpacing = 12 };
        foreach (var r in rows) wrap.Children.Add(Card(r, true).With(c => (c.Width, c.VerticalAlignment) = (236, VerticalAlignment.Top)));
        wrap.Children.Add(Ui.TextButton("New", () => Create(null, ""), "plus", Look.Muted).With(b => b.IsVisible = !Locked));
        return Wrap(wrap);
    }

    // ---- dates

    Control NeedDate() => Hint("This view places items by a date property.", "Add a date property", () => AddProperty("Date", PropType.Date));

    void MoveDate(Page r, Property p, DateTime to)
    {
        var old = Rows.Dates(r, p);
        var start = to.Date + (old?.Start.TimeOfDay ?? default);
        _rows.Set(r, p, Rows.DateValue(start, old?.End is { } e ? start + (e - old.Value.Start) : null, old?.HasTime ?? false));
    }

    Control Month(List<Page> rows)
    {
        if (_rows.DateProperty(View) is not { } by) return NeedDate();
        var first = new DateTime(_month.Year, _month.Month, 1);
        var week = System.Globalization.CultureInfo.CurrentCulture.DateTimeFormat;
        var start = first.AddDays(-(((int)first.DayOfWeek - (int)week.FirstDayOfWeek + 7) % 7));
        var dated = rows.Select(r => (Row: r, Dates: Rows.Dates(r, by))).Where(x => x.Dates is not null).ToList();
        var grid = new Grid { ColumnDefinitions = new("*,*,*,*,*,*,*"), RowDefinitions = new("Auto,*,*,*,*,*,*") };
        for (int i = 0; i < 7; i++) grid.Children.Add(Ui.Text(week.AbbreviatedDayNames[((int)week.FirstDayOfWeek + i) % 7], 12, Look.Faint).With(t => { Grid.SetColumn(t, i); (t.HorizontalAlignment, t.Margin) = (HorizontalAlignment.Center, new(4)); }));
        for (int i = 0; i < 42; i++)
        {
            var day = start.AddDays(i);
            var items = new StackPanel { Spacing = 3 };
            var today = day == DateTime.Today;
            var add = Ui.IconButton("plus", $"Add on {day:d MMM}", () => Create(by, Rows.DateValue(day, null, false)), 12).With(b => (b.Opacity, b.IsVisible, b.Padding) = (Ui.Touch ? 0.5 : 0, !Locked, new(3)));
            items.Children.Add(Ui.Spread(add.With(a => a.HorizontalAlignment = HorizontalAlignment.Left), new Border { CornerRadius = new(10), MinWidth = 20, Padding = new(5, 1), Background = today ? Look.Accent : null, Child = Ui.Text(day.Day == 1 ? day.ToString("d MMM") : day.Day.ToString(), 12, today ? Look.AccentText : day.Month == _month.Month ? Look.Text : Look.Faint) }));
            foreach (var x in dated.Where(x => x.Dates!.Value.Start.Date <= day && (x.Dates.Value.End ?? x.Dates.Value.Start).Date >= day).OrderBy(x => x.Dates!.Value.Start))
            {
                var r = x.Row;
                var color = _rows.GroupProperty(View) is { } g && Rows.Options(r, g).FirstOrDefault() is { } o ? o.Color : "teal";
                var item = Ui.Button(Ui.Text((x.Dates!.Value.HasTime && x.Dates.Value.Start.Date == day ? x.Dates.Value.Start.ToString("HH:mm ") : "") + r.Name, 12, Palette.Text(color)), () => _shell.Peek(r), r.Name);
                (item.Background, item.HorizontalAlignment, item.HorizontalContentAlignment, item.Padding) = (Palette.Back(color), HorizontalAlignment.Stretch, HorizontalAlignment.Left, new(6, 2));
                Drag.Enable(item, r, r.Name, _shell);
                OnRightClick(item, () => RowMenu(item, r));
                items.Children.Add(item);
            }
            var zone = new DropZone { Child = items, MinHeight = 92, Padding = new(4), BorderBrush = Look.Line, BorderThickness = new(i % 7 == 0 ? 1 : 0, i < 7 ? 1 : 0, 1, 1), Background = Brushes.Transparent };
            if (!Ui.Touch) { zone.PointerEntered += (_, _) => add.Opacity = 1; zone.PointerExited += (_, _) => add.Opacity = 0; }
            zone.Over = (o, _) => { bool ok = o is Page q && q.ParentId == _db.Id && !Locked; zone.Background = ok ? Look.Selection : Brushes.Transparent; return ok; };
            zone.Left = () => zone.Background = Brushes.Transparent;
            zone.Dropped = (o, _) => MoveDate((Page)o, by, day);
            Grid.SetColumn(zone, i % 7);
            Grid.SetRow(zone, 1 + i / 7);
            grid.Children.Add(zone);
        }
        void Go(int m) { _month = m == 0 ? DateTime.Today : first.AddMonths(m); Draw(); }
        var without = rows.Count - dated.Count;
        var bar = Ui.Spread(Ui.Row(8, Ui.Text(first.ToString("MMMM yyyy"), 15, weight: FontWeight.SemiBold), Ui.Text(without > 0 ? $"{without} without a date" : "", 12, Look.Faint)),
            Ui.IconButton("back", "Previous month", () => Go(-1)), Ui.TextButton("Today", () => Go(0)), Ui.IconButton("forward", "Next month", () => Go(1)));
        return Wrap(Ui.Column(6, bar, grid));
    }

    Control Timeline(List<Page> rows)
    {
        if (_rows.DateProperty(View) is not { } by) return NeedDate();
        const int days = 120;
        const double names = 190, height = 34;
        var dated = rows.Where(r => Rows.Dates(r, by) is not null).ToList();
        var canvas = new Canvas { Width = days * _day, Height = Math.Max(160, dated.Count * height + 44), Background = Brushes.Transparent, ClipToBounds = true };
        for (int i = 0; i < days; i++)
        {
            var d = _from.AddDays(i).Date;
            bool month = d.Day == 1 || i == 0, label = _day >= 24 || d.DayOfWeek == DayOfWeek.Monday;
            if (d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday || month) canvas.Children.Add(new Border { Width = month ? 1 : _day, Height = 4000, Background = month ? Look.Line : Look.Sunken }.With(b => { Canvas.SetLeft(b, i * _day); Canvas.SetTop(b, 38); }));
            if (month) canvas.Children.Add(Ui.Text(d.ToString("MMMM yyyy"), 12, weight: FontWeight.Medium).With(t => { Canvas.SetLeft(t, i * _day + 4); }));
            if (label) canvas.Children.Add(Ui.Text(d.Day.ToString(), 11, d == DateTime.Today ? Look.Accent : Look.Faint, d == DateTime.Today ? FontWeight.Bold : FontWeight.Normal).With(t => { (t.Width, t.TextAlignment) = (_day, TextAlignment.Center); Canvas.SetLeft(t, i * _day); Canvas.SetTop(t, 19); }));
            if (d == DateTime.Today) canvas.Children.Add(new Border { Width = 2, Height = 4000, Background = Look.Accent }.With(b => { Canvas.SetLeft(b, (i + 0.5) * _day); Canvas.SetTop(b, 38); }));
        }
        var list = new StackPanel { Width = names, Margin = new(0, 42, 0, 0) };
        for (int n = 0; n < dated.Count; n++)
        {
            var r = dated[n];
            var (s, e, _) = Rows.Dates(r, by)!.Value;
            var end = (e ?? s).Date;
            list.Children.Add(Ui.Button(Ui.Row(5, Ui.PageIcon(r, 14), Ui.Text(r.Name).With(t => t.MaxWidth = names - 40)), () => _shell.Peek(r), r.Name).With(b => (b.Height, b.HorizontalAlignment, b.HorizontalContentAlignment) = (height, HorizontalAlignment.Stretch, HorizontalAlignment.Left)));
            var color = _rows.GroupProperty(View) is { } g && Rows.Options(r, g).FirstOrDefault() is { } o ? o.Color : "teal";
            var grip = new Border { Width = 8, Background = Brushes.Transparent, HorizontalAlignment = HorizontalAlignment.Right, Cursor = new Cursor(StandardCursorType.SizeWestEast) };
            var bar = new Border { Height = height - 9, CornerRadius = new(6), Background = Palette.Back(color), Padding = new(8, 0, 0, 0), Cursor = new Cursor(StandardCursorType.Hand), Child = new Panel { Children = { Ui.Text(r.Name, 12.5, Palette.Text(color)), grip } } };
            double left = (s.Date - _from.Date).TotalDays * _day, width = ((end - s.Date).TotalDays + 1) * _day;
            (bar.Width, int top) = (width - 2, (int)(43 + n * height));
            Canvas.SetLeft(bar, left);
            Canvas.SetTop(bar, top);
            ToolTip.SetTip(bar, $"{r.Name}\n{_rows.Text(r, by)}");
            double? from = null;
            bool sizing = false, moved = false;
            bar.PointerPressed += (_, a) => { if (!a.GetCurrentPoint(bar).Properties.IsLeftButtonPressed) return; (from, sizing, moved) = (a.GetPosition(canvas).X, a.GetPosition(bar).X > bar.Bounds.Width - 9, false); a.Pointer.Capture(bar); a.Handled = true; };
            bar.PointerMoved += (_, a) =>
            {
                if (from is not { } x || Locked) return;
                double by2 = a.GetPosition(canvas).X - x;
                if (Math.Abs(by2) > 4) moved = true;
                if (sizing) bar.Width = Math.Max(_day - 2, width - 2 + by2); else Canvas.SetLeft(bar, left + by2);
            };
            bar.PointerReleased += (_, a) =>
            {
                if (from is not { } x) return;
                from = null;
                a.Pointer.Capture(null);
                if (!moved) { _shell.Peek(r); return; }
                int shift = (int)Math.Round((a.GetPosition(canvas).X - x) / _day);
                if (sizing) _rows.Set(r, by, Rows.DateValue(s, e is null && shift <= 0 ? null : (e ?? s).AddDays(Math.Max(shift, -(end - s.Date).TotalDays)), Rows.Dates(r, by)!.Value.HasTime));
                else MoveDate(r, by, s.AddDays(shift));
                Draw();
            };
            OnRightClick(bar, () => RowMenu(bar, r));
            canvas.Children.Add(bar);
        }
        void Go(int d) { _from = d == 0 ? DateTime.Today.AddDays(-7) : _from.AddDays(d); Draw(); }
        var tools = Ui.Spread(Ui.Choice([("Days", 34.0), ("Weeks", 18.0), ("Months", 8.0)], _day, d => { _day = d; Draw(); }).With(c => c.HorizontalAlignment = HorizontalAlignment.Left),
            Ui.TextButton("New", () => Create(by, Rows.DateValue(DateTime.Today, null, false)), "plus").With(b => b.IsVisible = !Locked), Ui.IconButton("back", "Earlier", () => Go(-28)), Ui.TextButton("Today", () => Go(0)), Ui.IconButton("forward", "Later", () => Go(28)));
        var split = new DockPanel { Children = { list.With(l => SetDock(l, Dock.Left)), new ScrollViewer { Content = canvas, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled } } };
        return new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = Ui.Column(8, tools, split) };
    }

    Control Chart(List<Page> rows)
    {
        if (_rows.GroupProperty(View) is not { } by) return Hint("A chart counts items by a status or select property.", "Add a status property", () => AddProperty("Status", PropType.Status));
        var groups = Rows.Groups(by, rows).Where(g => g.Value != "" || g.Rows.Count > 0).ToList();
        double most = Math.Max(1, groups.Max(g => g.Rows.Count));
        var grid = new Grid { ColumnDefinitions = new("Auto,*"), Margin = new(0, 10) };
        for (int i = 0; i < groups.Count; i++)
        {
            var g = groups[i];
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var bar = new Grid { ColumnDefinitions = { new ColumnDefinition(Math.Max(g.Rows.Count, 0.001), GridUnitType.Star), new ColumnDefinition(GridLength.Auto), new ColumnDefinition(most - g.Rows.Count, GridUnitType.Star) }, Height = 24, Margin = new(0, 5) };
            bar.Children.Add(new Border { Background = Palette.Text(g.Color), CornerRadius = new(0, 4, 4, 0), Opacity = 0.85 });
            bar.Children.Add(Ui.Text(g.Rows.Count.ToString(), 13, weight: FontWeight.Medium).With(t => { Grid.SetColumn(t, 1); t.Margin = new(8, 0); }));
            ToolTip.SetTip(bar, $"{g.Name}: {g.Rows.Count} of {rows.Count}");
            var name = Ui.Text(g.Name).With(t => (t.HorizontalAlignment, t.Margin) = (HorizontalAlignment.Right, new(0, 0, 12, 0)));
            Grid.SetRow(name, i);
            Grid.SetRow(bar, i);
            Grid.SetColumn(bar, 1);
            grid.Children.Add(name);
            grid.Children.Add(bar);
        }
        return Wrap(Ui.Column(4, Ui.Text($"Items by {by.Name.ToLower()}", 14, weight: FontWeight.SemiBold), grid).With(c => c.MaxWidth = 760).With(c => c.HorizontalAlignment = HorizontalAlignment.Stretch));
    }
}

static class Flyouts
{
    /// <summary>Number of menus and popups that are open right now.</summary>
    public static int Open;
    /// <summary>A mouse button is down. Replacing the control under it would swallow the click.</summary>
    public static bool Pressed;
}
