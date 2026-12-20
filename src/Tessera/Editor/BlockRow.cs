using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tessera.Database;
using Tessera.Model;
using Tessera.UI;

namespace Tessera.Editor;

/// <summary>A column of block rows. Nested blocks are indented rows; columns contain further lists.</summary>
public sealed class BlockList(BlockEditor editor) : StackPanel
{
    public void Show(List<Block> blocks)
    {
        var rows = new List<BlockRow>();
        void Add(List<Block> list, int depth)
        {
            int number = 0;
            foreach (var b in list)
            {
                number = b.Type == BlockType.Number ? number + 1 : 0;
                var row = editor.Row(b);
                row.Place(depth, number);
                rows.Add(row);
                if (b.Type == BlockType.Columns) row.ShowColumns();
                else if (!(b.Type == BlockType.Toggle && b.Collapsed)) Add(b.Children, depth + 1);
            }
        }
        Add(blocks, 0);
        // Only rows that really moved are touched, so that the caret stays where it is.
        for (int i = 0; i < rows.Count; i++)
        {
            if (i < Children.Count && Children[i] == rows[i]) continue;
            if (i < Children.Count && !rows.Contains(Children[i])) { Children.RemoveAt(i--); continue; }
            (rows[i].Parent as Panel)?.Children.Remove(rows[i]);
            Children.Insert(Math.Min(i, Children.Count), rows[i]);
        }
        while (Children.Count > rows.Count) Children.RemoveAt(Children.Count - 1);
    }
}

/// <summary>One block on screen, with its handle, marker and content.</summary>
public sealed class BlockRow : Border
{
    public const double IndentWidth = 26;
    /// <summary>Room for the handle on the left. Phones have none; the bar above the keyboard does the same there.</summary>
    public static double Gutter => Ui.Touch ? 0 : 46;
    readonly BlockEditor _editor;
    readonly Border _back = new() { CornerRadius = new(4) };
    readonly Border _tint = new() { CornerRadius = new(4), IsHitTestVisible = false };
    readonly StackPanel _handle;
    readonly Border _markerHost = new() { VerticalAlignment = VerticalAlignment.Top };
    int _depth = -1, _number;

    public Block Block { get; private set; }
    /// <summary>The main text; null for pictures, dividers and the like.</summary>
    public RichEdit? Edit { get; private set; }

    public BlockRow(BlockEditor editor, Block block)
    {
        (_editor, Block) = (editor, block);
        Background = Brushes.Transparent;
        _handle = MakeHandle();
        var line = new DockPanel();
        DockPanel.SetDock(_markerHost, Dock.Left);
        line.Children.Add(_markerHost);
        line.Children.Add(Content());
        _back.Child = line;
        var grid = new Grid { ColumnDefinitions = new($"{Gutter},*") };
        if (!Ui.Touch) grid.Children.Add(_handle);
        grid.Children.Add(_back.With(b => Grid.SetColumn(b, 1)));
        grid.Children.Add(_tint.With(b => Grid.SetColumn(b, 1)));
        Child = grid;
        Update();
    }

    // ---- handle

