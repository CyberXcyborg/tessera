using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.TextInput;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Tessera.Model;
using Tessera.Storage;
using Tessera.Sync;

namespace Tessera.UI;

// Home, quick find, templates, import, trash, settings and team dialogs.
public sealed partial class MainView
{
    static TextBlock Heading(string text) => Ui.Text(text, 19, weight: FontWeight.SemiBold);

    Control HomeView()
    {
        int hour = DateTime.Now.Hour;
        var me = Workspace.Members.FirstOrDefault(m => m.Id == Workspace.Me)?.Name.Split(' ')[0];
        var page = new StackPanel { MaxWidth = 900, Margin = Ui.Narrow ? new(18, 16, 18, 30) : new(54, 44, 54, 40), Spacing = 14 };
        page.Children.Add(Ui.Text((hour < 5 ? "Still up" : hour < 12 ? "Good morning" : hour < 18 ? "Good afternoon" : "Good evening") + (me is null ? "" : ", " + me), 30, weight: FontWeight.SemiBold));
        if (!Workspace.ReadOnly) page.Children.Add(Ui.Row(8, Ui.TextButton("New page", () => NewPage(null), "plus", style: "primary"), Ui.TextButton("From a template", ShowTemplates, "template", style: "card").With(b => b.Padding = new(12, 6))));
        void Section(string title, IEnumerable<Page> pages)
        {
            var cards = new WrapPanel { ItemSpacing = 12, LineSpacing = 12 };
            foreach (var p in pages)
            {
                var text = Ui.Column(3, Ui.PageIcon(p, 24).With(i => i.HorizontalAlignment = HorizontalAlignment.Left), Ui.Text(p.Name, 14, weight: FontWeight.Medium), Ui.Text(Ui.Ago(p.Updated), 11.5, Look.Faint));
                text.Margin = new(12, p.Cover is null ? 12 : 8, 12, 10);
                var content = new StackPanel();
                if (p.Cover is not null) content.Children.Add(Ui.Cover(Workspace, p.Cover, 44));
                content.Children.Add(text);
                cards.Children.Add(Ui.Button(content, () => Open(p), p.Name, "card").With(b => (b.Width, b.MinHeight, b.VerticalContentAlignment) = (Ui.Narrow ? 158 : 186, 122, VerticalAlignment.Bottom)));
            }
            if (cards.Children.Count == 0) return;
            page.Children.Add(Ui.Text(title, 13, Look.Muted, FontWeight.Medium).With(t => t.Margin = new(0, 14, 0, 0)));
            page.Children.Add(cards);
        }
        var alive = Workspace.Pages.Values.Where(p => !Workspace.IsTrashed(p)).ToList();
        Section("Recently changed", alive.OrderByDescending(p => p.Updated).Take(8));
        Section("Favourites", alive.Where(p => p.Favorite).OrderBy(p => p.Name).Take(12));
        return new ScrollViewer { Content = page, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }

    // ---- quick find

    public void QuickFind()
    {
        FlushEditors();
        Action close = null!;
        var list = new StackPanel { Spacing = 1 };
        var runs = new List<Action<bool>>();
        int at = 0;
        void Mark()
        {
            for (int i = 0; i < list.Children.Count; i++) ((Button)list.Children[i]).Classes.Set("active", i == at);
            list.Children.ElementAtOrDefault(at)?.BringIntoView();
        }
        void Fill(string q)
        {
            list.Children.Clear();
            runs.Clear();
            at = 0;
            void Add(Control content, string name, Action<bool> run)
            {
                runs.Add(run);
                var b = Ui.Button(content, () => { close(); run(false); }, name);
                ToolTip.SetTip(b, null);
                (b.HorizontalAlignment, b.HorizontalContentAlignment, b.Padding, b.Focusable) = (HorizontalAlignment.Stretch, HorizontalAlignment.Left, new(10, 7), false);
                list.Children.Add(b);
            }
            foreach (var hit in Workspace.Search(q))
            {
                var where = string.Join(" / ", Workspace.Path_(hit.Page).SkipLast(1).Select(p => p.Name));
                var title = Ui.Row(7, Ui.PageIcon(hit.Page), Ui.Text(hit.Page.Name, 14, weight: FontWeight.Medium), Ui.Text(where, 12, Look.Faint));
                Add(hit.Snippet.Length == 0 ? title : Ui.Column(2, title, Ui.Text(hit.Snippet, 12, Look.Muted).With(t => t.Margin = new(26, 0, 0, 0))), hit.Page.Name, tab => Open(hit.Page, tab));
            }
            if (q.Trim().Length > 0 && !Workspace.ReadOnly) Add(Ui.Row(7, Ui.Icon("plus"), Ui.Text($"Create page “{q.Trim()}”", 14)), "Create page", _ => Open(Workspace.Create(null, q.Trim())));
            Mark();
        }
        var input = Ui.Input("", "Find pages and text", Fill);
        input.FontSize = 16;
        input.KeyDown += (_, e) =>
        {
            if (e.Key is Key.Down or Key.Up && runs.Count > 0) { at = (at + (e.Key == Key.Down ? 1 : -1) + runs.Count) % runs.Count; Mark(); }
            else if (e.Key == Key.Enter && at < runs.Count) { close(); runs[at](e.KeyModifiers == Keys.Cmd); }
            else return;
            e.Handled = true;
        };
        Fill("");
        close = Dialog(Ui.Column(10, input, Ui.Scroll(list, 420), Ui.Text(Keys.Label("Enter opens, Cmd+Enter opens in a new tab"), 11.5, Look.Faint).With(t => t.IsVisible = !Ui.Touch)), 620);
        if (Ui.Touch) Dispatcher.UIThread.Post(() => input.Focus());
    }

    public void ShowTemplates()
    {
        Action close = null!;
        var grid = new WrapPanel { ItemSpacing = 10, LineSpacing = 10 };
        foreach (var t in Templates.All)
            grid.Children.Add(Ui.Button(Ui.Column(4, new TextBlock { Text = t.Icon, FontSize = 24, FontFamily = Ui.Sans }, Ui.Text(t.Name, 14, weight: FontWeight.SemiBold), Ui.Wrapped(t.Description, 12, Look.Muted)).With(c => c.Margin = new(12)), () => { close(); Open(t.Make(Workspace)); }, t.Name, "card").With(b => (b.Width, b.Height) = (Ui.Narrow ? 150 : 190, Ui.Narrow ? 150 : 130)));
        close = Dialog(Ui.Column(14, Heading("Templates"), Ui.Scroll(grid, 480)), 650);
    }

    public void ImportMenu()
    {
        Action close = null!;
        async void Run(bool folder)
        {
            if (Top?.StorageProvider is not { } storage) return;
            var paths = await Ui.Paths(folder ? await storage.OpenFolderPickerAsync(new() { Title = "Choose a folder" })
                : await storage.OpenFilePickerAsync(new() { AllowMultiple = true, FileTypeFilter = [new("Markdown, text, CSV, ZIP") { Patterns = ["*.md", "*.markdown", "*.txt", "*.csv", "*.zip"], MimeTypes = ["text/*", "application/zip", "application/octet-stream"] }] }));
            if (paths.Count == 0) return;
            close();
            try
            {
                var pages = Transfer.Import(Workspace, paths);
                Toast(pages.Count == 0 ? "Nothing to import was found" : $"{pages.Count} top-level pages imported");
                if (pages.Count > 0) Open(pages[0]);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { Toast("Import stopped: " + e.Message); }
        }
        close = Dialog(Ui.Column(12, Heading("Import"), Ui.Wrapped("Markdown and text files become pages, CSV files become databases. A ZIP or folder keeps its structure, its pictures and the links between its pages.", 13.5, Look.Muted),
            Ui.Wrapped("Coming from Notion? There, open Settings, choose to export all workspace content as “Markdown & CSV”, and pick the ZIP file here.", 13.5, Look.Muted),
            Ui.Row(8, Ui.TextButton("Choose files…", () => Run(false), "file", style: "primary"), Ui.TextButton("Choose a folder…", () => Run(true), "import", style: "card").With(b => (b.Padding, b.IsVisible) = (new(12, 6), !Ui.Touch)))));
    }

    public void ShowTrash()
    {
        Action close = null!;
        var list = new StackPanel();
        void Fill(string q)
        {
            list.Children.Clear();
            foreach (var p in Workspace.Pages.Values.Where(p => p.Trashed is not null && p.Title.Contains(q, StringComparison.CurrentCultureIgnoreCase)).OrderByDescending(p => p.Trashed).Take(200))
                list.Children.Add(Ui.Spread(Ui.Button(Ui.Row(7, Ui.PageIcon(p), Ui.Text(p.Name), Ui.Text(Ui.Ago(p.Trashed!.Value), 11.5, Look.Faint)), () => { close(); Open(p); }, p.Name),
                    Ui.IconButton("undo", "Restore " + p.Name, () => { Workspace.SetTrashed(p, false); Fill(q); }).With(b => b.IsEnabled = !Workspace.ReadOnly),
                    Ui.IconButton("trash", "Delete for good: " + p.Name, () => Confirm($"Delete “{p.Name}” for good?", "The page and everything inside it cannot be restored afterwards." + (Place.Server is null ? "" : " It is deleted for everybody."), "Delete", () => { Workspace.DeleteForever(p); Fill(q); }), color: Look.Danger).With(b => b.IsEnabled = !Workspace.ReadOnly)));
            if (list.Children.Count == 0) list.Children.Add(Ui.Text("The trash is empty", 13, Look.Faint).With(t => t.Margin = new(8)));
        }
        Fill("");
        close = Dialog(Ui.Column(12, Heading("Trash"), Ui.Input("", "Search the trash", Fill), Ui.Scroll(list, 420)), 560);
    }

    void Confirm(string title, string text, string yes, Action run)
    {
        Action close = null!;
        close = Dialog(Ui.Column(14, Heading(title).With(h => h.TextWrapping = TextWrapping.Wrap), Ui.Wrapped(text, 13.5, Look.Muted),
            Ui.Row(8, Ui.TextButton("Cancel", () => close(), style: "card").With(b => b.Padding = new(12, 6)), Ui.TextButton(yes, () => { close(); run(); }, style: "danger", color: Look.AccentText))), 440);
    }

    // ---- settings

    public void ShowSettings(string section = "General")
    {
        Action close = null!;
        var body = new Border { MinHeight = 380 };
        var tabs = new StackPanel { Width = Ui.Narrow ? double.NaN : 130, Spacing = 2, Orientation = Ui.Narrow ? Orientation.Horizontal : Orientation.Vertical };
        void Select(string name)
        {
            foreach (var b in tabs.Children.OfType<Button>()) b.Classes.Set("active", AutomationProperties.GetName(b) == name);
            body.Child = Ui.Scroll(name switch { "Team" => TeamSettings(close, () => Select("Team")), "Data" => DataSettings(close), "Shortcuts" => ShortcutList(), _ => GeneralSettings() }, 520);
        }
        foreach (var name in new[] { "General", "Team", "Data", "Shortcuts" })
            tabs.Children.Add(Ui.Button(Ui.Text(name), () => Select(name), name).With(b => (b.HorizontalAlignment, b.HorizontalContentAlignment) = (HorizontalAlignment.Stretch, HorizontalAlignment.Left)));
        if (Ui.Touch) tabs.Children.RemoveAt(3); // the shortcuts
        DockPanel.SetDock(tabs, Ui.Narrow ? Dock.Top : Dock.Left);
        close = Dialog(Ui.Column(16, Heading("Settings"), new DockPanel { HorizontalSpacing = 22, VerticalSpacing = 10, Children = { tabs, body } }), 760);
        Select(section);
    }

    static Control Setting(string name, string hint, Control control)
    {
        var text = Ui.Column(2, Ui.Text(name, 14, weight: FontWeight.Medium), Ui.Wrapped(hint, 12, Look.Muted));
        if (Ui.Narrow) return Ui.Column(6, text, control.With(c => c.HorizontalAlignment = HorizontalAlignment.Left)).With(c => c.Margin = new(0, 7));
        return Ui.Spread(text, control.With(c => c.VerticalAlignment = VerticalAlignment.Center)).With(d => d.Margin = new(0, 7));
    }

    Control GeneralSettings()
    {
        bool owner = Place.Server is null || Sync?.Info?.Role == Roles.Owner;
        var name = Ui.Input(Place.Name, "Workspace name", enter: _ => { }).With(t => (t.Width, t.IsEnabled) = (220, owner));
        name.LostFocus += async (_, _) =>
        {
            if (name.Text?.Trim() is not { Length: > 0 } n || n == Place.Name) return;
            try { if (Sync is { } s) await s.Server.Rename(s.WorkspaceId, n); Place.Name = n; Config.Save(); _sidebar?.Draw(); }
            catch (Exception e) when (e is ServerException or HttpRequestException) { Toast("Not renamed: " + e.Message); }
        };
        return Ui.Column(0, Setting("Workspace name", "Shown at the top of the sidebar.", name),
            Setting("Appearance", Ui.Touch ? "Light or dark colours." : Keys.Label("Cmd+Shift+L switches between light and dark."), Ui.Choice([("Like the system", "system"), ("Light", "light"), ("Dark", "dark")], Config.Theme, SetTheme)),
            Setting("Size", Ui.Touch ? "Makes everything larger or smaller." : Keys.Label("Cmd++ and Cmd+- change it anywhere."), Ui.Choice(new[] { 0.8, 0.9, 1, 1.1, 1.2, 1.3, 1.5 }.Append(Config.Zoom).Distinct().Order().Select(z => ($"{z * 100:0} %", z)), Config.Zoom, z => { Config.Zoom = z; ApplyZoom(); })),
            Ui.Separator(),
            Ui.Text($"Tessera {typeof(App).Assembly.GetName().Version?.ToString(3)}", 12, Look.Faint).With(t => t.Margin = new(0, 8)));
    }

    Control DataSettings(Action close) => Ui.Column(0,
        Setting("Folder", Config.Dir(Place), Ui.TextButton("Show", () => _ = Top?.Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(Config.Dir(Place))), style: "card").With(b => b.Padding = new(12, 6))).With(c => c.IsVisible = !Ui.Touch),
        Setting("Export everything", "All pages as Markdown, databases as CSV, with their pictures and files.", Ui.TextButton("Export…", async () =>
        {
            FlushEditors();
            var name = $"Tessera export {DateTime.Now:yyyy-MM-dd HH-mm}";
            try
            {
                if (await Ui.Export(this, name, dir => Transfer.Export(Workspace, Workspace.Children(null), System.IO.Path.Combine(dir, name), false)) is { } where) Toast($"Exported “{name}” to {where}");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Toast("Export failed: " + e.Message); }
        }, style: "card").With(b => b.Padding = new(12, 6))),
        Setting("Backups", "A copy of the database is saved in the “backups” folder once a day. The last seven are kept. Earlier versions of a single page are in the page's menu.", new Border()),
        Ui.Separator(),
        Setting("Remove this workspace", Place.Server is null ? "Deletes it from this computer. There is no other copy unless you exported it." : "Deletes the copy on this computer. It stays on the server.", Ui.TextButton("Remove…", () =>
        {
            int unsent = Place.Server is null ? 0 : Workspace.PendingChanges().Count;
            Confirm($"Remove “{Place.Name}” from this computer?", Place.Server is null ? "All its pages are deleted. This cannot be undone." : unsent > 0 ? $"{unsent} changes were not sent to the server yet and would be lost." : "Everything is on the server, so you can connect again later.", "Remove", () => { close(); RemovePlace(); });
        }, style: "card", color: Look.Danger).With(b => b.Padding = new(12, 6))));

    void RemovePlace()
    {
        var gone = Place;
        var next = Config.Places.FirstOrDefault(p => p != gone);
        if (next is null) Config.Places.Add(next = new Place { Folder = Ids.New()[..8] });
        if (!OpenPlace(next)) return;
        Config.Places.Remove(gone);
        Config.Save();
        if (gone is { Server: { } address, Token: { } token } && Config.Places.All(p => p.Token != token)) _ = SignOut(address, token);
        Directory.Delete(Config.Dir(gone), true);
        _sidebar?.Draw();
    }

    static async Task SignOut(string address, string token)
    {
        using var server = new Server(address, token);
        try { await server.Logout(); } catch (Exception e) when (e is ServerException or HttpRequestException or TaskCanceledException) { } // Without a connection the sign-in is only gone here.
    }

    static Control ShortcutList()
    {
        var grid = new Grid { ColumnDefinitions = new("*,Auto") };
        (string What, string Keys)[] all =
        [
            ("Find anything", "Cmd+K"), ("Find in page", "Cmd+F"), ("New page", "Cmd+N"), ("New tab", "Cmd+T"), ("Close tab", "Cmd+W"), ("Reopen closed tab", "Cmd+Shift+T"), ("Back and forward", "Cmd+Alt+← →"), ("Sidebar", "Cmd+Alt+S"), ("Light or dark", "Cmd+Shift+L"), ("Larger, smaller, normal", "Cmd++  Cmd+-  Cmd+0"),
            ("Bold, italic, underline", "Cmd+B  Cmd+I  Cmd+U"), ("Strike through, code", "Cmd+Shift+S  Cmd+E"), ("Link", "Cmd+K on selected text"), ("Undo, redo", "Cmd+Z  Cmd+Shift+Z"), ("Duplicate block", "Cmd+D"), ("Move block", "Cmd+Shift+↑ ↓"), ("Nest, un-nest", "Tab  Shift+Tab"), ("Tick off, open toggle", "Cmd+Enter"), ("Select block", "Esc"), ("Text, headings, to-do, lists, toggle, code", "Cmd+Alt+0 to 8"), ("Paste without formatting", "Cmd+Shift+V"),
        ];
        for (int i = 0; i < all.Length; i++)
        {
            grid.RowDefinitions.Add(new(GridLength.Auto));
            var (a, b) = (Ui.Text(all[i].What).With(t => t.Margin = new(0, 5)), Ui.Text(Keys.Label(all[i].Keys), 12.5, Look.Muted).With(t => t.Margin = new(0, 0, 14, 0)));
            Grid.SetRow(a, i);
            Grid.SetRow(b, i);
            Grid.SetColumn(b, 1);
            grid.Children.AddRange([a, b]);
        }
        return grid;
    }

    // ---- team

    static async Task<bool> Try(TextBlock message, Func<Task> work)
    {
        (message.Text, message.Foreground) = ("One moment…", Look.Muted);
        try { await work(); message.Text = ""; return true; }
        catch (ServerException e) { message.Text = e.Message; }
        catch (HttpRequestException e) when (e.HttpRequestError == HttpRequestError.SecureConnectionError) { message.Text = "No secure connection. The certificate of the server is not trusted on this device, or it belongs to another address."; }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException or UriFormatException or System.Text.Json.JsonException or InvalidOperationException) { message.Text = "The server cannot be reached. Check the address and your connection."; }
        message.Foreground = Look.Danger;
        return false;
    }

