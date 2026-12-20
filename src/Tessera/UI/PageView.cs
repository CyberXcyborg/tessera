using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Tessera.Database;
using Tessera.Editor;
using Tessera.Model;
using Tessera.Storage;

namespace Tessera.UI;

/// <summary>A page with cover, title, properties, comments and content.</summary>
public sealed class PageView : DockPanel
{
    readonly IShell _shell;
    readonly StackPanel _head = new();
    readonly StackPanel _props = new() { Spacing = 1, Margin = new(0, 6) };
    readonly StackPanel _comments = new() { Spacing = 8, Margin = new(0, 6) };
    TextBox? _write;
    readonly TextBox _title = new() { AcceptsReturn = false, TextWrapping = TextWrapping.Wrap, PlaceholderText = "Untitled", Classes = { "title" } };
    readonly DispatcherTimer _saveTitle = new() { Interval = TimeSpan.FromMilliseconds(300) };
    readonly bool _peek;
    string _headLook = "", _propLook = "";
    bool _showComments;

    public Page Page { get; }
    public BlockEditor? Editor { get; }
    Workspace Ws => _shell.Workspace;
    bool ReadOnly => Page.Locked || Ws.ReadOnly || Ws.IsTrashed(Page);

    public PageView(IShell shell, Page page, bool peek = false)
    {
        (_shell, Page, _peek) = (shell, page, peek);
        AutomationProperties.SetName(_title, "Page title");
        _title.Text = page.Title;
        _title.TextChanged += (_, _) => { if (_title.Text != Page.Title) { _saveTitle.Stop(); _saveTitle.Start(); } };
        _title.KeyDown += (_, e) => { if (e.Key is Key.Enter or Key.Down && Editor is not null) { e.Handled = true; Editor.FocusStart(); } };
        _title.LostFocus += (_, _) => SaveTitle();
        _saveTitle.Tick += (_, _) => SaveTitle();

        double side = Ui.Narrow ? 18 : peek ? 20 : 54;
        if (Ui.Narrow) _title.FontSize = 28;
        if (page.IsDatabase)
        {
            var top = new StackPanel { Margin = new(side, 0, side, 0), Children = { _head, _title } };
            SetDock(top, Dock.Top);
            Children.Add(top);
            Children.Add(new DatabaseView(shell, page) { Margin = new(side, 6, side, 10) });
        }
        else
        {
            Editor = new BlockEditor(shell, page);
            Editor.LeftTop += () => { _title.Focus(); _title.CaretIndex = _title.Text?.Length ?? 0; };
            var tail = new Border { MinHeight = 220, Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Ibeam) };
            if (Ui.Touch) tail.Tapped += (_, _) => Editor.FocusEnd(); else tail.PointerPressed += (_, _) => Editor.FocusEnd();
            var column = new StackPanel { MaxWidth = page.FullWidth || peek ? double.PositiveInfinity : 780, Margin = new(side, 0), Children = { _head, _title, _props, _comments, Editor.With(e => e.Margin = new(-BlockRow.Gutter, 8, 0, 0)), tail } };
            if (Ui.Touch) Children.Add(new TouchBar(Editor).With(b => SetDock(b, Dock.Bottom)));
            var scroll = new ScrollViewer { Content = new Panel { Children = { column } }, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            // The keyboard, its bar and the list of blocks take their room from the text and would cover the line being written.
            if (Ui.Touch) scroll.SizeChanged += (_, e) => { if (e.NewSize.Height < e.PreviousSize.Height) Dispatcher.UIThread.Post(() => Editor.Focused?.Edit?.ShowCaret()); };
            Children.Add(scroll);
        }
        AttachedToVisualTree += (_, _) => { Ws.Changed += Refresh; Refresh(); };
        DetachedFromVisualTree += (_, _) => { Ws.Changed -= Refresh; SaveTitle(); };
    }

    public void FocusTitle() => Dispatcher.UIThread.Post(() => _title.Focus());

    void SaveTitle()
    {
        _saveTitle.Stop();
        if (ReadOnly || _title.Text == Page.Title) return;
        Page.Title = _title.Text ?? "";
        Ws.Save(Page);
    }