    StackPanel MakeHandle()
    {
        var add = Ui.IconButton("plus", "Add a block below", () => _editor.InsertBelow(Block), 14).With(b => (b.Padding, b.Focusable) = (new(3), false));
        var grip = new Border { Child = Ui.Icon("grip", 14), Padding = new(3), CornerRadius = new(4), Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Hand) };
        AutomationProperties.SetName(grip, "Move or change this block");
        ToolTip.SetTip(grip, "Drag to move, click for the menu");
        Point? pressed = null;
        bool dragging = false;
        List<Block> moving = [];
        BlockEditor.Drop? drop = null;
        grip.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            (pressed, dragging) = (e.GetPosition(_editor), false);
            moving = _editor.Selected.Contains(Block.Id) ? _editor.SelectedBlocks : [Block];
            e.Pointer.Capture(grip);
        };
        grip.PointerMoved += (_, e) =>
        {
            if (pressed is not { } from || _editor.ReadOnly) return;
            var p = e.GetPosition(_editor);
            if (!dragging && Math.Abs(p.X - from.X) + Math.Abs(p.Y - from.Y) < 6) return;
            dragging = true;
            Opacity = 0.5;
            drop = _editor.FindDrop(p, [.. moving]);
            _editor.ShowDrop(drop);
            if (_editor.FindAncestorOfType<ScrollViewer>() is { } scroll)
            {
                double y = e.GetPosition(scroll).Y;
                if (y < 40) scroll.Offset -= new Vector(0, 14); else if (y > scroll.Bounds.Height - 40) scroll.Offset += new Vector(0, 14);
            }
        };
        grip.PointerReleased += (_, e) =>
        {
            e.Pointer.Capture(null);
            bool wasDragging = dragging;
            (pressed, dragging, Opacity) = (null, false, 1);
            _editor.ShowDrop(null);
            if (wasDragging) { if (drop is not null) _editor.MoveTo(moving, drop); }
            else { if (!_editor.Selected.Contains(Block.Id)) _editor.SelectBlocks([Block]); BlockMenu.Open(_editor, grip); }
        };
        return new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new(0, 0, 4, 0), Opacity = 0, Children = { add, grip } };
    }

    protected override void OnPointerEntered(PointerEventArgs e) { base.OnPointerEntered(e); if (!_editor.ReadOnly && Block.Type != BlockType.Columns) _handle.Opacity = 1; }
    protected override void OnPointerExited(PointerEventArgs e) { base.OnPointerExited(e); _handle.Opacity = 0; }

    // ---- appearance

    double Scale => _editor.Page.SmallText ? 0.88 : 1;
    FontFamily Font => _editor.Page.Font switch { "serif" => Ui.Serif, "mono" => Ui.Mono, _ => Ui.Sans };
    static double Size(BlockType t) => t switch { BlockType.Heading1 => 27, BlockType.Heading2 => 21.5, BlockType.Heading3 => 17.5, _ => 15 };

    RichEdit Text(string hint, bool always = false)
    {
        var e = new RichEdit
        {
            Font = Font, Size = Size(Block.Type) * Scale, Weight = Block.IsHeading ? FontWeight.SemiBold : FontWeight.Normal, LineHeight = Block.IsHeading ? 1.3 : 1.55,
            Placeholder = hint, PlaceholderAlways = always,
        };
        e.SetDoc(Block.Text);
        return e;
    }

    Control Content()
    {
        switch (Block.Type)
        {
            case BlockType.Divider: return new Border { Height = 1, Background = Look.Line, Margin = new(0, 11) };
            case BlockType.Code: return Code();
            case BlockType.Image: return Picture();
            case BlockType.File: return Attachment();
            case BlockType.Bookmark: return Bookmark();
            case BlockType.Contents: return Contents();
            case BlockType.Page: return PageLink();
            case BlockType.Database: return Database();
            case BlockType.Table: return Table();
            case BlockType.Columns: return _columns;
            case BlockType.Column: return new Border();
        }
        Edit = Text(Block.Type switch
        {
            BlockType.Text => Ui.Touch ? "Write something, or tap +" : "Write something, or press / for blocks", BlockType.Heading1 => "Large heading", BlockType.Heading2 => "Medium heading", BlockType.Heading3 => "Small heading",
            BlockType.Todo => "To-do", BlockType.Quote => "Quote", BlockType.Callout => "Note", BlockType.Toggle => "Toggle", _ => "List",
        }, always: Block.IsHeading);
        _editor.Attach(this, Edit);
        Edit.Margin = new(0, Block.IsHeading ? 5 : 3);
        return Edit;
    }

    public void Place(int depth, int number)
    {
        if ((_depth, _number) == (depth, number)) return;
        (_depth, _number) = (depth, number);
        _back.Margin = new(depth * IndentWidth, 0, 0, 0);
        _tint.Margin = _back.Margin;
        Update();
    }

    /// <summary>Redraws marker and colours after the block's state changed.</summary>
    public void Update()
    {
        double top = Block.Type switch { BlockType.Heading1 => 22, BlockType.Heading2 => 16, BlockType.Heading3 => 10, BlockType.Callout or BlockType.Code or BlockType.Table or BlockType.Image or BlockType.Database => 5, _ => 0 };
        Margin = new(0, top, 0, Block.Type is BlockType.Callout or BlockType.Code or BlockType.Table or BlockType.Image or BlockType.Database ? 5 : 0);
        _handle.Margin = new(0, Block.Type switch { BlockType.Heading1 => 11, BlockType.Heading2 => 7, BlockType.Heading3 => 5, BlockType.Callout or BlockType.Code => 12, _ => 4 }, 4, 0);
        bool callout = Block.Type == BlockType.Callout;
        _back.Background = Block.Color is { } c ? Palette.Back(c) : callout ? Look.Sunken : null;
        _back.Padding = callout ? new(14, 10) : Block.Color is not null ? new(6, 0) : default;
        _back.CornerRadius = new(callout ? 8 : 4);
        _back.BorderBrush = Block.Type == BlockType.Quote ? Look.Accent : null;
        _back.BorderThickness = Block.Type == BlockType.Quote ? new(3, 0, 0, 0) : default;
        if (Edit is { } e && Block.Type == BlockType.Todo)
        {
            (e.Struck, e.Color) = (Block.Checked, Block.Checked ? Look.Faint : Look.Text);
            e.Refresh();
        }
        _markerHost.Child = Marker();
    }

    Control? Marker()
    {
        double line = Math.Round(15 * Scale * 1.55);
        Control Centered(Control c) => new Border { Width = 26, Height = line, Margin = new(0, 3, 0, 0), Child = c };
        switch (Block.Type)
        {
            case BlockType.Bullet:
                double s = _depth % 3 == 2 ? 5 : 6;
                return Centered(new Border { Width = s, Height = s, CornerRadius = new(_depth % 3 == 2 ? 1 : 3), Background = _depth % 3 == 1 ? null : Look.Text, BorderBrush = Look.Text, BorderThickness = new(1.2), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            case BlockType.Number:
                string n = _depth % 3 == 1 ? Letters(_number) : _number.ToString();
                return Centered(Ui.Text(n + ".", 15 * Scale).With(t => (t.HorizontalAlignment, t.FontFamily, t.TextTrimming) = (HorizontalAlignment.Right, Font, TextTrimming.None))).With(c => (c.MinWidth, c.Width, ((Border)c).Padding) = (26, double.NaN, new(0, 0, 6, 0)));
            case BlockType.Todo:
                var box = new CheckBox { Classes = { "small" }, IsChecked = Block.Checked, IsEnabled = !_editor.ReadOnly, VerticalAlignment = VerticalAlignment.Center };
                AutomationProperties.SetName(box, "Done");
                box.IsCheckedChanged += (_, _) => { if (box.IsChecked != Block.Checked) { _editor.Change(() => Block.Checked = box.IsChecked == true); Update(); } };
                return Centered(box);
            case BlockType.Toggle:
                return Centered(Ui.IconButton(Block.Collapsed ? "right" : "down", Block.Collapsed ? "Open" : "Close", () =>
                {
                    if (_editor.ReadOnly) { Block.Collapsed = !Block.Collapsed; _editor.Refresh(); } else _editor.Change(() => Block.Collapsed = !Block.Collapsed);
                    Update();
                }, 14, Look.Text).With(b => (b.Padding, b.VerticalAlignment, b.HorizontalAlignment) = (new(3), VerticalAlignment.Center, HorizontalAlignment.Center)));
            case BlockType.Callout:
                Button icon = null!;
                icon = Ui.Button(new TextBlock { Text = Block.Extra ?? "💡", FontSize = 18, FontFamily = Ui.Sans }, () => EmojiPicker.Open(icon, pick => { _editor.Change(() => Block.Extra = pick ?? "💡"); Update(); }), "Change symbol");
                icon.Padding = new(3, 1);
                icon.IsEnabled = !_editor.ReadOnly;
                return icon.With(b => b.Margin = new(0, 0, 8, 0));
            case BlockType.Quote: return new Border { Width = 12 };
            default: return null;
        }
    }

    static string Letters(int n) { string s = ""; for (; n > 0; n = (n - 1) / 26) s = (char)('a' + (n - 1) % 26) + s; return s; }

    public void SetSelected(bool on) => _tint.Background = on ? Look.Selection : null;

    /// <summary>Uses a new block object in which at most the text is different.</summary>
    public void Rebind(Block b)
    {
        Block = b;
        if (Edit is null) _editor.Forget(this); else Edit.SetDoc(b.Text);
    }

    public void Highlight(string? text)
    {
        foreach (var e in this.GetVisualDescendants().OfType<RichEdit>()) if (e.Find != text) { e.Find = text; e.Refresh(); }
    }

    public void FilesArrived() { if (_missing) _editor.Rebuild(Block); }
    bool _missing;

    // ---- block kinds

    Control Code()
    {
        Edit = new RichEdit { Font = Ui.Mono, Size = 13.5 * Scale, LineHeight = 1.5, Plain = true, Placeholder = "Code", PlaceholderAlways = true, Colorize = t => Highlighter.Colors(t, Block.Extra) };
        Edit.SetDoc(Block.Text);
        _editor.Attach(this, Edit);
        var language = Ui.Choice(Highlighter.Languages.Select(l => (l, l)), Block.Extra ?? "plain", l => { _editor.Change(() => Block.Extra = l == "plain" ? null : l); Edit.Refresh(); });
        language.Classes.Add("quiet");
        language.IsEnabled = !_editor.ReadOnly;
        AutomationProperties.SetName(language, "Language");
        var copy = Ui.IconButton("copy", "Copy code", () => { Edit.Focus(); if (TopLevel.GetTopLevel(this)?.Clipboard is { } c) _ = Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(c, Block.Text.Text); _editor.Shell.Toast("Code copied"); }, 14);
        var bar = Ui.Row(2, language, copy).With(r => r.HorizontalAlignment = HorizontalAlignment.Right);
        return new Border { Background = Look.CodeBack, CornerRadius = new(8), Padding = new(16, 6, 8, 14), Child = Ui.Column(0, bar, Edit.With(e => e.Margin = new(0, 0, 8, 0))) };
    }

    RichEdit Caption(string hint)
    {
        var e = new RichEdit { Size = 13 * Scale, Color = Look.Muted, Placeholder = hint, PlaceholderAlways = false, Margin = new(0, 4) };
        e.SetDoc(Block.Text);
        _editor.Attach(this, e);
        return e;
    }

    Control Picture()
    {
        var path = Block.Ref is { } r ? _editor.Ws.FilePath(r) : "";
        if (Ui.Picture(path) is not { } bitmap)
        {
            _missing = true;
            return new Border { Background = Look.Sunken, CornerRadius = new(8), Padding = new(14), Child = Ui.Row(8, Ui.Icon("image"), Ui.Text(File.Exists(path) ? "This picture cannot be shown" : "The picture has not arrived yet", 13, Look.Muted)) };
        }
        var image = new Image { Source = bitmap, Stretch = Stretch.Uniform };
        var frame = new Border { Child = image, CornerRadius = new(6), ClipToBounds = true, HorizontalAlignment = HorizontalAlignment.Left, MaxWidth = Block.Width > 0 ? Block.Width : bitmap.Size.Width };
        var grip = new Border { Width = 8, CornerRadius = new(4), Background = Look.Accent, Opacity = 0, Margin = new(-12, 20, 0, 20), Cursor = new Cursor(StandardCursorType.SizeWestEast), HorizontalAlignment = HorizontalAlignment.Left };
        ToolTip.SetTip(grip, "Drag to resize");
        double? from = null;
        double width = 0;
        grip.PointerPressed += (_, e) => { (from, width) = (e.GetPosition(this).X, frame.Bounds.Width); e.Pointer.Capture(grip); e.Handled = true; };
        grip.PointerMoved += (_, e) => { if (from is { } x) frame.MaxWidth = Math.Max(80, width + e.GetPosition(this).X - x); };
        grip.PointerReleased += (_, e) => { if (from is not null) { e.Pointer.Capture(null); from = null; double w = frame.MaxWidth; _editor.Change(() => Block.Width = Math.Round(w)); } };
        var dock = new DockPanel { LastChildFill = false, Children = { frame, grip } };
        if (!_editor.ReadOnly && !Ui.Touch) { dock.PointerEntered += (_, _) => grip.Opacity = 0.8; dock.PointerExited += (_, _) => grip.Opacity = 0; }
        return Ui.Column(0, dock, Caption("Caption"));
    }

    Control Card(Control content, string name, Action open) => Ui.Button(content, open, name, "cardlike").With(b => (b.HorizontalAlignment, b.HorizontalContentAlignment, b.Margin) = (HorizontalAlignment.Stretch, HorizontalAlignment.Stretch, new(0, 3)));

    Control Attachment()
    {
        var path = _editor.Ws.FilePath(Block.Ref ?? "");
        _missing = !File.Exists(path);
        long size = _missing ? 0 : new FileInfo(path).Length;
        string label = size == 0 ? "" : size < 1 << 20 ? $"{Math.Max(1, size >> 10)} KB" : $"{size / 1048576.0:0.0} MB";
        return Card(Ui.Spread(Ui.Row(8, Ui.Icon("file"), Ui.Text(Block.Text.Text)), Ui.Text(label, 12, Look.Faint)), "Save a copy of " + Block.Text.Text, async () =>
        {
            // Attachments may come from other people, so they are saved where the user chooses instead of being started.
            if (!File.Exists(path) || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) { _editor.Shell.Toast("The file has not arrived yet"); return; }
            if (await storage.SaveFilePickerAsync(new() { SuggestedFileName = Block.Text.Text, Title = "Save a copy" }) is not { } target) return;
            await using var from = File.OpenRead(path);
            await using var to = await target.OpenWriteAsync();
            await from.CopyToAsync(to);
        });
    }

    Control Bookmark()
    {
        if (Block.Ref is { Length: > 0 } url)
            return Card(Ui.Column(2, Ui.Row(8, Ui.Icon("link"), Ui.Text(Block.Text.Length > 0 ? Block.Text.Text : url, 14, weight: FontWeight.Medium)), Ui.Text(url, 12, Look.Faint).With(t => t.Margin = new(24, 0, 0, 0))), url, () => Ui.OpenLink(this, url));
        var input = Ui.Input("", "Paste a web address and press Enter", enter: t => { if (t.Trim().Length > 0) { _editor.Change(() => Block.Ref = t.Trim()); _editor.Rebuild(Block); } });
        Dispatcher.UIThread.Post(() => input.Focus());
        return input;
    }

    Control Contents()
    {
        var list = new StackPanel { Margin = new(0, 3) };
        void Fill()
        {
            list.Children.Clear();
            foreach (var h in Block.Walk(_editor.Blocks).Where(b => b.IsHeading && b.Text.Length > 0))
                list.Children.Add(Ui.TextButton(h.Text.Text, () => { _editor.Row(h).BringIntoView(); _editor.FocusBlock(h); }, color: Look.Muted).With(b => b.Margin = new((h.Type - BlockType.Heading1) * 18, 0, 0, 0)));
            if (list.Children.Count == 0) list.Children.Add(Ui.Text("Headings on this page will be listed here", 13, Look.Faint));
        }
        AttachedToVisualTree += (_, _) => { Fill(); _editor.Ws.Changed += Fill; };
        DetachedFromVisualTree += (_, _) => _editor.Ws.Changed -= Fill;
        return list;
    }

    Page? Linked => _editor.Ws.Pages.GetValueOrDefault(Block.Ref ?? "");

    Control PageLink()
    {
        if (Linked is not { } p) return Ui.Text("This page was deleted", 14, Look.Faint).With(t => t.Margin = new(4));
        bool trashed = _editor.Ws.IsTrashed(p);
        return Ui.Button(Ui.Row(6, Ui.PageIcon(p, 18), Ui.Text(p.Name, 15 * Scale, trashed ? Look.Faint : Look.Text, FontWeight.Medium), Ui.Text(trashed ? "in trash" : "", 12, Look.Faint)), () => _editor.Shell.Open(p), p.Name)
            .With(b => (b.HorizontalAlignment, b.Padding) = (HorizontalAlignment.Left, new(4, 3)));
    }

    Control Database() => Linked is { IsDatabase: true } p && !_editor.Ws.IsTrashed(p) ? new DatabaseView(_editor.Shell, p, inline: true) : Ui.Text("This database was deleted", 14, Look.Faint).With(t => t.Margin = new(4));

    Control Table()
    {
        var cells = Block.Cells ??= [[new RichText(), new RichText()], [new RichText(), new RichText()]];
        int rows = cells.Count, cols = cells[0].Count;
        var grid = new Grid();
        for (int c = 0; c < cols; c++) grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star) { MinWidth = 60 });
        for (int r = 0; r < rows; r++) grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        var edits = new RichEdit[rows, cols];
        void Again(Action change, int fr = -1, int fc = 0)
        {
            _editor.Change(change);
            _editor.Rebuild(Block);
            if (fr >= 0) Dispatcher.UIThread.Post(() => (_editor.Row(Block).GetVisualDescendants().OfType<RichEdit>().ElementAtOrDefault(fr * Block.Cells![0].Count + fc))?.Focus());
        }
        for (int r = 0; r < rows; r++)
            for (int c = 0; c < cols; c++)
            {
                int row = r, col = c;
                bool head = Block.Checked && r == 0;
                var e = edits[r, c] = new RichEdit { Size = 14 * Scale, Font = Font, Weight = head ? FontWeight.SemiBold : FontWeight.Normal, MinHeight = 22 };
                e.SetDoc(cells[r][c]);
                _editor.Attach(this, e);
                var general = e.Intercept;
                e.Intercept = (edit, k) =>
                {
                    if (general?.Invoke(edit, k) == true) return true;
                    bool Go(int rr, int cc) { if (rr < 0 || rr >= rows) return false; edits[rr, cc].Focus(); edits[rr, cc].SelectAll(); return true; }
                    if (k.Is(Key.Tab)) { if (!Go(col + 1 < cols ? row : row + 1, (col + 1) % cols) && !_editor.ReadOnly) Again(() => cells.Add([.. Enumerable.Range(0, cols).Select(_ => new RichText())]), rows, 0); return true; }
                    if (k.Is(Key.Tab, KeyModifiers.Shift)) return Go(col > 0 ? row : row - 1, col > 0 ? col - 1 : cols - 1) || true;
                    if (k.Is(Key.Enter)) { if (!Go(row + 1, col)) _editor.AddAfter(Block, new Block()); return true; }
                    if (k.Is(Key.Up) && !edit.MoveLine(-1, false)) return Go(row - 1, col) || true;
                    if (k.Is(Key.Down) && !edit.MoveLine(1, false)) return Go(row + 1, col) || true;
                    return false;
                };
                var cell = new Border { BorderBrush = Look.Line, BorderThickness = new(c == 0 ? 1 : 0, r == 0 ? 1 : 0, 1, 1), Padding = new(9, 6), Background = head ? Look.Sunken : Brushes.Transparent, Child = e };
                if (!Ui.Touch) cell.PointerPressed += (_, _) => Dispatcher.UIThread.Post(() => { if (!e.IsFocused) e.Focus(); });
                Grid.SetRow(cell, r);
                Grid.SetColumn(cell, c);
                grid.Children.Add(cell);
            }
        if (_editor.ReadOnly) return grid;
        Button menu = null!;
        menu = Ui.IconButton("dots", "Table options", () =>
        {
            int r = _lastCell.Row < rows ? _lastCell.Row : rows - 1, c = _lastCell.Col < cols ? _lastCell.Col : cols - 1;
            Ui.Menu(menu,
                Ui.Item(Block.Checked ? "Plain first row" : "First row is a header", () => Again(() => Block.Checked = !Block.Checked)), null,
                Ui.Item("Row below", () => Again(() => cells.Insert(r + 1, [.. Enumerable.Range(0, cols).Select(_ => new RichText())]), r + 1), "plus"),
                Ui.Item("Column to the right", () => Again(() => cells.ForEach(x => x.Insert(c + 1, new RichText()))), "plus"), null,
                Ui.Item($"Delete row {r + 1}", rows > 1 ? () => Again(() => cells.RemoveAt(r)) : null, "trash"),
                Ui.Item($"Delete column {c + 1}", cols > 1 ? () => Again(() => cells.ForEach(x => x.RemoveAt(c))) : null, "trash"));
        }, 14);
        for (int r = 0; r < rows; r++) for (int c = 0; c < cols; c++) { var here = (r, c); edits[r, c].GotFocus += (_, _) => _lastCell = here; }
        return new DockPanel { Children = { menu.With(m => { DockPanel.SetDock(m, Dock.Right); m.VerticalAlignment = VerticalAlignment.Top; }), grid } };
    }
    (int Row, int Col) _lastCell = (int.MaxValue, int.MaxValue);

    // ---- columns

    readonly Grid _columns = new();
    readonly Dictionary<string, BlockList> _lists = [];

    public void ShowColumns()
    {
        var cols = Block.Children;
        var lists = cols.Select(c => _lists.TryGetValue(c.Id, out var l) ? l : _lists[c.Id] = new BlockList(_editor)).ToList();
        if (!_columns.Children.OfType<BlockList>().SequenceEqual(lists))
        {
            _columns.Children.Clear();
            _columns.ColumnDefinitions.Clear();
            _columns.RowDefinitions.Clear();
            for (int i = 0; i < cols.Count; i++)
            {
                // Narrow screens show columns below each other.
                if (Ui.Narrow) { _columns.RowDefinitions.Add(new(GridLength.Auto)); _columns.Children.Add(lists[i].With(l => Grid.SetRow(l, i))); continue; }
                _columns.ColumnDefinitions.Add(new ColumnDefinition(cols[i].Width > 0 ? cols[i].Width : 1, GridUnitType.Star) { MinWidth = 90 });
                // The left gutter of a column is free for its block handles; the first one uses the page's own.
                _columns.Children.Add(lists[i].With(l => { Grid.SetColumn(l, i); l.Margin = new(i == 0 ? -Gutter : -12, 0, 10, 0); }));
                if (i == cols.Count - 1) break;
                var split = new GridSplitter { Width = 8, HorizontalAlignment = HorizontalAlignment.Right, Background = Brushes.Transparent, IsEnabled = !_editor.ReadOnly, Margin = new(0, 0, -2, 0) };
                split.DragCompleted += (_, _) => _editor.Change(() => { for (int k = 0; k < cols.Count; k++) cols[k].Width = Math.Round(_columns.ColumnDefinitions[k].ActualWidth); });
                Grid.SetColumn(split, i);
                _columns.Children.Add(split);
            }
        }
        for (int i = 0; i < cols.Count; i++) lists[i].Show(cols[i].Children);
    }
}
