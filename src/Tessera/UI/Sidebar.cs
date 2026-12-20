using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Tessera.Model;
using Tessera.Storage;

namespace Tessera.UI;

public sealed class Sidebar : DockPanel
{
    readonly MainView _main;
    readonly StackPanel _tree = new() { Margin = new(8, 0, 8, 12) };
    readonly Button _place, _status;
    readonly HashSet<string> _open;
    readonly DispatcherTimer _later = new() { Interval = TimeSpan.FromMilliseconds(50) };
    Workspace Ws => _main.Workspace;

    public Sidebar(MainView main)
    {
        _main = main;
        Background = Look.Side;
        _open = [.. (Ws["open"] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)];
        _place = Ui.Button(new Border(), () => _main.PlacesMenu(_place!), "Switch workspace", "side");
        _status = Ui.Button(new Border(), () => _main.ShowSettings("Team"), "Synchronisation", "side");
        (_place.HorizontalAlignment, _place.HorizontalContentAlignment) = (HorizontalAlignment.Stretch, HorizontalAlignment.Stretch);

        var top = new StackPanel { Margin = new(8, OperatingSystem.IsMacOS() && !Ui.Touch ? 40 : 10, 8, 8), Spacing = 1 };
        top.Children.Add(_place);
        top.Children.Add(new Border { Height = 6 });
        top.Children.Add(Line("search", "Find", main.QuickFind, "Cmd+K"));
        top.Children.Add(Line("home", "Home", () => main.Go(MainView.Home)));
        if (!Ws.ReadOnly) top.Children.Add(Line("plus", "New page", () => main.NewPage(null), "Cmd+N"));
        SetDock(top, Dock.Top);
        Children.Add(top);

        var bottom = new StackPanel { Margin = new(8, 6, 8, 8), Spacing = 1 };
        if (!Ws.ReadOnly) bottom.Children.Add(Line("template", "Templates", () => main.ShowTemplates()));
        if (!Ws.ReadOnly) bottom.Children.Add(Line("import", "Import", main.ImportMenu));
        bottom.Children.Add(Line("trash", "Trash", main.ShowTrash).With(t =>
        {
            var zone = new DropZone { Child = t, CornerRadius = new(5), Over = (o, _) => o is Page && !Ws.ReadOnly, Dropped = (o, _) => main.Trash((Page)o) };
            t.Tag = zone;
        }).Tag as Control ?? new Border());
        bottom.Children.Add(Line("settings", "Settings", () => main.ShowSettings(), "Cmd+,"));
        bottom.Children.Add(_status);
        SetDock(bottom, Dock.Bottom);
        Children.Add(bottom);
        var pages = new StackPanel { Children = { _tree } };
        Children.Add(new ScrollViewer { Content = pages, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        // On a phone held sideways the pages would have no room, so there the lines below scroll with them.
        SizeChanged += (_, e) =>
        {
            bool low = e.NewSize.Height < 480;
            if (low == pages.Children.Contains(bottom)) return;
            (low ? this : (Panel)pages).Children.Remove(bottom);
            if (low) pages.Children.Add(bottom); else Children.Insert(1, bottom);
        };

        _later.Tick += (_, _) => { if (Database.Flyouts.Pressed) return; _later.Stop(); Draw(); };
        AttachedToVisualTree += (_, _) => { Ws.Changed += Later; Draw(); };
        DetachedFromVisualTree += (_, _) => Ws.Changed -= Later;
    }

    void Later() { if (!_later.IsEnabled) _later.Start(); }

    static Button Line(string icon, string text, Action run, string? keys = null)
    {
        var b = Ui.Button(Ui.Spread(Ui.Row(9, Ui.Icon(icon, 16, Look.SideMuted), Ui.Text(text, 13, Look.SideText)), Ui.Text(keys is null || Ui.Touch ? "" : Keys.Label(keys), 11, Look.SideMuted)), run, text, "side");
        (b.HorizontalAlignment, b.HorizontalContentAlignment) = (HorizontalAlignment.Stretch, HorizontalAlignment.Stretch);
        ToolTip.SetTip(b, null);
        if (Ui.Touch) b.Padding = new(8, 9);
        return b;
    }

    public void Draw()
    {
        var sync = _main.Sync;
        _place.Content = Ui.Spread(Ui.Row(9, new Image { Source = App.Logo, Width = 24, Height = 24 }, Ui.Text(_main.Place.Name, 14, Look.SideText, FontWeight.SemiBold)), Ui.Icon("down", 13, Look.SideMuted));
        _status.IsVisible = sync is not null;
        if (sync is not null)
        {
            _status.Content = Ui.Row(9, Ui.Icon("cloud", 16, sync.Online ? Look.SideMuted : Palette.Back("amber")), Ui.Text(sync.Status, 12, Look.SideMuted).With(t => t.MaxWidth = 190));
            ToolTip.SetTip(_status, sync.Status);
        }
        _tree.Children.Clear();
        void Title(string text) => _tree.Children.Add(Ui.Text(text, 11.5, Look.SideMuted).With(t => t.Margin = new(8, 12, 0, 4)));
        var favorites = Ws.Pages.Values.Where(p => p.Favorite && !Ws.IsTrashed(p)).OrderBy(p => p.Name).ToList();
        if (favorites.Count > 0) { Title("Favourites"); favorites.ForEach(p => _tree.Children.Add(Item(p, 0, false))); }
        Title("Pages");
        void Add(string? parent, int depth)
        {
            foreach (var p in Ws.Children(parent))
            {
                _tree.Children.Add(Item(p, depth, true));
                if (_open.Contains(p.Id) && !p.IsDatabase && depth < 30) Add(p.Id, depth + 1);
            }
        }
        Add(null, 0);
        if (!Ws.ReadOnly)
        {
            var end = new DropZone { MinHeight = 30, Background = Brushes.Transparent };
            end.Over = (o, _) => { end.BorderBrush = Palette.Back("teal"); end.BorderThickness = new(0, 2, 0, 0); return o is Page p && !Ws.IsRow(p); };
            end.Left = () => end.BorderThickness = default;
            end.Dropped = (o, _) => Ws.Move((Page)o, null);
            _tree.Children.Add(end);
        }
    }

    Control Item(Page p, int depth, bool inTree)
    {
        bool hasChildren = !p.IsDatabase && Ws.Children(p.Id).Any(), open = _open.Contains(p.Id);
        var arrow = Ui.IconButton(open ? "down" : "right", open ? "Close" : "Open", () =>
        {
            if (!_open.Remove(p.Id)) _open.Add(p.Id);
            Ws["open"] = string.Join(',', _open.Where(Ws.Pages.ContainsKey));
            Draw();
        }, 11, Look.SideMuted, "side").With(b => (b.Padding, b.Width, b.Opacity, b.IsHitTestVisible, b.IsTabStop) = (new(3), 20, hasChildren && inTree ? 1 : 0, hasChildren && inTree, hasChildren && inTree));
        Button name = null!, more = null!, add = null!;
        name = Ui.Button(Ui.Row(6, Ui.PageIcon(p, 15, Look.SideMuted), Ui.Text(p.Name, 13, Look.SideText)), () => _main.Open(p), p.Name, "side");
        (name.HorizontalAlignment, name.HorizontalContentAlignment, name.Padding) = (HorizontalAlignment.Stretch, HorizontalAlignment.Left, new(4, Ui.Touch ? 9 : 5));
        ToolTip.SetTip(name, null);
        more = Ui.IconButton("dots", "Page options", () => ItemMenu(more, p), 14, Look.SideMuted, "side").With(b => (b.Opacity, b.Padding) = (Ui.Touch ? 1 : 0, new(Ui.Touch ? 8 : 3)));
        add = Ui.IconButton("plus", p.IsDatabase ? "New item" : "New page inside", () => { _open.Add(p.Id); _main.NewPage(p); }, 13, Look.SideMuted, "side").With(b => (b.Opacity, b.Padding, b.IsVisible) = (Ui.Touch ? 1 : 0, new(Ui.Touch ? 8 : 3), !Ws.ReadOnly));
        var line = new DockPanel { Margin = new(depth * 13, 0, 0, 0), Children = { arrow.With(a => SetDock(a, Dock.Left)), add.With(a => SetDock(a, Dock.Right)), more.With(a => SetDock(a, Dock.Right)), name } };
        var zone = new DropZone { Child = line, CornerRadius = new(5), Background = p.Id == _main.Current ? Look.SideActive : Brushes.Transparent, BorderThickness = new(0, 2) };
        void Hover(double o) { if (!Ui.Touch) more.Opacity = add.Opacity = o; }
        zone.PointerEntered += (_, _) => Hover(1);
        zone.PointerExited += (_, _) => Hover(0);
        foreach (var b in new[] { more, add }) { b.GotFocus += (_, _) => Hover(1); b.LostFocus += (_, _) => Hover(0); }
        zone.ContextRequested += (_, e) => { e.Handled = true; ItemMenu(more, p); };
        if (Ws.ReadOnly) return zone;
        Drag.Enable(name, p, p.Name, _main);
        // The upper edge drops before the page, the rest drops into it.
        bool Before(Point at) => inTree && at.Y < zone.Bounds.Height * 0.35;
        void Reset() => (zone.BorderBrush, zone.Background) = (null, p.Id == _main.Current ? Look.SideActive : Brushes.Transparent);
        zone.Over = (o, at) =>
        {
            if (o is not Page q || q == p || Ws.IsRow(q) || Ws.Path_(p).Contains(q) || (p.IsDatabase && !Before(at))) { Reset(); return false; }
            zone.BorderBrush = Before(at) ? new LinearGradientBrush { StartPoint = new(0, 0, RelativeUnit.Relative), EndPoint = new(0, 1, RelativeUnit.Relative), GradientStops = { new(Color.Parse("#3DB8AF"), 0.1), new(Colors.Transparent, 0.12) } } : null;
            zone.Background = Before(at) ? Brushes.Transparent : Look.SideHover;
            return true;
        };
        zone.Left = Reset;
        zone.Dropped = (o, at) => { if (Before(at)) Ws.Move((Page)o, p.ParentId, p); else { Ws.Move((Page)o, p.Id); _open.Add(p.Id); Draw(); } };
        return zone;
    }

    void ItemMenu(Control at, Page p) => Ui.Menu(at,
        Ui.Item("Open in new tab", () => _main.Open(p, true), "page"),
        Ui.Item(p.Favorite ? "Remove from favourites" : "Add to favourites", Ws.ReadOnly ? null : () => { p.Favorite = !p.Favorite; Ws.Save(p, false); }, p.Favorite ? "star-full" : "star"), null,
        Ui.Item("Rename…", Ws.ReadOnly ? null : () => { Action close = null!; close = Ui.Popup(at, new Border { Child = Ui.Input(p.Title, "Name", enter: t => { close(); p.Title = t.Trim(); Ws.Save(p); }) }); }, "text"),
        Ui.Item("Duplicate", Ws.ReadOnly ? null : () => { _main.FlushEditors(); Ws.Duplicate(p); }, "copy"),
        Ui.Item("Move to trash", Ws.ReadOnly ? null : () => _main.Trash(p), "trash", danger: true));
}