    void Refresh()
    {
        _title.IsReadOnly = ReadOnly;
        if (!_saveTitle.IsEnabled && _title.Text != Page.Title) _title.Text = Page.Title;
        _title.FontFamily = Page.Font switch { "serif" => Ui.Serif, "mono" => Ui.Mono, _ => Ui.Sans };
        var backlinks = Ws.Backlinks(Page);
        var look = $"{Page.Icon}|{Page.Cover}|{Page.Cover is { } c && File.Exists(Ws.FilePath(c))}|{ReadOnly}|{Ws.IsTrashed(Page)}|{string.Join(',', backlinks.Select(b => b.Id + b.Name))}";
        if (look != _headLook) { _headLook = look; Head(backlinks); }
        if (Flyouts.Open > 0) return;
        var comments = Ws.Comments(Page);
        look = (Ws.IsRow(Page) ? Json.Write(Ws.Parent(Page)!.Schema) : "") + Json.Write(Page.Props) + string.Concat(comments) + Page.Updated.Ticks / TimeSpan.TicksPerMinute;
        if (look == _propLook) return;
        _propLook = look;
        Properties();
        Comments(comments);
    }

    void Head(List<Page> backlinks)
    {
        _head.Children.Clear();
        if (Ws.IsTrashed(Page))
            _head.Children.Add(new Border { Background = Palette.Back("coral"), CornerRadius = new(6), Padding = new(12, 6), Margin = new(0, 10, 0, 0), Child = Ui.Spread(Ui.Text("This page is in the trash.", 13, Palette.Text("coral")), Ui.TextButton("Restore", () => { Ws.SetTrashed(Page, false); _shell.Open(Page); }, "undo")) });
        if (Page.Cover is not null)
        {
            Button change = null!;
            change = Ui.TextButton("Change cover", () => CoverPicker.Open(change, _shell, Page), "image", style: "card").With(b => (b.HorizontalAlignment, b.VerticalAlignment, b.Margin, b.IsVisible, b.Padding) = (HorizontalAlignment.Right, VerticalAlignment.Bottom, new(10), !ReadOnly, new(8, 4)));
            _head.Children.Add(new Border { CornerRadius = new(0, 0, 10, 10), ClipToBounds = true, Child = new Panel { Children = { Ui.Cover(Ws, Page.Cover, _peek || Page.IsDatabase ? 110 : 180), change } } });
        }
        Button icon = null!;
        void SetIcon(string? s) { Page.Icon = s; Ws.Save(Page); }
        if (Page.Icon is { Length: > 0 })
        {
            icon = Ui.Button(new TextBlock { Text = Page.Icon, FontSize = 46, FontFamily = Ui.Sans }, () => EmojiPicker.Open(icon, SetIcon, removable: true), "Change symbol");
            (icon.Margin, icon.Padding, icon.HorizontalAlignment, icon.IsEnabled) = (new(-6, Page.Cover is null ? 22 : -30, 0, 0), new(6, 0), HorizontalAlignment.Left, !ReadOnly);
            _head.Children.Add(icon);
        }
        var bar = Ui.Row(2).With(r => r.Margin = new(-6, Page.Icon is null && Page.Cover is null ? 26 : 4, 0, 0));
        if (!ReadOnly)
        {
            if (Page.Icon is null) bar.Children.Add(icon = Ui.TextButton("Add symbol", () => EmojiPicker.Open(icon, SetIcon), "star", Look.Faint));
            Button cover = null!;
            if (Page.Cover is null) bar.Children.Add(cover = Ui.TextButton("Add cover", () => CoverPicker.Open(cover, _shell, Page), "image", Look.Faint));
            if (!Page.IsDatabase) bar.Children.Add(Ui.TextButton("Comment", ShowComments, "comment", Look.Faint));
        }
        if (backlinks.Count > 0)
        {
            Button links = null!;
            bar.Children.Add(links = Ui.TextButton(backlinks.Count == 1 ? "1 page links here" : $"{backlinks.Count} pages link here", () => Ui.Menu(links, [.. backlinks.Select(b => Ui.Item(b.Name, () => _shell.Open(b), b.IsDatabase ? "database" : "page"))]), "relation", Look.Faint));
        }
        if (Page.Locked) bar.Children.Add(Ui.Row(4, Ui.Icon("lock", 14), Ui.Text("Locked", 13, Look.Faint)).With(r => r.Margin = new(8, 0)));
        _head.Children.Add(bar);
    }

