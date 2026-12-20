using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tessera.Model;
using Tessera.UI;

namespace Tessera.Editor;

/// <summary>Above the keyboard of a phone: what a computer does with the keyboard, the handle of a block and its menu.</summary>
public sealed class TouchBar : StackPanel
{
    readonly BlockEditor _ed;
    readonly StackPanel _keys = new() { Orientation = Orientation.Horizontal };
    readonly Dictionary<MarkKind, Button> _marks = [];
    bool? _forBlocks;
    bool _waiting;

    public TouchBar(BlockEditor editor)
    {
        _ed = editor;
        IsVisible = false;
        if (editor.SuggestPanel is { } list) Children.Add(list);
        Children.Add(new Border
        {
            Background = Look.Raised, BorderBrush = Look.Line, BorderThickness = new(0, 1, 0, 0),
            Child = new ScrollViewer { Content = _keys, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled },
        });
        // Going from one line to the next first takes the caret away, so the bar waits until things are settled.
        editor.Moved += () => { if (_waiting) return; _waiting = true; Dispatcher.UIThread.Post(() => { _waiting = false; Update(); }); };
    }

    Button Key(Control face, string name, Action run)
    {
        var b = Ui.Button(face, () => { run(); Update(); }, name);
        // The caret has to stay in the text, or the keyboard closes.
        (b.Focusable, b.MinWidth, b.MinHeight, b.HorizontalContentAlignment) = (false, 46, 46, HorizontalAlignment.Center);
        _keys.Children.Add(b);
        return b;
    }
    Button Key(string icon, string name, Action run) => Key(Ui.Icon(icon, 20, Look.Text), name, run);

    void Update()
    {
        if (!this.IsAttachedToVisualTree()) return;
        bool blocks = _ed.Selected.Count > 0;
        IsVisible = !_ed.ReadOnly && (blocks || _ed.Focused is not null);
        if (!IsVisible) return;
        if (_forBlocks != blocks) { _forBlocks = blocks; _keys.Children.Clear(); _marks.Clear(); if (blocks) ForBlocks(); else ForText(); }
        foreach (var (kind, b) in _marks) b.Classes.Set("active", _ed.Focused?.Edit?.IsOn(kind) == true);
    }

    void ForText()
    {
        void Here(Action<BlockRow, RichEdit> run) { if (_ed.Focused is { Edit: { } e } row) run(row, e); }
        void Move(Action<List<Block>> run) => Here((row, e) => { int caret = e.Caret; run([row.Block]); _ed.FocusBlock(row.Block, caret); });
        Key("plus", "Add a block", () => Here((row, _) => _ed.InsertBelow(row.Block)));
        Key("text", "Turn into another block", () => Here((row, _) => _ed.OfferKinds(row)));
        Key("outdent", "Move out", () => Move(b => _ed.Indent(b, false)));
        Key("indent", "Move in", () => Move(b => _ed.Indent(b, true)));
        void Mark(string letter, string name, MarkKind kind, Action<TextBlock> look) => _marks[kind] = Key(Ui.Text(letter, 18).With(look), name, () => Here((_, e) => e.Format(kind)));
        Mark("B", "Bold", MarkKind.Bold, t => t.FontWeight = FontWeight.Bold);
        Mark("I", "Italic", MarkKind.Italic, t => t.FontStyle = FontStyle.Italic);
        Mark("U", "Underline", MarkKind.Underline, t => t.TextDecorations = TextDecorations.Underline);
        Mark("S", "Strike through", MarkKind.Strike, t => t.TextDecorations = TextDecorations.Strikethrough);
        Mark("<>", "Code", MarkKind.Code, t => (t.FontFamily, t.FontSize) = (Ui.Mono, 15));
        Key("raise", "Move up", () => Move(b => _ed.Shift(b, -1)));
        Key("lower", "Move down", () => Move(b => _ed.Shift(b, 1)));
        Key("undo", "Undo", _ed.Undo);
        Key("redo", "Redo", _ed.Redo);
        Key("copy", "Paste", () => Here((_, e) => e.Paste(false))).Content = Ui.Text("Paste", 14);
        Key("dots", "More for this block", () => Here((row, _) => _ed.SelectBlocks([row.Block])));
        Key("down", "Close the keyboard", () => TopLevel.GetTopLevel(this)?.FocusManager?.Focus(null));
    }

    void ForBlocks()
    {
        Button turn = null!, color = null!;
        Key("close", "Done", _ed.ClearSelection);
        Key("trash", "Delete", () => _ed.Delete(_ed.SelectedBlocks));
        Key("copy", "Copy", () => { _ed.Copy(_ed.SelectedBlocks); _ed.Shell.Toast("Copied"); });
        Key("plus", "Duplicate", () => _ed.Duplicate(_ed.SelectedBlocks)).Content = Ui.Text("Duplicate", 14);
        turn = Key("text", "Turn into", () => Ui.Menu(turn, [.. BlockMenu.TurnItems(_ed, _ed.SelectedBlocks)]));
        color = Key("color", "Background", () => Ui.Menu(color, [.. BlockMenu.Colors(_ed, _ed.SelectedBlocks)]));
        Key("outdent", "Move out", () => Again(b => _ed.Indent(b, false)));
        Key("indent", "Move in", () => Again(b => _ed.Indent(b, true)));
        Key("raise", "Move up", () => Again(b => _ed.Shift(b, -1)));
        Key("lower", "Move down", () => Again(b => _ed.Shift(b, 1)));
        Key("move", "Move to page", () => { var b = _ed.SelectedBlocks; PagePicker.Open(this, _ed.Shell, p => _ed.MoveToPage(b, p!), p => !p.IsDatabase && p != _ed.Page); });
        void Again(Action<List<Block>> run) { var b = _ed.SelectedBlocks; run(b); _ed.SelectBlocks(b); }
    }
}
