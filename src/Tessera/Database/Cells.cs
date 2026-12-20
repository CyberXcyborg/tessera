using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Tessera.Editor;
using Tessera.Model;
using Tessera.UI;

namespace Tessera.Database;

/// <summary>Shows and edits single property values; used by every view and by the property list on a row's page.</summary>
public static class Cells
{
    /// <summary>The value as it appears in tables and on cards.</summary>
    public static Control Show(Rows rows, Page row, Property p, double size = 13)
    {
        switch (p.Type)
        {
            case PropType.Select or PropType.Status or PropType.MultiSelect:
                return Tags(Rows.Options(row, p).Select(o => Ui.Tag(o.Name, o.Color, size - 1)));
            case PropType.Relation:
                return Tags(rows.Related(row, p).Select(r => (Control)Ui.Row(3, Ui.PageIcon(r, 13), Ui.Text(r.Name, size).With(t => t.TextDecorations = TextDecorations.Underline))));
            case PropType.Person:
                return Tags(Rows.List(row, p).Select(id => (Control)Ui.Row(4, Ui.Avatar(rows.MemberName(id), 18), Ui.Text(rows.MemberName(id), size))));
            case PropType.Editor when row.Editor is not null:
                return Ui.Row(4, Ui.Avatar(rows.MemberName(row.Editor), 18), Ui.Text(rows.MemberName(row.Editor), size));
            case PropType.Checkbox:
                return Ui.Icon(row.Props.GetValueOrDefault(p.Id) == "1" ? "todo" : "select", 16).With(i => i.IsVisible = row.Props.GetValueOrDefault(p.Id) == "1");
        }
        var text = rows.Text(row, p);
        return Ui.Text(text, size, text.StartsWith('⚠') ? Look.Danger : p.Type is PropType.Url or PropType.Email or PropType.Phone ? Look.Accent : Look.Text)
            .With(t => t.HorizontalAlignment = HorizontalAlignment.Left);
    }

    static WrapPanel Tags(IEnumerable<Control> items)
    {
        var w = new WrapPanel { ItemSpacing = 4, LineSpacing = 4, VerticalAlignment = VerticalAlignment.Center };
        w.Children.AddRange(items);
        return w;
    }

    /// <summary>A cell that shows the value and opens the right editor when used.</summary>
    public static Control Cell(IShell shell, Rows rows, Page row, Property p, Action? changed = null)
    {
        bool locked = rows.Workspace.ReadOnly || rows.Db.Locked;
        if (p.Type == PropType.Checkbox)
        {
            var box = new CheckBox { IsChecked = row.Props.GetValueOrDefault(p.Id) == "1", IsEnabled = !locked, Classes = { "small" }, Margin = new(8, 0) };
            AutomationProperties.SetName(box, p.Name);
            box.IsCheckedChanged += (_, _) => { rows.Set(row, p, box.IsChecked == true ? "1" : ""); changed?.Invoke(); };
            return box;
        }
        var b = new Button { Classes = { "cell" }, Content = Show(rows, row, p), IsEnabled = true };
        AutomationProperties.SetName(b, p.Name);
        void Again() { b.Content = Show(rows, row, p); changed?.Invoke(); }
        b.Click += (_, e) => { e.Handled = true; if (!locked && !p.ReadOnly) Edit(b, shell, rows, row, p, Again); };
        if (p.Type is PropType.Url or PropType.Email or PropType.Phone)
        {
            var open = Ui.IconButton("link", "Open", () => Ui.OpenLink(b, row.Props.GetValueOrDefault(p.Id) is { Length: > 0 } v ? p.Type switch { PropType.Email => "mailto:" + v, PropType.Phone => "tel:" + v, _ => v } : null), 13);
            return Ui.Spread(b, open.With(o => o.Opacity = 0.6)).With(d => d.HorizontalSpacing = 0);
        }
        return b;
    }

