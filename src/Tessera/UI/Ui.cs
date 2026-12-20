using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Tessera.Model;
using Tessera.Storage;

namespace Tessera.UI;

/// <summary>What pages and databases need from the window around them.</summary>
public interface IShell
{
    Workspace Workspace { get; }
    void Open(Page page, bool newTab = false);
    /// <summary>Shows a page at the side, on top of the current one.</summary>
    void Peek(Page page);
    void Toast(string message, string? action = null, Action? run = null);
    /// <summary>Shows content in the middle of the window; returns the action that closes it.</summary>
    Action Dialog(Control content, double width = 520);
    Canvas DragLayer { get; }
}

public static class Keys
{
    public static readonly KeyModifiers Cmd = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
    public static string Label(string keys) => OperatingSystem.IsMacOS()
        ? keys.Replace("Cmd+", "⌘").Replace("Shift+", "⇧").Replace("Alt+", "⌥") : keys.Replace("Cmd+", "Ctrl+");
    public static bool Is(this KeyEventArgs e, Key key, KeyModifiers mods = KeyModifiers.None) => e.Key == key && e.KeyModifiers == mods;
}

public static class Ui
{
    /// <summary>Fingers instead of a mouse: nothing hovers, and the keyboard is on the screen.</summary>
    public static bool Touch { get; set; } = OperatingSystem.IsAndroid();
    /// <summary>The screen is too small for the sidebar next to the page.</summary>
    public static bool Narrow { get; set; }

    public static readonly FontFamily Sans = new("fonts:Inter#Inter, Noto Color Emoji, Apple Color Emoji, Segoe UI Emoji");
    public static readonly FontFamily Serif = new("Georgia, Charter, Noto Serif, Liberation Serif, DejaVu Serif, serif");
    public static readonly FontFamily Mono = new("Menlo, Cascadia Mono, Consolas, Noto Sans Mono, Liberation Mono, DejaVu Sans Mono, monospace");

    public static T With<T>(this T c, Action<T> set) { set(c); return c; }

    public static TextBlock Text(string s, double size = 13, IBrush? color = null, FontWeight weight = FontWeight.Normal) => new()
    {
        Text = s, FontSize = size, Foreground = color ?? Look.Text, FontWeight = weight, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
    };

    public static TextBlock Wrapped(string s, double size = 13, IBrush? color = null) => Text(s, size, color).With(t => (t.TextWrapping, t.TextTrimming) = (TextWrapping.Wrap, TextTrimming.None));

    public static Control Icon(string name, double size = 16, IBrush? color = null) => new Viewbox
    {
        Width = size, Height = size, IsHitTestVisible = false,
        Child = new Canvas
        {
            Width = 20, Height = 20,
            Children = { new Avalonia.Controls.Shapes.Path { Data = Icons.Get(name), Stroke = color ?? Look.Muted, StrokeThickness = 1.6, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round, Fill = Icons.Filled(name) ? color ?? Look.Muted : null } },
        },
    };

    /// <summary>A page's emoji, or the default symbol for its kind.</summary>
    public static Control PageIcon(Page? p, double size = 16, IBrush? color = null) => p?.Icon is { Length: > 0 } emoji
        ? new TextBlock { Text = emoji, FontSize = size * 0.9, Width = size * 1.2, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontFamily = Sans }
        : Icon(p?.IsDatabase == true ? "database" : "page", size, color).With(c => c.Margin = new(size * 0.1, 0));

    public static Button Button(Control content, Action click, string? name = null, string style = "flat")
    {
        var b = new Button { Content = content, Classes = { style } };
        b.Click += (_, e) => { e.Handled = true; click(); };
        if (name is not null)
        {
            AutomationProperties.SetName(b, name);
            ToolTip.SetTip(b, name);
        }
        return b;
    }

    public static Button IconButton(string icon, string name, Action click, double size = 16, IBrush? color = null, string style = "flat") =>
        Button(Icon(icon, size, color), click, name, style).With(b => b.Padding = new(5));

    public static Button TextButton(string text, Action click, string? icon = null, IBrush? color = null, string style = "flat")
    {
        var label = Text(text, 13, color ?? (style == "primary" ? Look.AccentText : Look.Text));
        return Button(icon is null ? label : Row(6, Icon(icon, 15, color ?? (style == "primary" ? Look.AccentText : null)), label), click, style: style);
    }