    void Properties()
    {
        _props.Children.Clear();
        if (!Ws.IsRow(Page)) return;
        var rows = new Rows(Ws, Ws.Parent(Page)!);
        foreach (var p in rows.Schema.Properties.Where(p => p.Type != PropType.Title))
        {
            Button name = null!;
            name = Ui.Button(Ui.Row(6, Ui.Icon(Icons.For(p.Type), 14), Ui.Text(p.Name, 13, Look.Muted)), () => { if (!ReadOnly) PropertyMenu.Open(name, _shell, rows, p, () => { }); }, p.Name);
            (name.Width, name.HorizontalContentAlignment) = (Ui.Narrow ? 125 : 170, HorizontalAlignment.Left);
            _props.Children.Add(new DockPanel { MinHeight = 32, Children = { name.With(n => SetDock(n, Dock.Left)), Cells.Cell(_shell, rows, Page, p) } });
        }
        Button add = null!;
        add = Ui.TextButton("Add a property", () => PropertyMenu.Add(add, _shell, rows, () => { }), "plus", Look.Faint);
        if (!ReadOnly) _props.Children.Add(add);
        _props.Children.Add(Ui.Separator());
    }

    public void ShowComments()
    {
        _showComments = true;
        Comments(Ws.Comments(Page));
        Dispatcher.UIThread.Post(() => _comments.Children.OfType<TextBox>().FirstOrDefault()?.Focus());
    }

    void Comments(List<Comment> all)
    {
        var open = all.Where(c => !c.Resolved).ToList();
        // The field stays when a comment arrives, with what is being written in it.
        int field = _write is null || Ws.ReadOnly || open.Count == 0 && !_showComments ? -1 : _comments.Children.IndexOf(_write);
        if (field < 0) _comments.Children.Clear(); else _comments.Children.RemoveRange(0, field);
        if (open.Count == 0 && !_showComments) return;
        int at = 0;
        foreach (var c in open)
        {
            var who = c.Author is null ? "You" : Ws.Members.FirstOrDefault(m => m.Id == c.Author)?.Name ?? "Former member";
            bool mine = c.Author == Ws.Me;
            var buttons = Ui.Row(0, Ui.IconButton("check", "Resolve", () => { Ws.SetResolved(c, true); Comments(Ws.Comments(Page)); }, 14), Ui.IconButton("trash", "Delete", () => { Ws.DeleteComment(c); Comments(Ws.Comments(Page)); }, 14).With(b => b.IsVisible = mine));
            buttons.IsVisible = !Ws.ReadOnly;
            _comments.Children.Insert(at++, Ui.Spread(Ui.Row(9, Ui.Avatar(who).With(a => a.VerticalAlignment = VerticalAlignment.Top), Ui.Column(1, Ui.Row(6, Ui.Text(who, 13, weight: FontWeight.SemiBold), Ui.Text(Ui.Ago(c.Created), 11.5, Look.Faint)), Ui.Wrapped(c.Text, 13.5).With(t => t.MaxWidth = 600))), buttons));
        }
        if (field >= 0) return;
        if (!Ws.ReadOnly) _comments.Children.Add(_write = Ui.Input("", "Write a comment and press Enter", enter: t => { if (t.Trim().Length == 0) return; _write!.Text = ""; Ws.AddComment(Page, t.Trim()); ShowComments(); }));
        _comments.Children.Add(Ui.Separator());
    }

    // ---- page menu

    public static void Menu(Control at, IShell shell, Page page, PageView? view, Action refresh)
    {
        var ws = shell.Workspace;
        bool edit = !ws.ReadOnly;
        void Set(Action a) { view?.Editor?.Flush(); a(); ws.Save(page); refresh(); }
        Ui.Menu(at,
            page.IsDatabase ? null : Ui.Sub("Font", "text", [Ui.Item("Standard", () => Set(() => page.Font = null), page.Font is null ? "check" : null), Ui.Item("Serif", () => Set(() => page.Font = "serif"), page.Font == "serif" ? "check" : null), Ui.Item("Typewriter", () => Set(() => page.Font = "mono"), page.Font == "mono" ? "check" : null)]),
            page.IsDatabase ? null : Ui.Item("Small text", () => Set(() => page.SmallText = !page.SmallText), page.SmallText ? "check" : "text"),
            page.IsDatabase ? null : Ui.Item("Full width", () => Set(() => page.FullWidth = !page.FullWidth), page.FullWidth ? "check" : "expand"),
            Ui.Item(page.Locked ? "Unlock page" : "Lock page", edit ? () => Set(() => page.Locked = !page.Locked) : null, "lock"), null,
            Ui.Item("Duplicate", edit ? () => { view?.Editor?.Flush(); shell.Open(ws.Duplicate(page)); } : null, "copy"),
            ws.IsRow(page) ? null : Ui.Item("Move to…", edit ? () => PagePicker.Open(at, shell, p => { if (!ws.Move(page, p?.Id)) shell.Toast("A page cannot be moved into itself"); }, p => p != page && !p.IsDatabase && !ws.IsRow(p), "Top level") : null, "move"),
            Ui.Item("Earlier versions…", page.IsDatabase ? null : () => { view?.Editor?.Flush(); Versions(shell, page, refresh); }, "history"),
            Ui.Sub("Export", "export", [Ui.Item("Markdown and CSV…", () => Export(at, shell, page, false, view)), Ui.Item("HTML…", () => Export(at, shell, page, true, view))]), null,
            Ui.Item("Move to trash", edit ? () => { view?.Editor?.Flush(); ws.SetTrashed(page, true); shell.Toast($"{page.Name} moved to trash", "Undo", () => ws.SetTrashed(page, false)); } : null, "trash", danger: true),
            null,
            new MenuItem { IsEnabled = false, Header = Ui.Text($"Changed {Ui.Ago(page.Updated)}" + (page.Editor is { } id && ws.Members.FirstOrDefault(m => m.Id == id) is { } m ? $" by {m.Name}" : ""), 11.5, Look.Faint) });
    }