    public static void Edit(Control at, IShell shell, Rows rows, Page row, Property p, Action changed)
    {
        void Set(string v) { rows.Set(row, p, v); changed(); }
        string raw = row.Props.GetValueOrDefault(p.Id, "");
        Action close = null!;
        switch (p.Type)
        {
            case PropType.Select or PropType.Status or PropType.MultiSelect: EditOptions(at, rows, row, p, changed); return;
            case PropType.Date: EditDate(at, rows, row, p, changed); return;
            case PropType.Person:
            {
                var list = new StackPanel();
                void Fill()
                {
                    list.Children.Clear();
                    var chosen = Rows.List(row, p);
                    foreach (var m in rows.Workspace.Members)
                        list.Children.Add(Pick(Ui.Row(6, Ui.Avatar(m.Name, 20), Ui.Text(m.Name)), chosen.Contains(m.Id), () => { Set(string.Join(',', chosen.Contains(m.Id) ? chosen.Where(x => x != m.Id) : chosen.Append(m.Id))); Fill(); }));
                    if (rows.Workspace.Members.Count == 0) list.Children.Add(Ui.Wrapped("People appear here once the workspace is shared through a server.", 12.5, Look.Muted).With(t => t.Margin = new(6)));
                }
                Fill();
                Ui.Popup(at, Ui.Scroll(list));
                return;
            }
            case PropType.Relation:
            {
                if (rows.Workspace.Pages.GetValueOrDefault(p.Target ?? "") is not { IsDatabase: true } other) { shell.Toast("Choose the related database in the property's settings first"); return; }
                var list = new StackPanel();
                void Fill(string q)
                {
                    list.Children.Clear();
                    var chosen = Rows.List(row, p);
                    foreach (var r in rows.Workspace.Children(other.Id).Where(r => r.Title.Contains(q, StringComparison.CurrentCultureIgnoreCase)).OrderByDescending(r => chosen.Contains(r.Id)).Take(60))
                        list.Children.Add(Pick(Ui.Row(6, Ui.PageIcon(r), Ui.Text(r.Name)), chosen.Contains(r.Id), () => { Set(string.Join(',', chosen.Contains(r.Id) ? chosen.Where(x => x != r.Id) : chosen.Append(r.Id))); Fill(q); }));
                    if (q.Trim().Length > 0) list.Children.Add(Pick(Ui.Row(6, Ui.Icon("plus"), Ui.Text($"New “{q.Trim()}” in {other.Name}")), false, () => { var r = new Rows(rows.Workspace, other).Add(null, q.Trim()); Set(string.Join(',', chosen.Append(r.Id))); Fill(""); }));
                }
                Fill("");
                Ui.Popup(at, Ui.Column(6, Ui.Input("", $"Search {other.Name}", Fill), Ui.Scroll(list)), 300);
                return;
            }
        }
        bool saved = false;
        void Save(string t)
        {
            if (saved) return;
            saved = true;
            t = t.Trim();
            if (p.Type == PropType.Number && t.Length > 0)
            {
                // Both decimal comma and point are understood.
                if (!double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && !double.TryParse(t, NumberStyles.Any, CultureInfo.CurrentCulture, out n) && !double.TryParse(t.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out n))
                { shell.Toast($"“{t}” is not a number"); return; }
                t = (p.Format == "percent" ? n / 100 : n).ToString("R", CultureInfo.InvariantCulture);
            }
            if (t != (p.Type == PropType.Title ? row.Title : raw)) Set(t);
        }
        string start = p.Type == PropType.Title ? row.Title : p.Type == PropType.Number && p.Format == "percent" && double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var x) ? (x * 100).ToString("0.##########", CultureInfo.InvariantCulture) : raw;
        TextBox input = null!;
        input = Ui.Input(start, p.Name, enter: t => { Save(t); close(); });
        if (p.Type == PropType.Text) (input.TextWrapping, input.MaxHeight) = (TextWrapping.Wrap, 200);
        input.KeyDown += (_, e) => { if (e.Key == Key.Escape) saved = true; };
        close = Ui.Popup(at, new Border { Child = input }, Math.Max(220, at.Bounds.Width), () => Save(input.Text ?? ""));
    }

    public static Button Pick(Control content, bool on, Action run) => Ui.Button(Ui.Spread(content, Ui.Icon("check", 14, Look.Accent).With(c => c.IsVisible = on)), run)
        .With(b => (b.HorizontalAlignment, b.HorizontalContentAlignment) = (HorizontalAlignment.Stretch, HorizontalAlignment.Stretch));

    static void EditOptions(Control at, Rows rows, Page row, Property p, Action changed)
    {
        var list = new StackPanel { Spacing = 1 };
        Action close = null!;
        TextBox input = null!;
        bool many = p.Type == PropType.MultiSelect;
        void Choose(Option o)
        {
            var chosen = Rows.List(row, p);
            bool on = chosen.Contains(o.Id);
            rows.Set(row, p, many ? string.Join(',', on ? chosen.Where(x => x != o.Id) : chosen.Append(o.Id)) : on ? "" : o.Id);
            changed();
            if (many) { input.Text = ""; Fill(""); } else close();
        }
        void Create(string name)
        {
            if (p.Options.FirstOrDefault(o => o.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase)) is { } known) { if (!Rows.List(row, p).Contains(known.Id)) Choose(known); return; }
            var o = new Option { Name = name, Color = Palette.Next(p.Options) };
            p.Options.Add(o);
            rows.Workspace.Save(rows.Db);
            Choose(o);
        }
        void Fill(string q)
        {
            list.Children.Clear();
            var chosen = Rows.List(row, p);
            foreach (var o in p.Options.Where(o => o.Name.Contains(q.Trim(), StringComparison.CurrentCultureIgnoreCase)))
            {
                Button more = null!;
                more = Ui.IconButton("dots", "Change option", () => Ui.Menu(more,
                    [Ui.Item("Rename…", () => Ui.Popup(more, new Border { Child = Ui.Input(o.Name, "Name", enter: t => { if (t.Trim().Length > 0) { o.Name = t.Trim(); rows.Workspace.Save(rows.Db); changed(); Fill(""); } }) })),
                    Ui.Item("Delete", () => { p.Options.Remove(o); rows.Workspace.Save(rows.Db); changed(); Fill(""); }, "trash", danger: true), null,
                    .. Palette.Names.Select(n => new MenuItem { Header = Ui.Tag(char.ToUpper(n[0]) + n[1..], n) }.With(m => m.Click += (_, _) => { o.Color = n; rows.Workspace.Save(rows.Db); changed(); Fill(""); }))]), 13);
                list.Children.Add(Ui.Spread(Pick(Ui.Tag(o.Name, o.Color), chosen.Contains(o.Id), () => Choose(o)), more));
            }
            if (q.Trim().Length > 0 && !p.Options.Any(o => o.Name.Equals(q.Trim(), StringComparison.CurrentCultureIgnoreCase)))
                list.Children.Add(Pick(Ui.Row(6, Ui.Text("Create", 13, Look.Muted), Ui.Tag(q.Trim(), Palette.Next(p.Options))), false, () => Create(q.Trim())));
            if (list.Children.Count == 0) list.Children.Add(Ui.Text("Type to create an option", 12.5, Look.Faint).With(t => t.Margin = new(6)));
        }
        Fill("");
        input = Ui.Input("", "Find or create", Fill, t => { if (t.Trim().Length > 0) Create(t.Trim()); });
        close = Ui.Popup(at, Ui.Column(6, input, Ui.Scroll(list, 280)), 270);
    }

    static void EditDate(Control at, Rows rows, Page row, Property p, Action changed)
    {
        var now = Rows.Dates(row, p);
        DateTime? start = now?.Start, end = now?.End;
        bool time = now?.HasTime ?? false, range = end is not null;
        var calendar = new Avalonia.Controls.Calendar { SelectionMode = range ? CalendarSelectionMode.SingleRange : CalendarSelectionMode.SingleDate, DisplayDate = start ?? DateTime.Today, HorizontalAlignment = HorizontalAlignment.Center, FirstDayOfWeek = CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek };
        var from = new TextBox { PlaceholderText = "09:00", FontSize = 13, Text = time ? start?.ToString("HH:mm") : "" };
        var to = new TextBox { PlaceholderText = "10:00", FontSize = 13, Text = time ? end?.ToString("HH:mm") : "" };
        var times = Ui.Row(6, Ui.Text("From", 12, Look.Muted), from, Ui.Text("to", 12, Look.Muted), to);
        times.IsVisible = time;
        static TimeSpan Clock(TextBox t, TimeSpan other) => TimeSpan.TryParseExact((t.Text ?? "").Trim(), [@"h\:mm", @"hh\:mm"], CultureInfo.InvariantCulture, out var v) ? v : other;
        bool ready = false;
        void Save()
        {
            if (!ready) return;
            var s = start;
            var e = range ? end : null;
            if (s is not null && time) { s = s.Value.Date + Clock(from, default); e = e is { } x ? x.Date + Clock(to, default) : to.Text is { Length: > 0 } ? s.Value.Date + Clock(to, s.Value.TimeOfDay) : null; }
            rows.Set(row, p, s is null ? "" : Rows.DateValue(s.Value, e, time));
            changed();
        }
        if (start is { } d) { if (range) calendar.SelectedDates.AddRange(d.Date, end!.Value.Date); else calendar.SelectedDate = d.Date; }
        calendar.SelectedDatesChanged += (_, _) =>
        {
            if (calendar.SelectedDates.Count == 0) return;
            (start, end) = (calendar.SelectedDates.Min(), range && calendar.SelectedDates.Count > 1 ? calendar.SelectedDates.Max() : null);
            Save();
        };
        from.LostFocus += (_, _) => Save();
        to.LostFocus += (_, _) => Save();
        ToggleSwitch Switch(string name, bool on, Action<bool> set) => new ToggleSwitch { IsChecked = on, OnContent = name, OffContent = name, FontSize = 13 }.With(s => s.IsCheckedChanged += (_, _) => set(s.IsChecked == true));
        var content = Ui.Column(6, calendar,
            Switch("Several days", range, on => { range = on; calendar.SelectionMode = on ? CalendarSelectionMode.SingleRange : CalendarSelectionMode.SingleDate; if (start is { } s2) calendar.SelectedDate = s2.Date; Save(); }),
            Switch("With time", time, on => { time = times.IsVisible = on; Save(); }), times,
            Ui.Row(6, Ui.TextButton("Today", () => { calendar.DisplayDate = DateTime.Today; calendar.SelectedDate = DateTime.Today; }), Ui.TextButton("Clear", () => { start = end = null; Save(); }, "trash")));
        Ui.Popup(at, content, 300, Save);
        ready = true;
    }
}