    public static StackPanel Row(double gap, params Control[] children) => Stack(Orientation.Horizontal, gap, children);
    public static StackPanel Column(double gap, params Control[] children) => Stack(Orientation.Vertical, gap, children);
    static StackPanel Stack(Orientation o, double gap, Control[] children)
    {
        var p = new StackPanel { Orientation = o, Spacing = gap };
        p.Children.AddRange(children);
        return p;
    }

    /// <summary>The first control fills the free width, the others follow on the right.</summary>
    public static DockPanel Spread(Control fill, params Control[] right)
    {
        var d = new DockPanel { HorizontalSpacing = 6 };
        foreach (var c in right.Reverse()) { DockPanel.SetDock(c, Dock.Right); d.Children.Add(c); }
        d.Children.Add(fill);
        return d;
    }

    public static Control Separator() => new Border { Height = 1, Background = Look.Line, Margin = new(0, 5) };

    public static TextBox Input(string text, string hint = "", Action<string>? changed = null, Action<string>? enter = null, bool password = false)
    {
        var t = new TextBox { Text = text, PlaceholderText = hint, FontSize = 13, PasswordChar = password ? '•' : '\0' };
        AutomationProperties.SetName(t, hint);
        // The box also reports its first text as a change; only real edits count.
        if (changed is not null) t.TextChanged += (_, _) => { if ((t.Text ?? "") != text) changed(text = t.Text ?? ""); };
        if (enter is not null) t.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; enter(t.Text ?? ""); } };
        return t;
    }

    public static ComboBox Choice<T>(IEnumerable<(string Name, T Value)> options, T selected, Action<T> changed)
    {
        var list = options.ToList();
        var box = new ComboBox { ItemsSource = list.Select(o => o.Name).ToList(), SelectedIndex = list.FindIndex(o => Equals(o.Value, selected)), FontSize = 13, MinHeight = 30 };
        box.SelectionChanged += (_, _) => { if (box.SelectedIndex >= 0) changed(list[box.SelectedIndex].Value); };
        return box;
    }

    public static Border Tag(string name, string color, double size = 12) => new()
    {
        Background = Palette.Back(color), CornerRadius = new(4), Padding = new(6, 1), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left,
        Child = Text(name, size, Palette.Text(color)),
    };

    public static Control Avatar(string name, double size = 22) => new Border
    {
        Width = size, Height = size, CornerRadius = new(size / 2), Background = Palette.Text(Palette.Names[1 + Math.Abs(name.Sum(c => c)) % (Palette.Names.Length - 1)]),
        Child = Text(string.Concat(name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(w => char.ToUpper(w[0]))), size * 0.42, Look.Page, FontWeight.SemiBold)
            .With(t => t.HorizontalAlignment = HorizontalAlignment.Center),
    }.With(b => ToolTip.SetTip(b, name));

    // ---- menus and popups

    public static MenuItem Item(string text, Action? run, string? icon = null, string? keys = null, bool danger = false) => new MenuItem
    {
        Header = Spread(Text(text, 13, danger ? Look.Danger : Look.Text), Text(keys is null ? "" : Keys.Label(keys), 11, Look.Faint).With(t => t.Margin = new(24, 0, 0, 0))),
        Icon = icon is null ? null : Icon(icon, 15, danger ? Look.Danger : null), IsEnabled = run is not null,
    }.With(m => { AutomationProperties.SetName(m, text); if (run is not null) m.Click += (_, _) => run(); });

    public static MenuItem Sub(string text, string? icon, IEnumerable<Control> items) =>
        new MenuItem { Header = Text(text), Icon = icon is null ? null : Icon(icon, 15) }.With(m => { foreach (var i in items) m.Items.Add(i); });

    /// <summary>Opens a menu at a control. A null item is a dividing line.</summary>
    public static MenuFlyout Menu(Control at, params Control?[] items)
    {
        var f = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        foreach (var i in items) if (i is not null || f.Items.Count > 0 && f.Items[^1] is not Avalonia.Controls.Separator) f.Items.Add(i ?? new Avalonia.Controls.Separator());
        Database.Flyouts.Open++;
        f.Closed += (_, _) => Database.Flyouts.Open--;
        f.ShowAt(at);
        return f;
    }

    /// <summary>Opens content next to a control and returns the action that closes it.</summary>
    public static Action Popup(Control at, Control content, double width = 260, Action? closed = null, PlacementMode placement = PlacementMode.BottomEdgeAlignedLeft)
    {
        content.Width = TopLevel.GetTopLevel(at) is { } top ? Math.Min(width, top.ClientSize.Width - 44) : width;
        var f = new Flyout { Content = content, Placement = placement };
        f.FlyoutPresenterClasses.Add("card");
        Database.Flyouts.Open++;
        f.Closed += (_, _) => { Database.Flyouts.Open--; closed?.Invoke(); };
        f.ShowAt(at);
        if (!Touch) (content as InputElement ?? at).GetVisualDescendants().OfType<TextBox>().FirstOrDefault()?.With(t => { t.Focus(); t.SelectAll(); });
        return f.Hide;
    }

    public static Control Scroll(Control content, double maxHeight = 320) => new ScrollViewer { Content = content, MaxHeight = maxHeight, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };

    // ---- pictures

    static readonly Dictionary<(string, int), Bitmap> Pictures = [];

    /// <summary>Loads a picture no larger than needed; null when the file is missing or not a picture.</summary>
    public static Bitmap? Picture(string path, int width = 1600)
    {
        if (Pictures.TryGetValue((path, width), out var known)) return known;
        try
        {
            using var f = File.OpenRead(path);
            var b = new Bitmap(f);
            if (b.PixelSize.Width > width) { f.Position = 0; b.Dispose(); b = Bitmap.DecodeToWidth(f, width); }
            if (Pictures.Count > 100) Pictures.Clear();
            return Pictures[(path, width)] = b;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException) { return null; }
    }

    public static Control Cover(Workspace ws, string? cover, double height)
    {
        var border = new Border { Height = height, ClipToBounds = true };
        if (cover?.StartsWith("gradient:") == true) border.Background = Palette.Gradient(cover[9..]);
        else if (cover is not null && Picture(ws.FilePath(cover)) is { } b) border.Child = new Image { Source = b, Stretch = Stretch.UniformToFill };
        else border.Background = Look.Sunken;
        return border;
    }

    /// <summary>The chosen files as paths. Phones hand out streams instead, which are copied to a temporary folder first.</summary>
    public static async Task<List<string>> Paths(IEnumerable<IStorageItem> items)
    {
        var result = new List<string>();
        foreach (var item in items)
            if (item.TryGetLocalPath() is { } path) result.Add(path);
            else if (item is IStorageFile file)
            {
                var copy = System.IO.Path.Combine(Directory.CreateTempSubdirectory("tessera-").FullName, Transfer.Safe(System.IO.Path.GetFileName(file.Name)));
                await using var to = File.Create(copy);
                await using var from = await file.OpenReadAsync();
                await from.CopyToAsync(to);
                result.Add(copy);
            }
        return result;
    }

    /// <summary>Lets the user choose where an export goes: a folder on computers, one ZIP file on phones. Null when cancelled.</summary>
    public static async Task<string?> Export(Visual at, string name, Action<string> write)
    {
        if (TopLevel.GetTopLevel(at)?.StorageProvider is not { } storage) return null;
        if (!Touch)
        {
            if ((await storage.OpenFolderPickerAsync(new() { Title = "Choose a folder for the export" })).FirstOrDefault()?.TryGetLocalPath() is not { } dir) return null;
            write(dir);
            return dir;
        }
        if (await storage.SaveFilePickerAsync(new() { SuggestedFileName = Transfer.Safe(name) + ".zip" }) is not { } target) return null;
        var temp = Directory.CreateTempSubdirectory("tessera-").FullName;
        try
        {
            write(temp);
            await using var to = await target.OpenWriteAsync();
            // The target may be a stream that only goes forward, so the archive is finished on disk first.
            var zip = temp + ".zip";
            System.IO.Compression.ZipFile.CreateFromDirectory(temp, zip);
            await using (var from = File.OpenRead(zip)) await from.CopyToAsync(to);
            File.Delete(zip);
        }
        finally { Directory.Delete(temp, true); }
        return target.Name;
    }

    /// <summary>Opens web and mail addresses in their usual program. Other kinds of address are ignored.</summary>
    public static async void OpenLink(Visual at, string? address)
    {
        if (address is null) return;
        if (!address.Contains(':')) address = "https://" + address;
        if (Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto" or "tel" && TopLevel.GetTopLevel(at) is { } top)
            await top.Launcher.LaunchUriAsync(uri);
    }

    public static string Ago(DateTime utc)
    {
        var t = DateTime.UtcNow - utc;
        return t.TotalMinutes < 1 ? "just now" : t.TotalHours < 1 ? $"{(int)t.TotalMinutes} min ago" : t.TotalDays < 1 ? $"{(int)t.TotalHours} h ago"
            : t.TotalDays < 7 ? $"{(int)t.TotalDays} d ago" : utc.ToLocalTime().ToString("d MMM yyyy");
    }
}