    static async void Export(Control at, IShell shell, Page page, bool html, PageView? view)
    {
        view?.Editor?.Flush();
        try { if (await Ui.Export(at, page.Name, dir => Transfer.Export(shell.Workspace, page, dir, html)) is { } where) shell.Toast("Exported to " + where); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { shell.Toast("Export failed: " + e.Message); }
    }

    static void Versions(IShell shell, Page page, Action refresh)
    {
        var all = shell.Workspace.History(page);
        Action close = null!;
        var preview = Ui.Wrapped(all.Count == 0 ? "Earlier versions appear here after you have changed the page for a while. One is kept every ten minutes, up to fifty." : "Choose a version on the left.", 13, Look.Muted);
        var restore = Ui.TextButton("Restore this version", () => { }, "undo", style: "primary").With(b => b.IsVisible = false);
        Model_? chosen = null;
        restore.Click += (_, _) => { if (chosen is { } c) { shell.Workspace.Restore(page, c.Value); close(); refresh(); shell.Toast("Version restored. The previous state is in the list too."); } };
        var list = new StackPanel { Width = Ui.Narrow ? 125 : 170 };
        foreach (var v in all)
            list.Children.Add(Ui.TextButton(v.At.ToLocalTime().ToString("d MMM yyyy, HH:mm"), () =>
            {
                chosen = new(v);
                (preview.Text, preview.Foreground, restore.IsVisible) = (Markdown.Write(Json.Read<List<Block>>(v.Content), id => shell.Workspace.Pages.GetValueOrDefault(id)), Look.Text, !shell.Workspace.ReadOnly);
            }));
        close = shell.Dialog(Ui.Column(12, Ui.Text("Earlier versions", 18, weight: FontWeight.SemiBold), new DockPanel { HorizontalSpacing = 16, Height = 400, Children = { Ui.Scroll(list, 400).With(l => SetDock(l, Dock.Left)), Ui.Scroll(preview, 400) } }, restore), 760);
    }
    sealed record Model_(Storage.Version Value);
}

public static class CoverPicker
{
    public static void Open(Control at, IShell shell, Page page)
    {
        var ws = shell.Workspace;
        Action close = null!;
        void Set(string? cover) { page.Cover = cover; ws.Save(page); close(); }
        var grid = new WrapPanel { ItemSpacing = 8, LineSpacing = 8 };
        foreach (var name in Palette.Gradients.Keys)
            grid.Children.Add(Ui.Button(new Border { Width = 82, Height = 46, CornerRadius = new(6), Background = Palette.Gradient(name) }, () => Set("gradient:" + name), name).With(b => b.Padding = new(2)));
        close = Ui.Popup(at, Ui.Column(8, grid, Ui.Row(6, Ui.TextButton("Choose a picture…", async () =>
        {
            if (TopLevel.GetTopLevel(at)?.StorageProvider is not { } storage) return;
            var files = await storage.OpenFilePickerAsync(new() { FileTypeFilter = [FilePickerFileTypes.ImageAll] });
            if (await Ui.Paths(files) is [var path, ..]) Set(ws.Attach(path));
        }, "image"), Ui.TextButton("Remove", () => Set(null), "trash").With(b => b.IsVisible = page.Cover is not null))), 290);
    }
}
