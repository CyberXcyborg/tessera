using System.Globalization;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.TextInput;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Threading;
using Avalonia.Utilities;
using Tessera.Model;
using Tessera.Storage;
using Tessera.Sync;
using Tessera.UI;

namespace Tessera.Editor;

/// <summary>Edits one piece of formatted text. Knows nothing about blocks; its owner sees every key first.</summary>
public sealed class RichEdit : Control
{
    public RichText Doc { get; private set; } = new();
    public FontFamily Font { get; set; } = Ui.Sans;
    public double Size { get; set; } = 15;
    public FontWeight Weight { get; set; } = FontWeight.Normal;
    public double LineHeight { get; set; } = 1.55;
    public IBrush Color { get; set; } = Look.Text;
    public bool Struck { get; set; }
    public string Placeholder { get; set; } = "";
    public bool PlaceholderAlways { get; set; }
    public bool ReadOnly { get; set; }
    public bool Plain { get; set; }
    /// <summary>Extra colouring, used for code.</summary>
    public Func<string, IEnumerable<(int Start, int End, IBrush Color)>>? Colorize { get; set; }
    public string? Find { get; set; }

    /// <summary>Sees keys before the text does; returns true when it used the key.</summary>
    public Func<RichEdit, KeyEventArgs, bool>? Intercept { get; set; }
    /// <summary>Before the text changes. True while plain typing goes on.</summary>
    public event Action<RichEdit, bool>? Changing;
    public event Action<RichEdit>? Changed;
    public event Action<RichEdit, string>? Typed;
    public event Action<RichEdit>? SelectionChanged;
    /// <summary>The mouse was dragged out of this text while selecting; the point is relative to this control.</summary>
    public event Action<RichEdit, PointerEventArgs>? DraggedOut;
    public event Action<RichEdit, Mark>? LinkClicked;
    /// <summary>Pasted text with several lines, or anything else the owner should turn into blocks. Returns true when handled.</summary>
    public Func<RichEdit, string, bool>? Pasting { get; set; }

    static (string Plain, RichText Rich)? _copied;
    static readonly DispatcherTimer Blink = new() { Interval = TimeSpan.FromMilliseconds(530) };

    TextLayout? _layout;
    double _width = double.NaN, _wantedX = double.NaN;
    string _preedit = "";
    bool _caretOn, _selecting, _moved;
    readonly Dictionary<MarkKind, bool> _next = [];
    /// <summary>What the on-screen keyboard took out last. It replaces the whole word for every letter.</summary>
    (int At, RichText Text)? _cut;
    Point _touched;
    readonly ImeClient _ime;

    public int Caret { get; private set; }
    public int Anchor { get; private set; }
    public int Start => Math.Min(Caret, Anchor);
    public int End => Math.Max(Caret, Anchor);
    public bool HasSelection => Caret != Anchor;

    public RichEdit()
    {
        Focusable = true;
        Cursor = new Cursor(StandardCursorType.Ibeam);
        _ime = new ImeClient(this);
        AddHandler(TextInputMethodClientRequestedEvent, (_, e) =>
        {
            if (ReadOnly) return;
            TextInputOptions.SetMultiline(this, true);
            TextInputOptions.SetAutoCapitalization(this, !Plain);
            TextInputOptions.SetShowSuggestions(this, !Plain);
            e.Client = _ime;
        });
        Tapped += OnTapped;
        DoubleTapped += (_, e) => { if (e.Pointer.Type == PointerType.Touch) SelectWord(At(e.GetPosition(this))); };
        Holding += (_, e) =>
        {
            if (e.PointerType != PointerType.Touch || e.HoldingState != HoldingState.Started) return;
            // Holding selects a word; moving on from there, without lifting the finger, selects more.
            e.Handled = true;
            Focus();
            SelectWord(At(_touched));
            _selecting = HasSelection;
        };
    }