    Control TeamSettings(Action close, Action again)
    {
        var message = Ui.Wrapped("", 12.5);
        if (Place.Server is null)
            return Ui.Column(12, Ui.Wrapped("This workspace lives only on this device.", 14),
                Ui.Wrapped("To work in it together, run the Tessera Server on a computer that is always on, such as a small server or a Raspberry Pi. Everybody connects with this program and keeps a full copy, so it also works offline.", 13, Look.Muted),
                Ui.Row(8, Ui.TextButton("Share this workspace…", () => { close(); ShowConnect(share: true); }, "cloud", style: "primary"), Ui.TextButton("Join a team…", () => { close(); ShowConnect(); }, "users", style: "card").With(b => b.Padding = new(12, 6))));

        var sync = Sync;
        var info = sync?.Info;
        bool owner = info?.Role == Roles.Owner;
        if (info is null && sync is not null)
        {
            void Connected() { sync.StatusChanged -= Connected; again(); }
            sync.StatusChanged += Connected;
        }
        var list = new StackPanel { Spacing = 5 };
        foreach (var m in Workspace.Members)
        {
            Control role = owner && m.Id != Workspace.Me
                ? Ui.Choice([("Owner", Roles.Owner), ("Can edit", Roles.Editor), ("Can view", Roles.Viewer)], m.Role, async r => { if (await Try(message, () => sync!.Server.SetRole(sync.WorkspaceId, m.Id, r))) { await sync!.Sync(); again(); } })
                : Ui.Text(m.Role switch { Roles.Owner => "Owner", Roles.Editor => "Can edit", _ => "Can view" }, 13, Look.Muted);
            var remove = Ui.IconButton("close", "Remove " + m.Name, () => Confirm($"Remove {m.Name}?", $"{m.Name} loses access to this workspace. Pages and comments stay.", "Remove", async () => { if (await Try(message, () => sync!.Server.Remove(sync.WorkspaceId, m.Id))) { await sync!.Sync(); again(); } }), 13);
            remove.IsVisible = owner && m.Id != Workspace.Me;
            list.Children.Add(Ui.Spread(Ui.Row(9, Ui.Avatar(m.Name, 28), Ui.Column(0, Ui.Text(m.Name + (m.Id == Workspace.Me ? " (you)" : ""), 13.5, weight: FontWeight.Medium), Ui.Text(m.Email, 12, Look.Faint))), role, remove));
        }
        var result = Ui.Input("", "Invitation").With(t => (t.IsReadOnly, t.IsVisible, t.AcceptsReturn, t.TextWrapping) = (true, false, true, TextWrapping.Wrap));
        string inviteRole = Roles.Editor;
        var invite = Ui.Row(8, Ui.Choice([("Can edit", Roles.Editor), ("Can view", Roles.Viewer), ("Owner", Roles.Owner)], inviteRole, r => inviteRole = r), Ui.TextButton("Create invitation", async () => await Try(message, async () =>
        {
            var i = await sync!.Server.Invite(sync.WorkspaceId, inviteRole);
            result.Text = $"Join “{Place.Name}” in Tessera:\nServer: {Place.Server}\nCode: {i.Code}\nValid once, until {i.Expires.ToLocalTime():d MMM yyyy}.";
            result.IsVisible = true;
            if (Top?.Clipboard is { } c) await c.SetTextAsync(result.Text);
            Toast("Invitation copied. Send it to the person you want to invite.");
        }), "plus", style: "primary"));
        invite.IsVisible = owner;
        return Ui.Column(12, Setting("Server", $"{Place.Server}\n{Place.Email} · {sync?.Status}", Ui.TextButton(sync?.Online == true ? "Sync now" : "Sign in again", async () => { if (sync?.Online == true) { await sync.Sync(); again(); } else { close(); ShowConnect(again: true); } }, style: "card").With(b => b.Padding = new(12, 6))),
            Ui.Text("Members", 13, Look.Muted, FontWeight.Medium), list, invite, result, message);
    }

