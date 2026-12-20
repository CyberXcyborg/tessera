using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tessera.Database;
using Tessera.Editor;
using Tessera.Model;
using Tessera.Storage;
using Tessera.Sync;

namespace Tessera.UI;

/// <summary>Everything inside the window: sidebar, tabs, page, dialogs. Phones show it without a window.</summary>
public sealed partial class MainView : UserControl, IShell
{
    public const string Home = "@home";
    sealed class Tab { public List<string> History = [Home]; public int At; public string Page => History[At]; }

    public Config Config { get; }
    public Place Place { get; private set; } = null!;
    public Workspace Workspace { get; private set; } = null!;
    public SyncClient? Sync { get; private set; }
    public Canvas DragLayer { get; } = new() { IsHitTestVisible = false };

    readonly Grid _layout = new() { ColumnDefinitions = new("248,Auto,*") };
    readonly Border _sideHost = new();
    readonly Border _titleBar = new() { Height = 42, Background = Look.Sunken, BorderBrush = Look.Line, BorderThickness = new(0, 0, 0, 1) };
    readonly Border _crumbs = new() { Height = 40, Padding = new(14, 0, 10, 0) };
    readonly Border _findBar = new() { IsVisible = false, Background = Look.Sunken, Padding = new(14, 6) };
    readonly Border _body = new();
    readonly Panel _peekHost = new() { IsVisible = false };
    readonly Panel _dialogs = new();
    readonly StackPanel _toasts = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new(20), Spacing = 8 };
    readonly LayoutTransformControl _zoom = new();
    readonly DispatcherTimer _later = new() { Interval = TimeSpan.FromMilliseconds(60) };
    readonly List<string> _closed = [];
    List<Tab> _tabs = [];
    Tab _tab = new();
    Sidebar? _sidebar;
    PageView? _view, _peek;

    public string Current => _tab.Page;

    readonly Window? _window;
    readonly Border _shade = new() { Background = new SolidColorBrush(Color.Parse("#66101521")), ZIndex = 3, IsVisible = false };
    readonly GridSplitter _split = new() { Width = 5, Margin = new(-2, 0, -3, 0), Background = Brushes.Transparent, ZIndex = 2 };
    bool _shut;
    bool _drawer; // on narrow screens the sidebar lies on top of the page while it is open

    TopLevel? Top => TopLevel.GetTopLevel(this);

    public MainView(Config config, Window? window = null)
    {
        (Config, _window) = (config, window);
        Ui.Narrow = window is null;
        Background = Look.Page;
        FontFamily = Ui.Sans;

        var content = new DockPanel();
        foreach (var bar in new[] { _titleBar, _crumbs, _findBar }) { DockPanel.SetDock(bar, Dock.Top); content.Children.Add(bar); }
        content.Children.Add(_body);
        _split.DragCompleted += (_, _) => Config.SidebarWidth = Math.Clamp(_layout.ColumnDefinitions[0].ActualWidth, 180, 480);
        _shade.PointerPressed += (_, _) => ShowSidebar(false);
        var right = new Panel { Children = { content, _peekHost } };
        Grid.SetColumn(_split, 1);
        Grid.SetColumn(right, 2);
        Grid.SetColumnSpan(_shade, 3);
        _layout.Children.AddRange([_sideHost, _split, right, _shade]);
        _zoom.Child = new Panel { Children = { _layout, _dialogs, _toasts, DragLayer } };
        Content = _zoom;
        _titleBar.PointerPressed += (_, e) =>
        {
            if (_window is null || !OperatingSystem.IsMacOS() || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            if (e.ClickCount == 2) _window.WindowState = _window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized; else _window.BeginMoveDrag(e);
        };
        _later.Tick += (_, _) => { if (Flyouts.Pressed) return; _later.Stop(); Bars(); CheckPages(); };
        AddHandler(PointerPressedEvent, (_, _) => Flyouts.Pressed = true, Avalonia.Interactivity.RoutingStrategies.Tunnel, true);
        AddHandler(PointerReleasedEvent, (_, _) => Flyouts.Pressed = false, Avalonia.Interactivity.RoutingStrategies.Tunnel, true);
        AddHandler(PointerMovedEvent, (_, e) => { if (!e.Properties.IsLeftButtonPressed) Flyouts.Pressed = false; }, Avalonia.Interactivity.RoutingStrategies.Tunnel, true);
        // A finger that starts to scroll takes the pointer away, and no release follows.
        AddHandler(PointerCaptureLostEvent, (_, _) => Flyouts.Pressed = false, Avalonia.Interactivity.RoutingStrategies.Bubble, true);
        // While nothing has the focus, keys go to the window and never pass through this view.
        (window ?? (InputElement)this).AddHandler(KeyDownEvent, OnShortcut, Avalonia.Interactivity.RoutingStrategies.Bubble);
        ApplyZoom();
        PlaceSidebar();
        ActualThemeVariantChanged += (_, _) => App.ApplyTheme(this);
    }

    /// <summary>Saves everything and lets go of the workspace.</summary>
    public void Shut()
    {
        if (Workspace is null || _shut) return;
        Pause();
        CloseWorkspace();
        _shut = true;
    }

    /// <summary>Saves everything, but stays open.</summary>
    public void Pause()
    {
        if (Workspace is null || _shut) return;
        FlushEditors();
        SaveTabs();
        Config.Save();
    }

    // ---- screens

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (e.NewSize.Width == 0 || e.NewSize.Width < 560 == Ui.Narrow) return;
        Ui.Narrow = !Ui.Narrow;
        _drawer = false;
        PlaceSidebar();
        if (Workspace is null) return;
        FlushEditors();
        Show_();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_window is not null || Top is not { } top) return;
        // The view reaches behind the system bars, so that they get its colour, and keeps clear of them and of the keyboard itself.
        TopLevel.SetAutoSafeAreaPadding(this, false);
        void Fit()
        {
            var safe = top.InsetsManager?.SafeAreaPadding ?? default;
            Padding = new(safe.Left, safe.Top, safe.Right, safe.Bottom + (top.InputPane is { State: InputPaneState.Open } keys ? keys.OccludedRect.Height : 0));
        }
        if (top.InsetsManager is { } insets) { insets.DisplayEdgeToEdgePreference = true; insets.SafeAreaChanged += (_, _) => Fit(); }
        if (top.InputPane is { } pane) pane.StateChanged += (_, _) => Fit();
        // At the start Android gives the insets before it knows how dense the screen is.
        top.ScalingChanged += (_, _) => Fit();
        top.BackRequested += (_, back) => back.Handled = Back();
        Fit();
        App.ApplyTheme(this);
    }

    /// <summary>The phone's back gesture: closes what is on top, then goes back. False when there is nothing left.</summary>
    public bool Back()
    {
        if (_dialogs.Children.LastOrDefault() is { } layer) _dialogs.Children.Remove(layer);
        else if (_drawer) ShowSidebar(false);
        else if (_findBar.IsVisible) HideFind();
        else if (_peek is not null) ClosePeek();
        else if (_tab.At > 0) Step(-1);
        else if (_tab.Page != Home) Go(Home);
        else return false;
        return true;
    }

    // ---- workspaces

    /// <summary>Opens a workspace. False when another copy of the program is using it.</summary>
    public bool OpenPlace(Place place)
    {
        Workspace ws;
        try { ws = new Workspace(Config.Dir(place)); }
        catch (IOException) { if (Workspace is not null) Toast($"{place.Name} is open in another window of Tessera"); return false; }
        if (Workspace is not null) { FlushEditors(); SaveTabs(); CloseWorkspace(); }
        (Place, Workspace) = (place, ws);
        Config.Last = place.Folder;
        Config.Save();
        ws.Changed += Later;
        StartSync();
        if (ws.Pages.Count == 0 && place.Server is null) { ws["tabs"] = Templates.Welcome(ws).Id; }
        _closed.Clear();
        _tabs = [.. (ws["tabs"] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Where(id => id == Home || ws.Pages.ContainsKey(id)).Select(id => new Tab { History = [id] })];
        if (_tabs.Count == 0) _tabs.Add(new Tab());
        _tab = _tabs[Math.Clamp(int.TryParse(ws["tab"], out var i) ? i : 0, 0, _tabs.Count - 1)];
        _sideHost.Child = _sidebar = new Sidebar(this);
        ClosePeek();
        Show_();
        return true;
    }

    void StartSync()
    {
        Sync?.Dispose();
        Sync = null;
        if (Place is not { Server: { } address, Token: { } token, RemoteId: { } id, UserId: { } user }) return;
        Sync = new SyncClient(Workspace, new Server(address, token), id, user);
        bool wasReadOnly = Workspace.ReadOnly;
        Sync.StatusChanged += () =>
        {
            if (Sync?.Info is { } info && info.Name != Place.Name) { Place.Name = info.Name; Config.Save(); }
            if (Workspace.ReadOnly != wasReadOnly) { wasReadOnly = Workspace.ReadOnly; _sideHost.Child = _sidebar = new Sidebar(this); Show_(); }
            _sidebar?.Draw();
            Later();
        };
        Sync.Start();
    }

    void SaveTabs()
    {
        Workspace["tabs"] = string.Join(',', _tabs.Select(t => t.Page));
        Workspace["tab"] = _tabs.IndexOf(_tab).ToString();
    }

    void CloseWorkspace()
    {
        Sync?.Dispose();
        Sync = null;
        (_body.Child, _view, _sideHost.Child) = (null, null, null);
        ClosePeek();
        Workspace.Changed -= Later;
        Workspace.Dispose();
    }

    public void PlacesMenu(Control at) => Ui.Menu(at, [
        .. Config.Places.Select(p => Ui.Item(p.Name + (p.Server is null ? "" : $"  ·  {new Uri(p.Server).Host}"), () => { if (p != Place) OpenPlace(p); }, p == Place ? "check" : p.Server is null ? "page" : "cloud")), null,
        Ui.Item("New workspace on this computer", () => { var p = new Place { Folder = Ids.New()[..8], Name = "New workspace" }; Config.Places.Add(p); if (OpenPlace(p)) ShowSettings(); }, "plus"),
        Ui.Item("Connect to a server…", () => ShowConnect(), "cloud"), null,
        Ui.Item("Team and members…", () => ShowSettings("Team"), "users"), Ui.Item("Settings…", () => ShowSettings(), "settings")]);

    public void FlushEditors() { _view?.Editor?.Flush(); _peek?.Editor?.Flush(); }

    // ---- navigation

    public void Open(Page page, bool newTab = false) => Go(page.Id, newTab);

    public void Go(string id, bool newTab = false)
    {
        ClosePeek();
        if (newTab) { _tabs.Insert(_tabs.IndexOf(_tab) + 1, _tab = new Tab { History = [id] }); }
        else if (_tab.Page != id)
        {
            _tab.History.RemoveRange(_tab.At + 1, _tab.History.Count - _tab.At - 1);
            _tab.History.Add(id);
            _tab.At++;
        }
        Show_();
    }

    void Step(int dir)
    {
        int at = _tab.At + dir;
        if (at < 0 || at >= _tab.History.Count) return;
        _tab.At = at;
        ClosePeek();
        Show_();
    }

    void CloseTab(Tab t)
    {
        if (_tabs.Count == 1) { if (t.Page == Home) _window?.Close(); else Go(Home); return; }
        int i = _tabs.IndexOf(t);
        _tabs.RemoveAt(i);
        _closed.Add(t.Page);
        if (_tab == t) { _tab = _tabs[Math.Min(i, _tabs.Count - 1)]; Show_(); } else Bars();
    }

    /// <summary>Shows the current tab's page.</summary>
    void Show_()
    {
        HideFind();
        if (_drawer) ShowSidebar(false);
        _view = Workspace.Pages.GetValueOrDefault(_tab.Page) is { } page ? new PageView(this, page) : null;
        _body.Child = _view ?? HomeView();
        Sync?.Viewing(_view?.Page.Id);
        SaveTabs(); // here too, because signing out of the computer ends the program without closing it
        Bars();
        _sidebar?.Draw();
        if (_view is { } v && v.Page.Title.Length == 0 && !Workspace.ReadOnly) v.FocusTitle();
    }

    void Later() { if (!_later.IsEnabled) _later.Start(); }

    /// <summary>Leaves pages that somebody deleted for good.</summary>
    void CheckPages()
    {
        if (_peek is not null && (!Workspace.Pages.ContainsKey(_peek.Page.Id) || Workspace.IsTrashed(_peek.Page))) ClosePeek();
        if (_tab.Page != Home && !Workspace.Pages.ContainsKey(_tab.Page)) Go(Home);
        else if (_tab.Page == Home && Flyouts.Open == 0) _body.Child = HomeView();
    }

    public void NewPage(Page? parent)
    {
        if (Workspace.ReadOnly) return;
        FlushEditors();
        if (parent?.IsDatabase == true) { var row = new Rows(Workspace, parent).Add(null); Go(parent.Id); Peek(row); return; }
        var p = Workspace.Create(parent?.Id);
        if (parent is not null) Workspace.SaveContent(parent, [.. Workspace.Content(parent.Id), new Block(BlockType.Page) { Ref = p.Id }]);
        if (parent is not null && _view?.Page == parent) { _body.Child = null; _view = null; }
        Open(p);
    }

    public void Trash(Page p)
    {
        FlushEditors();
        Workspace.SetTrashed(p, true);
        if (_view is not null && Workspace.IsTrashed(_view.Page)) Go(Workspace.Parent(p) is { } up && !Workspace.IsTrashed(up) ? up.Id : Home);
        Toast($"{p.Name} moved to trash", "Undo", () => Workspace.SetTrashed(p, false));
    }

    // ---- bars

    string _barsLook = "";
    void Bars()
    {
        // Called after every save, so nothing is rebuilt unless something in the bars is different.
        string Name(string id) => Workspace.Pages.GetValueOrDefault(id) is { } p ? $"{id}{p.Icon}{p.Name}" : id;
        var look = string.Join('|', [.. _tabs.Select(t => Name(t.Page)), _tabs.IndexOf(_tab), _tab.At, _tab.History.Count, Config.SidebarHidden, Ui.Narrow, _window?.WindowState, Look.Dark, _view?.GetHashCode(), Workspace.ReadOnly, _view?.Page.Favorite,
            .. _view is null ? [] : Workspace.Path_(_view.Page).Select(p => Name(p.Id)), .. (Sync?.Here ?? []).Select(h => h.User + h.Page), _drawer]);
        if (look == _barsLook) return;
        _barsLook = look;
        var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        foreach (var t in _tabs)
        {
            var page = Workspace.Pages.GetValueOrDefault(t.Page);
            var label = Ui.Row(5, page is null ? Ui.Icon("home", 14) : Ui.PageIcon(page, 14), Ui.Text(page?.Name ?? "Home", 12.5, t == _tab ? Look.Text : Look.Muted).With(x => x.MaxWidth = 150));
            var close = Ui.IconButton("close", "Close tab", () => CloseTab(t), 10).With(b => b.Padding = new(4));
            var b = Ui.Button(label, () => { if (t == _tab) return; _tab = t; ClosePeek(); Show_(); }, page?.Name ?? "Home").With(x => x.Padding = new(9, 5, 3, 5));
            b.Background = Brushes.Transparent;
            var box = new Border { CornerRadius = new(6), Background = t == _tab ? Look.Page : Brushes.Transparent, BorderBrush = t == _tab ? Look.Line : null, BorderThickness = new(1), Child = Ui.Row(0, b, close) };
            box.PointerPressed += (_, e) => { if (e.GetCurrentPoint(this).Properties.IsMiddleButtonPressed) CloseTab(t); };
            strip.Children.Add(box);
        }
        strip.Children.Add(Ui.IconButton("plus", Keys.Label("New tab  Cmd+T"), () => Go(Home, true), 13));
        bool hidden = Config.SidebarHidden;
        var nav = Ui.Row(0, Ui.IconButton("sidebar", Keys.Label("Show or hide the sidebar  Cmd+\\"), () => ShowSidebar(Config.SidebarHidden)),
            Ui.IconButton("back", "Back", () => Step(-1)).With(b => b.IsEnabled = _tab.At > 0), Ui.IconButton("forward", "Forward", () => Step(1)).With(b => b.IsEnabled = _tab.At < _tab.History.Count - 1));
        (nav.VerticalAlignment, nav.Margin) = (VerticalAlignment.Center, new(hidden && _window is not null && OperatingSystem.IsMacOS() && _window.WindowState != WindowState.FullScreen ? 82 : 8, 0, 8, 0));
        _titleBar.Child = new DockPanel { Children = { nav.With(n => DockPanel.SetDock(n, Dock.Left)), new ScrollViewer { Content = strip, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalAlignment = HorizontalAlignment.Left } } };

        _window?.Title = _view is null ? "Tessera" : $"{_view.Page.Name} – Tessera";
        if (Ui.Narrow) { PhoneBar(); return; }
        _crumbs.IsVisible = _view is not null;
        if (_view is not { Page: var current } view) return;
        var path = Ui.Row(0);
        var pages = Workspace.Path_(current);
        for (int i = 0; i < pages.Count; i++)
        {
            var p = pages[i];
            // Long paths show the first page and the last two.
            if (pages.Count > 4 && i > 0 && i < pages.Count - 2) { if (i == 1) path.Children.Add(Ui.Text("… /", 13, Look.Faint)); continue; }
            if (i > 0 && !(pages.Count > 4 && i == pages.Count - 2)) path.Children.Add(Ui.Text("/", 13, Look.Faint));
            path.Children.Add(Ui.Button(Ui.Row(4, Ui.PageIcon(p, 14), Ui.Text(p.Name, 13, p == current ? Look.Text : Look.Muted).With(t => t.MaxWidth = 200)), () => Open(p), p.Name).With(b => b.Padding = new(6, 4)));
        }
        _crumbs.Child = Ui.Spread(path, PageButtons(view, current));
    }

    StackPanel PageButtons(PageView view, Page current)
    {
        var right = Ui.Row(2);
        foreach (var who in (Sync?.Here ?? []).Where(h => h.Page == current.Id && h.User != Workspace.Me).Select(h => h.User).Distinct().Take(5))
            if (Workspace.Members.FirstOrDefault(m => m.Id == who) is { } m) right.Children.Add(Ui.Avatar(m.Name, 24).With(a => ToolTip.SetTip(a, m.Name + " is viewing this page")));
        if (Workspace.ReadOnly) right.Children.Add(Ui.Tag("Read only", "stone"));
        if (!current.IsDatabase) right.Children.Add(Ui.IconButton("comment", "Comments", view.ShowComments));
        right.Children.Add(Ui.IconButton(current.Favorite ? "star-full" : "star", current.Favorite ? "Remove from favourites" : "Add to favourites", () => { current.Favorite = !current.Favorite; Workspace.Save(current, false); }, color: current.Favorite ? Palette.Text("amber") : null).With(b => b.IsEnabled = !Workspace.ReadOnly));
        Button more = null!;
        right.Children.Add(more = Ui.IconButton("dots", "Page options", () => PageView.Menu(more, this, current, view, Show_)));
        right.VerticalAlignment = VerticalAlignment.Center;
        if (Ui.Touch) foreach (var b in right.Children.OfType<Button>()) b.Padding = new(10);
        return right;
    }

    /// <summary>One bar for narrow screens instead of tabs and path.</summary>
    void PhoneBar()
    {
        _crumbs.IsVisible = true;
        var left = Ui.Row(2, Ui.IconButton("sidebar", "Open the sidebar", () => ShowSidebar(true), 20).With(b => b.Padding = new(8)), Ui.IconButton("back", "Back", () => Back(), 20).With(b => (b.Padding, b.IsVisible) = (new(8), _tab.At > 0 || _tab.Page != Home)));
        left.VerticalAlignment = VerticalAlignment.Center;
        var name = Ui.Row(5, _view is null ? Ui.Text("Home", 15, weight: FontWeight.SemiBold) : Ui.PageIcon(_view.Page, 16));
        Control title = _view is null ? name : new DockPanel { HorizontalSpacing = 5, Children = { name, Ui.Text(_view.Page.Name, 15, weight: FontWeight.SemiBold) } };
        DockPanel.SetDock(left, Dock.Left);
        var right = _view is null ? Ui.Row(2, Ui.IconButton("search", "Find", QuickFind, 20).With(b => b.Padding = new(10))) : PageButtons(_view, _view.Page);
        right.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(right, Dock.Right);
        _crumbs.Child = new DockPanel { HorizontalSpacing = 4, Children = { left, right, title } };
        _crumbs.Height = 48;
    }

    void ShowSidebar(bool show)
    {
        if (Ui.Narrow) _drawer = show; else Config.SidebarHidden = !show;
        if (show && Ui.Narrow) { FlushEditors(); Top?.FocusManager?.Focus(null); _sidebar?.Draw(); }
        PlaceSidebar();
        if (Workspace is not null) Bars();
    }

    void PlaceSidebar()
    {
        bool show = Ui.Narrow ? _drawer : !Config.SidebarHidden, beside = show && !Ui.Narrow;
        _sideHost.IsVisible = show;
        _shade.IsVisible = show && Ui.Narrow;
        _split.IsVisible = !Ui.Narrow;
        Grid.SetColumnSpan(_sideHost, Ui.Narrow ? 3 : 1);
        (_sideHost.Width, _sideHost.HorizontalAlignment, _sideHost.ZIndex) = Ui.Narrow ? (300, HorizontalAlignment.Left, 4) : (double.NaN, HorizontalAlignment.Stretch, 0);
        _layout.ColumnDefinitions[0] = new ColumnDefinition(beside ? new GridLength(Config.SidebarWidth) : new GridLength(0)) { MinWidth = beside ? 180 : 0, MaxWidth = 480 };
        _titleBar.IsVisible = !Ui.Narrow;
    }

    void ApplyZoom() => _zoom.LayoutTransform = Config.Zoom == 1 ? null : new ScaleTransform(Config.Zoom, Config.Zoom);

    // ---- side panel, dialogs, messages

    public void Peek(Page page)
    {
        if (_view?.Page == page) return;
        ClosePeek();
        _peek = new PageView(this, page, peek: true);
        var bar = Ui.Spread(Ui.Row(2, Ui.IconButton("close", "Close  Esc", ClosePeek), Ui.IconButton("expand", "Open as full page", () => Open(page))), Ui.IconButton("dots", "Page options", () => { }).With(b => b.Click += (_, _) => PageView.Menu(b, this, page, _peek, () => Peek_(page))));
        bar.Margin = new(8, 6);
        DockPanel.SetDock(bar, Dock.Top);
        var panel = new Border { Width = Ui.Narrow ? double.NaN : 600, HorizontalAlignment = Ui.Narrow ? HorizontalAlignment.Stretch : HorizontalAlignment.Right, Background = Look.Page, BorderBrush = Look.Line, BorderThickness = new(1, 0, 0, 0), BoxShadow = BoxShadows.Parse("-6 0 24 0 #26000000"), Child = new DockPanel { Children = { bar, _peek } } };
        var shade = new Border { Background = Brushes.Transparent };
        shade.PointerPressed += (_, _) => ClosePeek();
        _peekHost.Children.Clear();
        _peekHost.Children.AddRange([shade, panel]);
        _peekHost.IsVisible = true;
        Sync?.Viewing(page.Id);
        if (page.Title.Length == 0 && !Workspace.ReadOnly) _peek.FocusTitle();
    }
    void Peek_(Page p) { ClosePeek(); Peek(p); }

    void ClosePeek()
    {
        if (_peek is null) return;
        _peek = null;
        _peekHost.Children.Clear();
        _peekHost.IsVisible = false;
        Sync?.Viewing(_view?.Page.Id);
    }

    public Action Dialog(Control content, double width = 520)
    {
        var before = Top?.FocusManager?.GetFocusedElement();
        if (_drawer) ShowSidebar(false);
        // The keyboard can leave very little height, so on small screens the whole dialog scrolls.
        if (Ui.Narrow) content = new ScrollViewer { Content = content, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var card = new Border { Classes = { "popup" }, MaxWidth = width, Padding = new(Ui.Narrow ? 16 : 22), VerticalAlignment = VerticalAlignment.Top, Margin = Ui.Narrow ? new(10) : new(20, 80, 20, 20), Child = content };
        KeyboardNavigation.SetTabNavigation(card, KeyboardNavigationMode.Cycle);
        var shade = new Border { Background = new SolidColorBrush(Color.Parse("#66101521")) };
        var layer = new Panel { Children = { shade, card } };
        bool closed = false;
        void Close_() { if (closed) return; closed = true; _dialogs.Children.Remove(layer); (before as InputElement)?.Focus(); }
        shade.PointerPressed += (_, _) => Close_();
        layer.KeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close_(); } };
        _dialogs.Children.Add(layer);
        // Focus opens the keyboard on a phone, which hides half of the dialog.
        if (!Ui.Touch) Dispatcher.UIThread.Post(() => (card.GetVisualDescendants().OfType<TextBox>().FirstOrDefault() ?? card.GetVisualDescendants().OfType<InputElement>().FirstOrDefault(x => x.Focusable))?.Focus());
        return Close_;
    }

    public void Toast(string message, string? action = null, Action? run = null)
    {
        Border card = null!;
        var text = Ui.Wrapped(message, 13, Look.SideText).With(t => t.MaxWidth = 420);
        card = new Border { Background = Look.Side, CornerRadius = new(8), Padding = new(14, 8), BoxShadow = BoxShadows.Parse("0 4 18 0 #40000000"), Child = action is null ? text : Ui.Row(12, text, Ui.Button(Ui.Text(action, 13, Palette.Back("teal"), FontWeight.SemiBold), () => { _toasts.Children.Remove(card); run?.Invoke(); }, style: "side")) };
        AutomationProperties.SetLiveSetting(card, AutomationLiveSetting.Polite);
        _toasts.Children.Add(card);
        DispatcherTimer.RunOnce(() => _toasts.Children.Remove(card), TimeSpan.FromSeconds(action is null ? 4 : 8));
    }

    // ---- shortcuts

    void OnShortcut(object? sender, KeyEventArgs e)
    {
        if (e.Handled) return;
        var (cmd, shift) = (Keys.Cmd, KeyModifiers.Shift);
        Action? run = e.KeyModifiers == cmd ? e.Key switch
        {
            Key.K or Key.P => QuickFind, Key.N => () => NewPage(null), Key.T => () => Go(Home, true), Key.W => () => CloseTab(_tab), Key.F => ShowFind, Key.OemComma => () => ShowSettings(),
            Key.OemOpenBrackets => () => Step(-1), Key.OemCloseBrackets => () => Step(1), Key.OemPipe or Key.OemBackslash or Key.Oem5 => () => ShowSidebar(Config.SidebarHidden),
            Key.OemPlus or Key.Add => () => Zoom(0.1), Key.OemMinus or Key.Subtract => () => Zoom(-0.1), Key.D0 or Key.NumPad0 => () => Zoom(0),
            >= Key.D1 and <= Key.D9 => () => { if (_tabs.ElementAtOrDefault(e.Key == Key.D9 ? _tabs.Count - 1 : e.Key - Key.D1) is { } t && t != _tab) { _tab = t; ClosePeek(); Show_(); } }, _ => null,
        }
        : e.KeyModifiers == (cmd | shift) ? e.Key switch
        {
            Key.T => () => { if (_closed.Count > 0) { var id = _closed[^1]; _closed.RemoveAt(_closed.Count - 1); Go(id, true); } }, Key.L => () => SetTheme(Look.Dark ? "light" : "dark"), _ => null,
        }
        // Square brackets and the backslash need Alt on many keyboards, so history and sidebar have a second shortcut.
        : e.KeyModifiers == KeyModifiers.Alt && !OperatingSystem.IsMacOS() ? e.Key switch { Key.Left => () => Step(-1), Key.Right => () => Step(1), _ => null }
        : e.KeyModifiers == (cmd | KeyModifiers.Alt) ? e.Key switch { Key.Left => () => Step(-1), Key.Right => () => Step(1), Key.S => () => ShowSidebar(Config.SidebarHidden), _ => null }
        : e.Key == Key.Escape ? _dialogs.Children.LastOrDefault() is { } layer ? () => _dialogs.Children.Remove(layer) : _findBar.IsVisible ? HideFind : _peek is not null ? ClosePeek : null : null;
        if (run is null) return;
        e.Handled = true;
        run();
    }

    void Zoom(double by) { Config.Zoom = by == 0 ? 1 : Math.Clamp(Math.Round(Config.Zoom + by, 1), 0.6, 2); ApplyZoom(); }

    public void SetTheme(string theme)
    {
        Config.Theme = theme;
        App.ApplyTheme(this);
    }

    /// <summary>Redraws everything after the colours changed.</summary>
    public void Recolor() { if (Workspace is null) return; FlushEditors(); _sideHost.Child = _sidebar = new Sidebar(this); Show_(); }

    // ---- find in page

    void ShowFind()
    {
        if (_view?.Editor is null) { QuickFind(); return; }
        List<BlockRow> hits = [];
        int at = 0;
        var count = Ui.Text("", 12.5, Look.Muted);
        void Move(int dir)
        {
            if (hits.Count == 0) { count.Text = "Nothing found"; return; }
            at = (at + dir + hits.Count) % hits.Count;
            count.Text = $"{at + 1} of {hits.Count}";
            hits[at].BringIntoView();
        }
        var input = Ui.Input("", "Find in this page", t => { hits = _view?.Editor?.Highlight(t) ?? []; at = 0; if (t.Length == 0) count.Text = ""; else Move(0); });
        input.Width = 260;
        input.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Move(e.KeyModifiers == KeyModifiers.Shift ? -1 : 1); } };
        _findBar.Child = Ui.Row(8, input, count, Ui.IconButton("back", "Previous", () => Move(-1)), Ui.IconButton("forward", "Next", () => Move(1)), Ui.IconButton("close", "Close", HideFind));
        _findBar.IsVisible = true;
        Dispatcher.UIThread.Post(() => input.Focus());
    }

    void HideFind()
    {
        if (!_findBar.IsVisible) return;
        _findBar.IsVisible = false;
        _view?.Editor?.Highlight(null);
    }
}