    void SelectWord(int at)
    {
        int from = Word(Math.Min(at + 1, Doc.Length), -1);
        Select(from, Math.Max(from, Word(from, 1)));
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);
    sealed class Peer(RichEdit owner) : ControlAutomationPeer(owner), Avalonia.Automation.Provider.IValueProvider
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Edit;
        protected override string? GetNameCore() => owner.Placeholder.Length > 0 ? owner.Placeholder : "Text";
        public bool IsReadOnly => owner.ReadOnly;
        public string? Value => owner.Doc.Text;
        public void SetValue(string? value) { if (!owner.ReadOnly) { owner.SelectAll(); owner.Replace(value ?? ""); } }
    }

    public void SetDoc(RichText doc)
    {
        // Somebody else changed another line: a keyboard on the screen must not lose the word it is in the middle of.
        var old = Doc.Text;
        Doc = doc;
        if (doc.Text == old) { Refresh(); return; }
        (Caret, Anchor) = (Merge.Caret(old, doc.Text, Caret), Merge.Caret(old, doc.Text, Anchor));
        _cut = null;
        Refresh();
        KeyboardStartsOver();
    }

    /// <summary>Call after the program itself changed the text, or a keyboard on the screen goes on with a word that is no longer there.</summary>
    public void KeyboardStartsOver() { if (Ui.Touch && IsFocused) _ime.StartOver(); }

    public void Refresh()
    {
        _layout?.Dispose();
        _layout = null;
        InvalidateMeasure();
        InvalidateVisual();
    }

    // ---- layout and drawing

    TextLayout Layout_(double width)
    {
        if (_layout is not null && _width == width) return _layout;
        _layout?.Dispose();
        _width = width;
        string text = Doc.Text;
        var doc = Doc;
        if (_preedit.Length > 0)
        {
            doc = Doc.Clone();
            doc.Insert(Caret, _preedit);
            doc.Add(MarkKind.Underline, Caret, Caret + _preedit.Length);
            text = doc.Text;
        }
        var face = new Typeface(Font, FontStyle.Normal, Weight);
        return _layout = new TextLayout(text, face, Size, Color, TextAlignment.Left, TextWrapping.Wrap, TextTrimming.None,
            Struck ? TextDecorations.Strikethrough : null, FlowDirection.LeftToRight, width, double.PositiveInfinity, Math.Round(Size * LineHeight), 0, 0, null, Spans(doc));
    }

    List<ValueSpan<TextRunProperties>> Spans(RichText doc)
    {
        var colors = Colorize?.Invoke(doc.Text).ToList() ?? [];
        var found = new List<(int Start, int End)>();
        if (Find is { Length: > 0 } f)
            for (int i = 0; (i = doc.Text.IndexOf(f, i, StringComparison.CurrentCultureIgnoreCase)) >= 0; i += f.Length) found.Add((i, Math.Min(i + f.Length, doc.Length)));
        if (doc.Marks.Count == 0 && colors.Count == 0 && found.Count == 0) return [];
        var cuts = doc.Marks.SelectMany(m => new[] { m.Start, m.End }).Concat(colors.SelectMany(c => new[] { c.Start, c.End })).Concat(found.SelectMany(c => new[] { c.Start, c.End }))
            .Append(0).Append(doc.Length).Distinct().Order().ToList();
        var result = new List<ValueSpan<TextRunProperties>>();
        for (int i = 0; i + 1 < cuts.Count; i++)
        {
            int a = cuts[i], b = cuts[i + 1];
            var marks = doc.Marks.Where(m => m.Start <= a && m.End >= b).ToList();
            Mark? Get(MarkKind k) => marks.FirstOrDefault(m => m.Kind == k);
            var color = colors.FirstOrDefault(c => c.Start <= a && c.End >= b).Color;
            bool hit = found.Any(x => x.Start <= a && x.End >= b);
            if (marks.Count == 0 && color is null && !hit) continue;
            bool code = Get(MarkKind.Code) is not null, link = Get(MarkKind.Link) is not null, page = Get(MarkKind.Page) is not null;
            var lines = new TextDecorationCollection();
            if (Struck || Get(MarkKind.Strike) is not null) lines.AddRange(TextDecorations.Strikethrough);
            if (link || page || Get(MarkKind.Underline) is not null) lines.AddRange(TextDecorations.Underline);
            result.Add(new(a, b - a, new GenericTextRunProperties(
                new Typeface(code ? Ui.Mono : Font, Get(MarkKind.Italic) is null ? FontStyle.Normal : FontStyle.Italic, Get(MarkKind.Bold) is null && !page ? Weight : (FontWeight)Math.Max((int)Weight, page ? 500 : 700)),
                code ? Size * 0.9 : Size, lines.Count > 0 ? lines : null,
                color ?? (code ? Look.CodeText : link ? Look.Accent : Get(MarkKind.Color) is { } c ? Palette.Text(c.Value) : Color),
                hit ? Look.Found : code ? Look.CodeBack : Get(MarkKind.Highlight) is { } h ? Palette.Back(h.Value) : null)));
        }
        return result;
    }

    protected override Size MeasureOverride(Size available)
    {
        var l = Layout_(available.Width);
        return new Size(double.IsInfinity(available.Width) ? l.WidthIncludingTrailingWhitespace + 2 : Math.Min(available.Width, l.WidthIncludingTrailingWhitespace + 2), Math.Ceiling(l.Height));
    }

    protected override Size ArrangeOverride(Size final)
    {
        Layout_(final.Width);
        return final;
    }

    TextLayout Current => Layout_(double.IsNaN(_width) ? Math.Max(1, Bounds.Width) : _width);
    public Rect CaretRect(int at)
    {
        var r = Current.HitTestTextPosition(Math.Clamp(at, 0, Doc.Length + _preedit.Length));
        return new Rect(r.X, r.Y, 1.5, r.Height > 0 ? r.Height : Size * LineHeight);
    }

    public override void Render(DrawingContext g)
    {
        var l = Current;
        g.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size)); // the whole area takes clicks
        if (HasSelection) foreach (var r in l.HitTestTextRange(Start, End - Start)) g.FillRectangle(Look.Selection, r);
        l.Draw(g, default);
        if (Doc.Length == 0 && _preedit.Length == 0 && Placeholder.Length > 0 && (IsFocused || PlaceholderAlways))
        {
            using var hint = new TextLayout(Placeholder, new Typeface(Font, FontStyle.Normal, Weight), Size, Look.Faint, TextAlignment.Left, TextWrapping.NoWrap, TextTrimming.CharacterEllipsis,
                null, FlowDirection.LeftToRight, Math.Max(1, Bounds.Width), double.PositiveInfinity, Math.Round(Size * LineHeight), 0, 1, null, null);
            hint.Draw(g, default);
        }
        if (IsFocused && _caretOn && !ReadOnly) g.FillRectangle(Look.Text, CaretRect(Caret + _preedit.Length).Deflate(new Thickness(0, 2)));
    }

    // ---- focus

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        _caretOn = true;
        Blink.Tick += OnBlink;
        Blink.Start();
        InvalidateVisual();
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        Blink.Tick -= OnBlink;
        _preedit = "";
        _next.Clear();
        Refresh();
    }

    void OnBlink(object? s, EventArgs e) { _caretOn = !_caretOn; InvalidateVisual(); }

    // ---- selection

    public void Select(int anchor, int caret, bool keepColumn = false)
    {
        (Anchor, Caret) = (Math.Clamp(anchor, 0, Doc.Length), Math.Clamp(caret, 0, Doc.Length));
        if (!keepColumn) _wantedX = double.NaN;
        _next.Clear();
        _cut = null;
        _caretOn = true;
        if (IsFocused) { Blink.Stop(); Blink.Start(); }
        InvalidateVisual();
        _ime.Moved();
        ShowCaret();
        SelectionChanged?.Invoke(this);
    }

    /// <summary>Scrolls to the caret.</summary>
    public void ShowCaret() { if (IsFocused && Bounds.Width > 0) this.BringIntoView(CaretRect(Caret).Inflate(new Thickness(0, 12))); }

    public void SelectAll() => Select(0, Doc.Length);
    void MoveTo(int at, bool extend) => Select(extend ? Anchor : at, at);

    /// <summary>The next position that does not split an emoji or a letter with accents.</summary>
    int Step(int from, int dir)
    {
        if (dir > 0) return from >= Doc.Length ? from : from + StringInfo.GetNextTextElementLength(Doc.Text, from);
        int at = 0;
        // Going back needs the start of the previous element; a short stretch before the caret is enough to find it.
        int begin = Math.Max(0, from - 64);
        while (begin > 0 && char.IsLowSurrogate(Doc.Text[begin])) begin--;
        for (int i = begin; i < from; i += StringInfo.GetNextTextElementLength(Doc.Text, i)) at = i;
        return from == 0 ? 0 : at;
    }

    int Word(int from, int dir)
    {
        bool Letter(int i) => char.IsLetterOrDigit(Doc.Text[i]) || Doc.Text[i] == '_';
        int i = from;
        if (dir > 0) { while (i < Doc.Length && !Letter(i)) i++; while (i < Doc.Length && Letter(i)) i++; }
        else { while (i > 0 && !Letter(i - 1)) i--; while (i > 0 && Letter(i - 1)) i--; }
        return i;
    }

    int LineEdge(int from, int dir)
    {
        int line = Current.GetLineIndexFromCharacterIndex(from, false);
        var l = Current.TextLines[Math.Clamp(line, 0, Current.TextLines.Count - 1)];
        int end = l.FirstTextSourceIndex + l.Length - l.NewLineLength;
        return dir < 0 ? l.FirstTextSourceIndex : Math.Min(Doc.Length, l.NewLineLength == 0 && end < Doc.Length && end > 0 && char.IsWhiteSpace(Doc.Text[end - 1]) ? end - 1 : end);
    }

    public int At(Point p)
    {
        var hit = Current.HitTestPoint(p).CharacterHit;
        return Math.Clamp(hit.FirstCharacterIndex + hit.TrailingLength, 0, Doc.Length);
    }

    /// <summary>Moves one line up or down. False at the first or last line, so that the owner can go to the next block.</summary>
    public bool MoveLine(int dir, bool extend)
    {
        var r = CaretRect(Caret);
        double x = double.IsNaN(_wantedX) ? r.X : _wantedX;
        double y = dir < 0 ? r.Top - r.Height / 2 : r.Bottom + r.Height / 2;
        if (y < 0 || y > Current.Height) return false;
        int at = At(new Point(x, y));
        Select(extend ? Anchor : at, at, keepColumn: true);
        _wantedX = x;
        return true;
    }

    public double CaretX => double.IsNaN(_wantedX) ? CaretRect(Caret).X : _wantedX;
    public void EnterAt(double x, bool fromTop)
    {
        int at = At(new Point(x, fromTop ? 2 : Current.Height - 2));
        Focus();
        Select(at, at, keepColumn: true);
        _wantedX = x;
    }

    // ---- editing

    public void Replace(string text, bool typing = false) => Replace(new RichText(text), typing);

    public void Replace(RichText text, bool typing = false)
    {
        if (ReadOnly) return;
        Changing?.Invoke(this, typing && (Ui.Touch || !HasSelection));
        int at = Start;
        Doc.Delete(at, End - at);
        if (text.Marks.Count == 0) Doc.Insert(at, text.Text); else Doc.Insert(at, text);
        foreach (var (kind, on) in _next) { if (on) Doc.Add(kind, at, at + text.Length); else Doc.Remove(kind, at, at + text.Length); }
        Refresh();
        Select(at + text.Length, at + text.Length);
        Changed?.Invoke(this);
    }

    void DeleteTo(int at)
    {
        if (!HasSelection) Anchor = at;
        if (HasSelection) Replace("", typing: true);
    }

    /// <summary>Whether the selection, or what is typed next, has this format.</summary>
    public bool IsOn(MarkKind kind) => HasSelection ? Doc.Has(kind, Start, End) : _next.TryGetValue(kind, out var on) ? on : Caret > 0 && Doc.Has(kind, Caret - 1, Caret);

    public void Format(MarkKind kind, string? value = null)
    {
        if (ReadOnly || Plain) return;
        if (!HasSelection)
        {
            if (kind is MarkKind.Bold or MarkKind.Italic or MarkKind.Underline or MarkKind.Strike or MarkKind.Code)
                _next[kind] = !IsOn(kind);
            return;
        }
        Changing?.Invoke(this, false);
        if (kind is MarkKind.Link or MarkKind.Color or MarkKind.Highlight)
        {
            if (string.IsNullOrEmpty(value)) Doc.Remove(kind, Start, End); else Doc.Add(kind, Start, End, value);
        }
        else Doc.Toggle(kind, Start, End);
        Refresh();
        Changed?.Invoke(this);
        SelectionChanged?.Invoke(this);
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        base.OnTextInput(e);
        if (Ui.Touch && e.Text?.IndexOf('\n') is >= 0 and var at)
        {
            // The Enter key on the screen arrives as text.
            e.Handled = true;
            if (at > 0) TypeOnScreen(e.Text[..at]);
            Dispatcher.UIThread.Post(() => RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Key.Enter, Source = this }));
            return;
        }
        var text = string.Concat((e.Text ?? "").Where(c => !char.IsControl(c)));
        if (e.Handled || ReadOnly || text.Length == 0) return;
        e.Handled = true;
        _preedit = "";
        if (Ui.Touch) { TypeOnScreen(text); return; }
        Replace(text, typing: true);
        Typed?.Invoke(this, text);
    }

    /// <summary>Puts back what the keyboard only repeats, so that its formatting stays, and types the rest.</summary>
    void TypeOnScreen(string text)
    {
        if (ReadOnly) return;
        int at = Caret;
        if (_cut is { } cut && cut.At == at && !HasSelection)
        {
            string old = cut.Text.Text;
            var next = _next.ToList();
            int same = 0, tail = 0;
            while (same < old.Length && same < text.Length && old[same] == text[same]) same++;
            while (tail < old.Length - same && tail < text.Length - same && old[^(tail + 1)] == text[^(tail + 1)]) tail++;
            Doc.Insert(at, cut.Text);
            Refresh();
            Select(at + same, at + old.Length - tail);
            foreach (var (kind, on) in next) _next[kind] = on;
            string fresh = text[same..^tail];
            Replace(fresh, typing: true);
            if (tail > 0) Select(at + text.Length, at + text.Length);
            if (fresh.Length > 0) Typed?.Invoke(this, fresh);
            return;
        }
        Replace(text, typing: true);
        Typed?.Invoke(this, text);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || _preedit.Length > 0) return;
        if (Ui.Touch && e.Is(Key.Delete))
        {
            e.Handled = true;
            if (HasSelection)
            {
                var (cut, next) = ((Start, Doc.Slice(Start, End - Start)), _next.ToList());
                Replace("", typing: true);
                _cut = cut;
                foreach (var (kind, on) in next) _next[kind] = on;
                return;
            }
            // Posted, because the keyboard still moves the caret of this text afterwards.
            if (_ime.BeforeStart) Dispatcher.UIThread.Post(() => RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Key.Back, Source = this }));
            return;
        }
        if (Intercept?.Invoke(this, e) == true || Handle(e)) e.Handled = true;
    }

    bool Handle(KeyEventArgs e)
    {
        bool mac = OperatingSystem.IsMacOS(), shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var mods = e.KeyModifiers & ~KeyModifiers.Shift;
        bool cmd = mods == Keys.Cmd, word = mods == (mac ? KeyModifiers.Alt : KeyModifiers.Control), none = mods == KeyModifiers.None;
        switch (e.Key)
        {
            case Key.Left when none: MoveTo(HasSelection && !shift ? Start : Step(Caret, -1), shift); return true;
            case Key.Right when none: MoveTo(HasSelection && !shift ? End : Step(Caret, 1), shift); return true;
            case Key.Left when word: MoveTo(Word(Caret, -1), shift); return true;
            case Key.Right when word: MoveTo(Word(Caret, 1), shift); return true;
            case Key.Left when mac && cmd: case Key.Home when none: MoveTo(LineEdge(Caret, -1), shift); return true;
            case Key.Right when mac && cmd: case Key.End when none: MoveTo(LineEdge(Caret, 1), shift); return true;
            case Key.Up when none: if (!MoveLine(-1, shift)) MoveTo(0, shift); return true;
            case Key.Down when none: if (!MoveLine(1, shift)) MoveTo(Doc.Length, shift); return true;
            case Key.Back when none: DeleteTo(Step(Caret, -1)); return true;
            case Key.Back when word: DeleteTo(Word(Caret, -1)); return true;
            case Key.Back when mac && cmd: DeleteTo(LineEdge(Caret, -1)); return true;
            case Key.Delete when none: DeleteTo(Step(Caret, 1)); return true;
            case Key.Delete when word: DeleteTo(Word(Caret, 1)); return true;
            case Key.Enter when none: Replace("\n"); return true;
            case Key.A when cmd: SelectAll(); return true;
            case Key.C when cmd: Copy(); return true;
            case Key.X when cmd: Copy(); if (HasSelection) Replace(""); return true;
            case Key.V when cmd: Paste(plain: shift); return true;
            case Key.B when cmd: Format(MarkKind.Bold); return true;
            case Key.I when cmd: Format(MarkKind.Italic); return true;
            case Key.U when cmd: Format(MarkKind.Underline); return true;
            case Key.E when cmd: Format(MarkKind.Code); return true;
            case Key.S when cmd && shift: Format(MarkKind.Strike); return true;
        }
        return false;
    }

    public async void Copy()
    {
        if (!HasSelection || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        var part = Doc.Slice(Start, End - Start);
        _copied = (part.Text, part);
        await clipboard.SetTextAsync(part.Text);
    }

    public async void Paste(bool plain)
    {
        if (ReadOnly || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        var text = (await clipboard.TryGetTextAsync())?.ReplaceLineEndings("\n");
        if (string.IsNullOrEmpty(text)) { Pasting?.Invoke(this, ""); return; }
        if (!plain && !Plain)
        {
            if (_copied is { } c && c.Plain == text) { Replace(c.Rich.Clone()); return; }
            if (HasSelection && !text.Contains('\n') && Uri.TryCreate(text.Trim(), UriKind.Absolute, out var u) && u.Scheme is "http" or "https") { Format(MarkKind.Link, text.Trim()); return; }
            if (Pasting?.Invoke(this, text) == true) return;
            var rich = Markdown.ParseInline(text);
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(rich.Text, @"https?://[^\s<>""]+[^\s<>"".,;:!?)]"))
                if (rich.At(m.Index, MarkKind.Link, MarkKind.Page, MarkKind.Code) is null) rich.Add(MarkKind.Link, m.Index, m.Index + m.Length, m.Value);
            Replace(rich);
        }
        else Replace(text);
    }

    // ---- mouse and fingers

    void OnTapped(object? sender, TappedEventArgs e)
    {
        if (e.Pointer.Type != PointerType.Touch) return;
        var p = e.GetPosition(this);
        e.Handled = true;
        if (LinkAt(p) is { } link) { LinkClicked?.Invoke(this, link); return; }
        if (ReadOnly) return;
        bool again = IsFocused;
        Focus();
        MoveTo(At(p), false);
        if (again) _ime.OpenKeyboard();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (e.Pointer.Type == PointerType.Touch) { (_touched, _selecting) = (e.GetPosition(this), false); return; } // may become scrolling
        e.Handled = true;
        Focus();
        int at = At(e.GetPosition(this));
        _moved = false;
        if (e.ClickCount == 2) SelectWord(at);
        else if (e.ClickCount >= 3) SelectAll();
        else MoveTo(at, e.KeyModifiers.HasFlag(KeyModifiers.Shift));
        _selecting = e.ClickCount == 1;
        e.Pointer.Capture(this);
    }

    Mark? LinkAt(Point p)
    {
        if (Doc.Marks.Count == 0 || !new Rect(Bounds.Size).Contains(p)) return null;
        var hit = Current.HitTestPoint(p);
        return hit.IsInside ? Doc.At(hit.CharacterHit.FirstCharacterIndex, MarkKind.Link, MarkKind.Page) : null;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var p = e.GetPosition(this);
        if (!_selecting)
        {
            if (e.Pointer.Type != PointerType.Touch) Cursor = new Cursor(LinkAt(p) is null ? StandardCursorType.Ibeam : StandardCursorType.Hand);
            return;
        }
        if (e.Pointer.Type == PointerType.Touch) e.PreventGestureRecognition();
        else if (p.Y < -4 || p.Y > Bounds.Height + 4) { _moved = true; DraggedOut?.Invoke(this, e); return; }
        int at = At(p);
        if (at != Caret) { _moved = true; MoveTo(at, true); }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (e.Pointer.Type == PointerType.Touch) { _selecting = false; return; }
        bool click = _selecting && !_moved && !HasSelection;
        _selecting = false;
        e.Pointer.Capture(null);
        if (click && LinkAt(e.GetPosition(this)) is { } m) LinkClicked?.Invoke(this, m);
    }

    /// <summary>Connects accents, dead keys and Asian input methods to the text.</summary>
    sealed class ImeClient(RichEdit owner) : TextInputMethodClient
    {
        public override Visual TextViewVisual => owner;
        public override bool SupportsPreedit => true;
        public override bool SupportsSurroundingText => true;
        // Android's keyboards do not report Backspace when nothing is before the caret. A line break that is not in the text gives them
        // something to delete, and deleting it joins the block with the one above.
        static int Lead => Ui.Touch ? 1 : 0;
        /// <summary>The keyboard wants to delete the line break in front of the text.</summary>
        public bool BeforeStart { get; private set; }
        public override string SurroundingText => Ui.Touch ? "\n" + owner.Doc.Text : owner.Doc.Text;
        public override Rect CursorRectangle => owner.CaretRect(owner.Caret);
        public override TextSelection Selection
        {
            get => new(owner.Start + Lead, owner.End + Lead);
            set { BeforeStart = Ui.Touch && value is { Start: 0, End: > 0 }; owner.Select(value.Start - Lead, value.End - Lead); }
        }
        public override void SetPreeditText(string? text) { owner._preedit = owner.ReadOnly ? "" : text ?? ""; owner.Refresh(); }
        public override void ExecuteContextMenuAction(ContextMenuAction action)
        {
            switch (action)
            {
                case ContextMenuAction.SelectAll: owner.SelectAll(); break;
                case ContextMenuAction.Copy: owner.Copy(); break;
                case ContextMenuAction.Cut: owner.Copy(); if (owner.HasSelection) owner.Replace(""); break;
                case ContextMenuAction.Paste: owner.Paste(plain: false); break;
            }
        }
        public void StartOver() => RequestReset();
        public void OpenKeyboard() => RaiseInputPaneActivationRequested();
        public void Moved() { RaiseCursorRectangleChanged(); RaiseSelectionChanged(); }
    }
}