    /// <summary>Signs in to a server and then opens, creates or shares a workspace there.</summary>
    public void ShowConnect(bool share = false, bool again = false)
    {
        Action close = null!;
        var known = again ? Place : Config.Places.FirstOrDefault(p => p.Server is not null);
        var message = Ui.Wrapped("", 12.5);
        var body = new StackPanel { Spacing = 9 };
        bool create = false;

        void SignIn()
        {
            body.Children.Clear();
            var address = Ui.Input(known?.Server ?? "", "notes.example.org or 192.168.1.20:7420");
            var (email, name, password, code) = (Ui.Input(known?.Email ?? "", "Email"), Ui.Input("", "Your name"), Ui.Input("", create ? "Password, at least 10 characters" : "Password", password: true), Ui.Input("", "Setup code or invitation code"));
            void Field(string label, Control c) => body.Children.Add(Ui.Column(3, Ui.Text(label, 12, Look.Muted), c));
            TextInputOptions.SetContentType(address, TextInputContentType.Url);
            TextInputOptions.SetContentType(email, TextInputContentType.Email);
            TextInputOptions.SetContentType(password, TextInputContentType.Password);
            Field("Server address", address);
            if (create) { Field("Code", code); body.Children.Add(Ui.Wrapped("The server shows a setup code when it starts for the first time. Everybody else gets an invitation code from an owner.", 12, Look.Faint)); Field("Name", name); }
            Field("Email", email);
            Field("Password", password);
            async void Go() => await Try(message, async () =>
            {
                string url = Server.Normalize(address.Text ?? "");
                if (new Uri(url) is { Scheme: "http" } u && !Server.IsLocal(u.Host)) throw new ServerException(0, "This address is not encrypted, so others could read your password. Use an https:// address.");
                using var anonymous = new Server(url);
                var s = create ? await anonymous.Register(new(email.Text ?? "", name.Text ?? "", password.Text ?? "", code.Text ?? "")) : await anonymous.Login(new(email.Text ?? "", password.Text ?? ""));
                // Other workspaces on the same server use the new sign-in as well.
                foreach (var p in Config.Places.Where(p => p.Server == url && p.UserId == s.User.Id)) p.Token = s.Token;
                Config.Save();
                if (Vault.Seal(s.Token) is null) Toast("This device has no protected storage for your sign-in. Tessera does not save it and asks for it again at the next start.");
                if (Place.Server == url && Place.UserId == s.User.Id) StartSync();
                await Choose(url, s);
            });
            password.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Go(); } };
            body.Children.Add(Ui.Row(8, Ui.TextButton(create ? "Create account" : "Sign in", Go, style: "primary"), Ui.TextButton(create ? "I have an account" : "I have a code", () => { create = !create; message.Text = ""; SignIn(); }, color: Look.Accent)));
        }

        async Task Choose(string url, Session s)
        {
            if (again) { close(); Toast("Signed in"); return; }
            var server = new Server(url, s.Token);
            var me = await server.Me();
            body.Children.Clear();
            // The folder name is made here and never taken from the server, which could otherwise point it anywhere.
            Place At(string id, string title) => new() { Folder = Ids.New(), Name = title, Server = url, RemoteId = id, UserId = s.User.Id, Email = s.User.Email, Token = s.Token };
            void Use(WorkspaceInfo w)
            {
                var p = Config.Places.FirstOrDefault(p => p.RemoteId == w.Id && p.Server == url);
                if (p is null) Config.Places.Add(p = At(w.Id, w.Name));
                close();
                if (p != Place) OpenPlace(p);
            }
            if (share && Place.Server is null)
            {
                body.Children.Add(Ui.Wrapped($"“{Place.Name}” with all its pages is copied to {new Uri(url).Host}. Afterwards you can invite others.", 13.5));
                body.Children.Add(Ui.TextButton("Share this workspace", async () => await Try(message, async () =>
                {
                    FlushEditors();
                    var w = await server.Create(new NewWorkspace(Ids.New(), Place.Name));
                    Workspace.ResetSync();
                    (Place.Server, Place.RemoteId, Place.UserId, Place.Email, Place.Token) = (url, w.Id, s.User.Id, s.User.Email, s.Token);
                    Config.Save();
                    StartSync();
                    close();
                    await Sync!.Sync();
                    ShowSettings("Team");
                }), "cloud", style: "primary").With(b => b.HorizontalAlignment = HorizontalAlignment.Left));
                return;
            }
            if (me.Workspaces.Count > 0) body.Children.Add(Ui.Text("Your workspaces on this server", 12.5, Look.Muted));
            foreach (var w in me.Workspaces) body.Children.Add(Ui.Button(Ui.Row(9, Ui.Icon("cloud"), Ui.Text(w.Name, 14, weight: FontWeight.Medium), Ui.Text(w.Members.Count == 1 ? "1 member" : $"{w.Members.Count} members", 12, Look.Faint)), () => Use(w), w.Name, "cardlike").With(b => b.HorizontalAlignment = HorizontalAlignment.Stretch));
            body.Children.Add(Ui.Separator());
            var code = Ui.Input("", "Invitation code", enter: async t => await Try(message, async () => Use(await server.Join(t))));
            var fresh = Ui.Input("", "Name of a new workspace", enter: async t => await Try(message, async () => Use(await server.Create(new NewWorkspace(Ids.New(), t)))));
            body.Children.Add(Ui.Wrapped("Join with a code, or start a new workspace. Press Enter to confirm.", 12.5, Look.Muted));
            body.Children.Add(code);
            body.Children.Add(fresh);
        }

        SignIn();
        close = Dialog(Ui.Column(14, Heading(share ? "Share through your server" : "Connect to a server"), body, message), 460);
    }
}