/// <summary>Line icons on a 20 by 20 grid.</summary>
public static class Icons
{
    static readonly Dictionary<string, string> Data = new()
    {
        ["page"] = "M5,2.5 H12 L16,6.5 V17.5 H5 Z M12,2.5 V6.5 H16 M8,10.5 H13 M8,13.5 H13",
        ["database"] = "M3,5.5 A7,2.6 0 1 1 17,5.5 A7,2.6 0 1 1 3,5.5 M3,5.5 V14.5 A7,2.6 0 0 0 17,14.5 V5.5 M3,10 A7,2.6 0 0 0 17,10",
        ["search"] = "M3.5,9 A5.5,5.5 0 1 1 14.5,9 A5.5,5.5 0 1 1 3.5,9 M13,13 L17,17",
        ["plus"] = "M10,4 V16 M4,10 H16",
        ["home"] = "M3,9.5 L10,3.5 L17,9.5 M5,8 V16.5 H15 V8",
        ["star"] = "M10,2.8 L12.2,7.5 L17.3,8.1 L13.5,11.6 L14.5,16.7 L10,14.2 L5.5,16.7 L6.5,11.6 L2.7,8.1 L7.8,7.5 Z",
        ["star-full"] = "M10,2.8 L12.2,7.5 L17.3,8.1 L13.5,11.6 L14.5,16.7 L10,14.2 L5.5,16.7 L6.5,11.6 L2.7,8.1 L7.8,7.5 Z",
        ["trash"] = "M3.5,5.5 H16.5 M8,5.5 V3.5 H12 V5.5 M5,5.5 L6,17 H14 L15,5.5 M8.5,8.5 V14 M11.5,8.5 V14",
        ["settings"] = "M3,6 H8 M12,6 H17 M3,14 H6 M10,14 H17 M8,6 A2,2 0 1 1 12,6 A2,2 0 1 1 8,6 M6,14 A2,2 0 1 1 10,14 A2,2 0 1 1 6,14",
        ["right"] = "M8,5 L13,10 L8,15", ["down"] = "M5,8 L10,13 L15,8", ["back"] = "M12,4.5 L6.5,10 L12,15.5", ["forward"] = "M8,4.5 L13.5,10 L8,15.5",
        ["dots"] = "M4.5,10 H4.6 M10,10 H10.1 M15.5,10 H15.6",
        ["grip"] = "M7.5,4.5 H7.6 M12.5,4.5 H12.6 M7.5,10 H7.6 M12.5,10 H12.6 M7.5,15.5 H7.6 M12.5,15.5 H12.6",
        ["close"] = "M5,5 L15,15 M15,5 L5,15", ["sidebar"] = "M3,4 H17 V16 H3 Z M8,4 V16", ["check"] = "M4,10.5 L8.2,14.5 L16,5.5",
        ["link"] = "M8.5,11.5 A3.4,3.4 0 0 0 13.4,11.6 L16,9 A3.4,3.4 0 0 0 11.1,4.1 L10,5.2 M11.5,8.5 A3.4,3.4 0 0 0 6.6,8.4 L4,11 A3.4,3.4 0 0 0 8.9,15.9 L10,14.8",
        ["image"] = "M3,4 H17 V16 H3 Z M3,13 L7.5,9 L11,12.5 L13,10.5 L17,14 M12.2,7.2 A0.9,0.9 0 1 1 14,7.2 A0.9,0.9 0 1 1 12.2,7.2",
        ["file"] = "M13.5,6 L7.6,11.9 A1.8,1.8 0 0 0 10.2,14.5 L15.7,9 A3.6,3.6 0 0 0 10.6,3.9 L5,9.5 A5.4,5.4 0 0 0 12.6,17.1 L16,13.7",
        ["code"] = "M7,5.5 L2.5,10 L7,14.5 M13,5.5 L17.5,10 L13,14.5", ["quote"] = "M4,4 V16 M8,6.5 H16 M8,10 H16 M8,13.5 H13",
        ["text"] = "M4,5 H16 M10,5 V16", ["h1"] = "M3,4.5 V15.5 M10,4.5 V15.5 M3,10 H10 M13.5,8.5 L15.5,7 V15.5", ["h2"] = "M3,4.5 V15.5 M9.5,4.5 V15.5 M3,10 H9.5 M13,9 A2,2 0 1 1 16.5,10.5 L13,15.5 H17",
        ["h3"] = "M3,4.5 V15.5 M9.5,4.5 V15.5 M3,10 H9.5 M13,7.5 H17 L14.8,10.5 A2.5,2.5 0 1 1 12.8,14.5",
        ["bullet"] = "M4,5.5 H4.1 M4,10 H4.1 M4,14.5 H4.1 M8,5.5 H16.5 M8,10 H16.5 M8,14.5 H16.5", ["number"] = "M3,4 L4.3,3.5 V7.5 M3,12.2 A1.1,1.1 0 1 1 5,13 L3,16 H5.4 M9,5.5 H17 M9,14.5 H17",
        ["todo"] = "M3.5,3.5 H16.5 V16.5 H3.5 Z M6.5,10 L9,12.5 L13.5,7.5", ["toggle"] = "M4,5 L8,8 L4,11 Z M11,8 H17 M6,15 H17", ["callout"] = "M3,4 H17 V14 H10.5 L7,17 V14 H3 Z",
        ["divider"] = "M3,10 H17", ["contents"] = "M3,5 H17 M6,10 H17 M9,15 H17", ["table"] = "M3,4 H17 V16 H3 Z M3,8 H17 M3,12 H17 M9,4 V16",
        ["columns"] = "M3,4 H8.5 V16 H3 Z M11.5,4 H17 V16 H11.5 Z", ["board"] = "M3,4 H6.5 V16 H3 Z M8.5,4 H12 V11 H8.5 Z M14,4 H17.5 V13.5 H14 Z", ["list"] = "M3,5 H17 M3,10 H17 M3,15 H17",
        ["gallery"] = "M3,3.5 H9 V9 H3 Z M11,3.5 H17 V9 H11 Z M3,11 H9 V16.5 H3 Z M11,11 H17 V16.5 H11 Z", ["calendar"] = "M3,5 H17 V17 H3 Z M3,9 H17 M7,2.8 V6.5 M13,2.8 V6.5",
        ["timeline"] = "M3,5 H10 M7,10 H15 M5,15 H12", ["chart"] = "M3.5,3 V16.5 H17 M7,13.5 V9.5 M10.5,13.5 V6 M14,13.5 V11", ["filter"] = "M3,5 H17 M6,10 H14 M8.5,15 H11.5",
        ["sort"] = "M6,4 V16 L3.5,13.5 M6,16 L8.5,13.5 M14,16 V4 L11.5,6.5 M14,4 L16.5,6.5", ["eye"] = "M2.5,10 C5,5.5 15,5.5 17.5,10 C15,14.5 5,14.5 2.5,10 Z M8,10 A2,2 0 1 1 12,10 A2,2 0 1 1 8,10",
        ["copy"] = "M7,7 H16.5 V16.5 H7 Z M4.5,13 H3.5 V3.5 H13 V4.5", ["move"] = "M4,10 H16 M12,6 L16,10 L12,14", ["sun"] = "M6.5,10 A3.5,3.5 0 1 1 13.5,10 A3.5,3.5 0 1 1 6.5,10 M10,2 V3.5 M10,16.5 V18 M2,10 H3.5 M16.5,10 H18 M4.4,4.4 L5.4,5.4 M14.6,14.6 L15.6,15.6 M15.6,4.4 L14.6,5.4 M5.4,14.6 L4.4,15.6",
        ["users"] = "M5,7 A2.6,2.6 0 1 1 10.2,7 A2.6,2.6 0 1 1 5,7 M2.5,16 C2.5,11 12.7,11 12.7,16 M12.5,4.6 A2.6,2.6 0 0 1 12.5,9.4 M14.2,11.8 C16.5,12.3 17.5,13.8 17.5,16",
        ["cloud"] = "M6,15.5 A3.7,3.7 0 0 1 5.8,8.2 A4.6,4.6 0 0 1 14.4,8 A3.8,3.8 0 0 1 14.2,15.5 Z", ["comment"] = "M3,4 H17 V14 H10.5 L7,17 V14 H3 Z M6.5,7.5 H13.5 M6.5,10.5 H11",
        ["history"] = "M4,6.5 A7,7 0 1 1 3,10.5 M4,3 V6.5 H7.5 M10,6.5 V10.5 L13,12", ["template"] = "M3,3.5 H17 V7.5 H3 Z M3,10.5 H9 V16.5 H3 Z M12,10.5 H17 M12,13.5 H17 M12,16.5 H15",
        ["export"] = "M10,12.5 V3 M6.5,6 L10,2.8 L13.5,6 M4,11 V16.5 H16 V11", ["import"] = "M10,3 V12.5 M6.5,9.3 L10,12.5 L13.5,9.3 M4,11 V16.5 H16 V11", ["lock"] = "M5,9 H15 V16.5 H5 Z M7,9 V6.5 A3,3 0 0 1 13,6.5 V9",
        ["color"] = "M10,2.8 C13.5,7 15,9.3 15,11.8 A5,5 0 0 1 5,11.8 C5,9.3 6.5,7 10,2.8 Z", ["expand"] = "M11.5,3.5 H16.5 V8.5 M16.5,3.5 L11,9 M8.5,16.5 H3.5 V11.5 M3.5,16.5 L9,11", ["redo"] = "M13,4 L16.5,7.5 L13,11 M16.5,7.5 H8 A4.2,4.2 0 0 0 8,16 H12", ["up"] = "M5,12 L10,7 L15,12", ["raise"] = "M10,16 V4.5 M5.5,9 L10,4.5 L14.5,9", ["lower"] = "M10,4 V15.5 M5.5,11 L10,15.5 L14.5,11",
        ["indent"] = "M3,4.5 H17 M9.5,10 H17 M3,15.5 H17 M3,7.8 L5.8,10 L3,12.2", ["outdent"] = "M3,4.5 H17 M9.5,10 H17 M3,15.5 H17 M5.8,7.8 L3,10 L5.8,12.2", ["undo"] = "M7,4 L3.5,7.5 L7,11 M3.5,7.5 H12 A4.2,4.2 0 0 1 12,16 H8",
        ["hash"] = "M7.5,3.5 L6,16.5 M13.5,3.5 L12,16.5 M3.5,7.5 H16.5 M3,12.5 H16", ["select"] = "M3,10 A7,7 0 1 1 17,10 A7,7 0 1 1 3,10 M7,9 L10,12 L13,9", ["person"] = "M6.8,7 A3.2,3.2 0 1 1 13.2,7 A3.2,3.2 0 1 1 6.8,7 M4,17 C4,11.5 16,11.5 16,17",
        ["mail"] = "M3,5 H17 V15.5 H3 Z M3,6 L10,11.5 L17,6", ["phone"] = "M6,3 H14 V17 H6 Z M9,14.5 H11", ["relation"] = "M5,15 L15,5 M8,5 H15 V12", ["formula"] = "M14.5,4 H6 L11,10 L6,16 H14.5", ["clock"] = "M3,10 A7,7 0 1 1 17,10 A7,7 0 1 1 3,10 M10,6 V10 L13,12",
        ["tessera"] = "M3.5,3.5 H9 V9 H3.5 Z M3.5,11.5 H9 V17 H3.5 Z M11.5,11.5 H17 V17 H11.5 Z M12.8,2.4 L18,4.2 L16.2,9.4 L11,7.6 Z", ["logout"] = "M8,3.5 H3.5 V16.5 H8 M8,10 H17 M13.5,6.5 L17,10 L13.5,13.5",
    };
    static readonly Dictionary<string, Geometry> Parsed = [];
    public static Geometry Get(string name) => Parsed.TryGetValue(name, out var g) ? g : Parsed[name] = Geometry.Parse(Data[name]);
    public static bool Filled(string name) => name is "star-full";
    public static string For(ViewType v) => v.ToString().ToLowerInvariant();
    public static string For(PropType p) => p switch
    {
        PropType.Title or PropType.Text => "text", PropType.Number => "hash", PropType.Select or PropType.Status => "select", PropType.MultiSelect => "bullet", PropType.Date => "calendar",
        PropType.Checkbox => "todo", PropType.Url => "link", PropType.Email => "mail", PropType.Phone => "phone", PropType.Relation => "relation", PropType.Rollup => "search",
        PropType.Formula => "formula", PropType.Person or PropType.Editor => "person", _ => "clock",
    };
}
