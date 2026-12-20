using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tessera.Model;
using Tessera.Storage;
using Tessera.Sync;
using Tessera.UI;

namespace Tessera.Editor;

/// <summary>The content of one page: keeps the blocks, their rows on screen, undo, selection and saving.</summary>
public sealed class BlockEditor : Panel
{
    readonly BlockList _root;
    readonly Canvas _overlay = new() { IsHitTestVisible = false };
    readonly Border _dropLine = new() { Background = Look.Accent, CornerRadius = new(2), IsVisible = false };
    readonly DispatcherTimer _save = new() { Interval = TimeSpan.FromMilliseconds(400) };
    readonly Suggest _suggest;
    readonly FormatBar _bar;
    readonly Dictionary<string, BlockRow> _rows = [];
    bool _unsaved;
    readonly DispatcherTimer _pause = new() { Interval = TimeSpan.FromMilliseconds(600) };
    long _typed;
    /// <summary>While changes of others wait for a pause in typing: what was last saved from here, to tell theirs from ours.</summary>
    string? _behind;

    public IShell Shell { get; }
    public Workspace Ws => Shell.Workspace;
    public Page Page { get; }
    public List<Block> Blocks { get; private set; }
    public bool ReadOnly => Page.Locked || Ws.ReadOnly || Ws.IsTrashed(Page);
    /// <summary>The caret wants to leave the first line upwards, towards the title.</summary>
    public event Action? LeftTop;

    public BlockEditor(IShell shell, Page page)
    {
        (Shell, Page) = (shell, page);
        Blocks = Ws.Content(page.Id);
        Normalize();
        Focusable = true;
        _root = new BlockList(this);
        _overlay.Children.Add(_dropLine);
        _suggest = new Suggest(this);
        _bar = new FormatBar(this);
        Children.Add(_root);
        Children.Add(_overlay);
        Children.Add(_suggest.Popup);
        Children.Add(_bar.Popup);
        _save.Tick += (_, _) => Flush();
        _pause.Tick += (_, _) => CatchUp();
        DragDrop.SetAllowDrop(this, true);
        DragDrop.AddDragOverHandler(this, (_, e) =>
        {
            e.DragEffects = !ReadOnly && e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        });
        DragDrop.AddDropHandler(this, (_, e) =>
        {
            e.Handled = true;
            if (ReadOnly || e.DataTransfer.TryGetFiles() is not { } files) return;
            var at = FindDrop(e.GetPosition(this), null)?.Target;
            AddFiles(files.Select(f => f.TryGetLocalPath()).OfType<string>(), at);
        });
        // Holding a finger on a picture, a divider or another block without text selects it.
        if (Ui.Touch) ContextRequested += (_, e) => { if (e.TryGetPosition(this, out var p) && RowAt(p) is { } row) { e.Handled = true; SelectBlocks([row.Block]); } };
        Refresh();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Ws.Flushing += Flush;
        Ws.ContentChanged += OnRemote;
        if ((_window = TopLevel.GetTopLevel(this) as Window) is { } w) { w.Deactivated += OnLeft; w.Activated += OnBack; }
    }

    Window? _window;
    // The text keeps the focus inside its window, but these would float above the other program.
    void OnLeft(object? sender, EventArgs e) { _suggest.Close(); _bar.Hide(); }
    void OnBack(object? sender, EventArgs e) { if (Focused is { Edit: { } edit } row) _bar.Update(row, edit); }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Flush();
        StopWaiting();
        Ws.Flushing -= Flush;
        Ws.ContentChanged -= OnRemote;
        if (_window is { } w) { w.Deactivated -= OnLeft; w.Activated -= OnBack; }
        _suggest.Close();
        _bar.Hide();
    }

    // ---- structure

    public (List<Block> List, int Index, Block? Parent)? Find(string id) => Find(id, Blocks, null);
    static (List<Block>, int, Block?)? Find(string id, List<Block> list, Block? parent)
    {
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Id == id) return (list, i, parent);
            if (Find(id, list[i].Children, list[i]) is { } hit) return hit;
        }
        return null;
    }

    /// <summary>Removes empty columns, dissolves single ones and keeps a place to type at the end.</summary>
    void Normalize()
    {
        void Clean(List<Block> list)
        {
            for (int i = 0; i < list.Count; i++)
            {
                var b = list[i];
                if (b.Type == BlockType.Columns)
                {
                    b.Children.RemoveAll(c => c.Type != BlockType.Column || c.Children.Count == 0);
                    if (b.Children.Count < 2)
                    {
                        list.RemoveAt(i);
                        list.InsertRange(i--, b.Children.SelectMany(c => c.Children));
                        continue;
                    }
                }
                Clean(b.Children);
            }
        }
        Clean(Blocks);
        if (Blocks.Count == 0 || Blocks[^1] is not { Type: BlockType.Text }) Blocks.Add(new Block());
    }

    public void Refresh()
    {
        _root.Show(Blocks);
        var alive = Block.Walk(Blocks).Select(b => b.Id).ToHashSet();
        foreach (var id in _rows.Keys.Where(id => !alive.Contains(id)).ToList()) _rows.Remove(id);
        ShowSelection();
    }

    public BlockRow Row(Block b)
    {
        if (_rows.TryGetValue(b.Id, out var row) && row.Block == b) return row;
        return _rows[b.Id] = new BlockRow(this, b);
    }

    /// <summary>Rows in reading order, as currently visible.</summary>
    public List<BlockRow> VisibleRows()
    {
        var result = new List<BlockRow>();
        void Add(List<Block> list)
        {
            foreach (var b in list)
            {
                if (b.Type is not (BlockType.Columns or BlockType.Column)) result.Add(Row(b));
                if (!(b.Type == BlockType.Toggle && b.Collapsed)) Add(b.Children);
            }
        }
        Add(Blocks);
        return result;
    }

    // ---- changes, undo, saving

    sealed record Step(string Before, string After, (string? Id, int Caret) From, (string? Id, int Caret) To);
    readonly Stack<Step> _undo = new(), _redo = new();
    string? _open;          // content before the change group in progress
    (string? Id, int Caret) _openAt;
    (string? Id, int Caret) Here => (Focused?.Block.Id, Focused?.Edit?.Caret ?? 0);
    string? _group;
    DateTime _groupTime;

    string Snapshot() => Json.Write(Blocks);

    /// <summary>Call before any change. Changes with the same group key in quick succession undo together.</summary>
    public void Before(string? group = null)
    {
        if (_open is not null && group is not null && group == _group && DateTime.UtcNow - _groupTime < TimeSpan.FromSeconds(1.2)) { _groupTime = DateTime.UtcNow; return; }
        CloseStep();
        (_open, _group, _groupTime) = (Snapshot(), group, DateTime.UtcNow);
        _openAt = Here;
        _redo.Clear();
    }

    void CloseStep()
    {
        if (_open is { } before && Snapshot() is var after && after != before) _undo.Push(new Step(before, after, _openAt, Here));
        _open = null;
    }

    public void Touched()
    {
        _unsaved = true;
        _typed = Environment.TickCount64;
        _save.Stop();
        _save.Start();
        if (_behind is not null) { _pause.Stop(); _pause.Start(); }
    }

    /// <summary>Makes a change that can be undone, redraws and optionally puts the caret somewhere.</summary>
    public void Change(Action change, Block? focus = null, int caret = 0)
    {
        if (ReadOnly) return;
        Before();
        change();
        Normalize();
        Touched();
        Refresh();
        if (focus is not null) FocusBlock(focus, caret);
    }

    public void Flush()
    {
        _save.Stop();
        if (!_unsaved) return;
        _unsaved = false;
        if (_behind is null) { Ws.SaveContent(Page, Blocks); return; }
        var mine = Snapshot();
        Ws.SaveContent(Page, Merged(_behind, mine, Json.Write(Ws.Content(Page.Id))));
        _behind = mine;
    }

    public void Undo() { CloseStep(); if (_undo.TryPop(out var s)) { _redo.Push(s); Travel(s.After, s.Before, s.From); } }
    public void Redo() { CloseStep(); if (_redo.TryPop(out var s)) { _undo.Push(s); Travel(s.Before, s.After, s.To); } }

    static List<Block> Merged(string from, string mine, string theirs)
    {
        static JsonArray J(string x) => (JsonArray)JsonNode.Parse(x)!;
        return Json.Read<List<Block>>(Merge.Blocks(J(from), J(mine), J(theirs)).ToJsonString());
    }

    void Travel(string from, string to, (string? Id, int Caret) at)
    {
        // When others changed the page since, only this step is taken back and their work stays.
        var now = Snapshot();
        Replace(now == from ? Json.Read<List<Block>>(to) : Merged(from, to, now));
        Touched();
        if (at.Id is not null && Find(at.Id) is { } f) FocusBlock(f.List[f.Index], at.Caret);
    }

    void OnRemote(string id)
    {
        if (id != Page.Id) return;
        var fresh = Ws.Content(Page.Id);
        if (Json.Write(fresh) is var theirs && theirs != Snapshot())
        {
            // A change in the line being typed makes a keyboard on the screen start over, and it loses the key pressed at that moment. So it waits for a pause.
            if (Ui.Touch && Environment.TickCount64 - _typed < 600 && Focused is { } row && Block.Walk(fresh).FirstOrDefault(b => b.Id == row.Block.Id)?.Text.Text != row.Block.Text.Text)
            {
                _behind = Snapshot();
                _pause.Stop();
                _pause.Start();
                return;
            }
            StopWaiting();
            CloseStep();
            Replace(fresh);
        }
        else foreach (var r in _rows.Values.ToList()) r.FilesArrived(); // a copy, because rows are replaced
    }

    void StopWaiting() { _pause.Stop(); _behind = null; }

    /// <summary>Shows what others changed while something was being typed here.</summary>
    void CatchUp()
    {
        Flush();
        StopWaiting();
        _typed = 0;
        OnRemote(Page.Id);
    }

    /// <summary>Shows other content but keeps the caret where it was in its block.</summary>
    void Replace(List<Block> fresh)
    {
        var focus = Focused;
        var (id, text, anchor, caret) = (focus?.Block.Id, focus?.Block.Text.Text ?? "", focus?.Edit?.Anchor ?? 0, focus?.Edit?.Caret ?? 0);
        var old = Block.Walk(Blocks).ToDictionary(b => b.Id);
        Blocks = fresh;
        Normalize();
        // Blocks keep their row on screen when at most their text changed; a new row would close the keyboard of a phone.
        static string Own(Block b) { var (c, t) = (b.Children, b.Text); (b.Children, b.Text) = ([], new()); var s = Json.Write(b); (b.Children, b.Text) = (c, t); return s; }
        foreach (var b in Block.Walk(Blocks))
            if (_rows.TryGetValue(b.Id, out var row) && old.TryGetValue(b.Id, out var o) && Own(o) == Own(b)) row.Rebind(b);
        Refresh();
        if (id is not null && Find(id) is { } f && Row(f.List[f.Index]).Edit is { } edit)
        {
            edit.Focus();
            (anchor, caret) = (Merge.Caret(text, edit.Doc.Text, anchor), Merge.Caret(text, edit.Doc.Text, caret));
            if ((edit.Anchor, edit.Caret) != (anchor, caret)) edit.Select(anchor, caret);
        }
    }

    // ---- focus

    public BlockRow? Focused => _rows.Values.FirstOrDefault(r => r.Edit?.IsFocused == true);

    public void FocusBlock(Block b, int caret = 0)
    {
        ClearSelection();
        for (var f = Find(b.Id); f?.Parent is { } p; f = Find(p.Id)) if (p is { Type: BlockType.Toggle, Collapsed: true }) { p.Collapsed = false; Refresh(); }
        if (Row(b).Edit is not { } edit) { SelectBlocks([b]); return; }
        edit.Focus();
        if (!edit.IsFocused) Dispatcher.UIThread.Post(() => { edit.Focus(); edit.Select(caret, caret); }); // not on screen yet
        edit.Select(caret, caret);
    }

    public void FocusStart() => FocusBlock(Blocks[0]);
    public void FocusEnd()
    {
        if (ReadOnly) return;
        if (Blocks[^1] is { Type: BlockType.Text } last) FocusBlock(last, last.Text.Length);
    }

    void Neighbour(BlockRow row, int dir, double x)
    {
        var rows = VisibleRows();
        for (int i = rows.IndexOf(row) + dir; i >= 0 && i < rows.Count; i += dir)
            if (rows[i].Edit is { } e) { e.EnterAt(x, dir > 0); return; }
        if (dir < 0) LeftTop?.Invoke();
    }

    // ---- keys while typing

    public void Attach(BlockRow row, RichEdit edit)
    {
        edit.ReadOnly = ReadOnly;
        edit.Intercept = (e, k) => OnKey(row, e, k);
        edit.Changing += (_, typing) => Before(typing ? "type " + row.Block.Id : null);
        edit.Changed += _ => { Touched(); _suggest.Update(row, edit); };
        edit.Typed += (_, t) => OnTyped(row, edit, t);
        edit.SelectionChanged += e => { _bar.Update(row, e); Moved?.Invoke(); if (_suggest.IsOpen) _suggest.Update(row, e); };
        edit.GotFocus += (_, _) => { ClearSelection(); Moved?.Invoke(); };
        edit.LostFocus += (_, _) => { _suggest.Close(); if (Database.Flyouts.Open == 0) _bar.Hide(); Moved?.Invoke(); }; // a menu of the bar takes the focus and needs the bar to stay
        edit.DraggedOut += (_, e) => DragSelect(row, e);
        edit.LinkClicked += (_, m) => { if (m.Kind == MarkKind.Page) { if (Ws.Pages.TryGetValue(m.Value ?? "", out var p)) Shell.Open(p); } else Ui.OpenLink(this, m.Value); };
        if (edit == row.Edit) edit.Pasting = (_, text) => Paste(row, edit, text);
    }

    bool OnKey(BlockRow row, RichEdit edit, KeyEventArgs e)
    {
        if (_suggest.IsOpen && _suggest.OnKey(e)) return true;
        var b = row.Block;
        if (e.Is(Key.Z, Keys.Cmd)) { Undo(); return true; }
        if (e.Is(Key.Z, Keys.Cmd | KeyModifiers.Shift) || !OperatingSystem.IsMacOS() && e.Is(Key.Y, Keys.Cmd)) { Redo(); return true; }
        if (e.Is(Key.K, Keys.Cmd) && edit.HasSelection) { _bar.AskLink(edit); return true; }
        if (edit != row.Edit) return false; // table cells and captions handle the rest themselves
        bool atStart = !edit.HasSelection && edit.Caret == 0, atEnd = !edit.HasSelection && edit.Caret == edit.Doc.Length;
        switch (e.Key)
        {
            case Key.Escape: SelectBlocks([b]); return true;
            case Key.A when e.KeyModifiers == Keys.Cmd && edit.Start == 0 && edit.End == edit.Doc.Length: SelectBlocks(Blocks); return true;
            case Key.Up when e.KeyModifiers == KeyModifiers.None: if (!edit.MoveLine(-1, false)) Neighbour(row, -1, edit.CaretX); return true;
            case Key.Down when e.KeyModifiers == KeyModifiers.None: if (!edit.MoveLine(1, false)) Neighbour(row, 1, edit.CaretX); return true;
            case Key.Up when e.KeyModifiers == KeyModifiers.Shift: if (!edit.MoveLine(-1, true)) SelectBlocks([b]); return true;
            case Key.Down when e.KeyModifiers == KeyModifiers.Shift: if (!edit.MoveLine(1, true)) SelectBlocks([b]); return true;
            case Key.Left when e.KeyModifiers == KeyModifiers.None && atStart: Neighbour(row, -1, double.MaxValue / 4); return true;
            case Key.Right when e.KeyModifiers == KeyModifiers.None && atEnd: Neighbour(row, 1, 0); return true;
        }
        if (ReadOnly) return false;
        switch (e.Key)
        {
            case Key.Enter when e.KeyModifiers == Keys.Cmd:
                if (b.Type == BlockType.Todo) Change(() => b.Checked = !b.Checked);
                else if (b.Type == BlockType.Toggle) Change(() => b.Collapsed = !b.Collapsed);
                else AddAfter(b, new Block());
                row.Update();
                return true;
            case Key.Enter when e.KeyModifiers == KeyModifiers.Shift: edit.Replace("\n"); return true;
            case Key.Enter when e.KeyModifiers == KeyModifiers.None: return Enter(b, edit);
            case Key.Tab when e.KeyModifiers == KeyModifiers.None && b.Type == BlockType.Code: edit.Replace("    "); return true;
            case Key.Tab when e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift: Indent([b], e.KeyModifiers == KeyModifiers.None); FocusBlock(b, edit.Caret); return true;
            case Key.Back when e.KeyModifiers == KeyModifiers.None && atStart: BackAtStart(row, b, edit); return true;
            case Key.Delete when e.KeyModifiers == KeyModifiers.None && atEnd: DeleteAtEnd(row, b, edit); return true;
            case Key.D when e.KeyModifiers == Keys.Cmd: Duplicate([b]); return true;
            case Key.Up or Key.Down when e.KeyModifiers == (Keys.Cmd | KeyModifiers.Shift): Shift([b], e.Key == Key.Up ? -1 : 1); FocusBlock(b, edit.Caret); return true;
            case >= Key.D0 and <= Key.D8 when e.KeyModifiers == (Keys.Cmd | KeyModifiers.Alt):
                TurnInto([b], ((BlockType[])[BlockType.Text, BlockType.Heading1, BlockType.Heading2, BlockType.Heading3, BlockType.Todo, BlockType.Bullet, BlockType.Number, BlockType.Toggle, BlockType.Code])[e.Key - Key.D0]);
                FocusBlock(b, edit.Caret);
                return true;
        }
        return false;
    }

    bool Enter(Block b, RichEdit edit)
    {
        if (b.Type == BlockType.Code) return false;
        var (list, index, parent) = Find(b.Id)!.Value;
        if (b.Text.Length == 0 && (b.IsList || b.Type is BlockType.Quote or BlockType.Callout))
        {
            // An empty list item ends the list, one level at a time.
            if (parent is not null && parent.Type != BlockType.Column) { Indent([b], false); FocusBlock(b); } else TurnInto([b], BlockType.Text);
            return true;
        }
        if (edit.Caret == 0 && !edit.HasSelection && b.Text.Length > 0)
        {
            var above = new Block(b.IsList ? b.Type : BlockType.Text);
            Change(() => list.Insert(index, above), b, 0);
            return true;
        }
        var next = new Block(b.Type is BlockType.Bullet or BlockType.Number or BlockType.Todo or BlockType.Toggle ? b.Type : BlockType.Text);
        Change(() =>
        {
            next.Text = b.Text.Slice(edit.End, b.Text.Length - edit.End);
            b.Text.Delete(edit.Start, b.Text.Length - edit.Start);
            edit.Refresh();
            // Inside an open toggle or above nested items, the new line belongs to the children.
            bool inside = b.Type == BlockType.Toggle ? !b.Collapsed : b.Children.Count > 0 && b.CanNest;
            if (inside && b.Type == BlockType.Toggle) next.Type = BlockType.Text;
            if (inside) b.Children.Insert(0, next); else list.Insert(index + 1, next);
        }, next);
        return true;
    }

    void BackAtStart(BlockRow row, Block b, RichEdit edit)
    {
        var (list, index, parent) = Find(b.Id)!.Value;
        if (b.Type != BlockType.Text) { TurnInto([b], BlockType.Text); return; }
        if (parent is { Type: not BlockType.Column } && index == list.Count - 1) { Indent([b], false); FocusBlock(b); return; }
        var rows = VisibleRows();
        int at = rows.IndexOf(row);
        if (at == 0) { if (b.Text.Length == 0 && Blocks.Count > 1) Change(() => list.RemoveAt(index)); LeftTop?.Invoke(); return; }
        var previous = rows[at - 1].Block;
        if (!previous.HasText) { if (b.Text.Length == 0 && b.Children.Count == 0) Change(() => list.RemoveAt(index)); SelectBlocks([previous]); return; }
        Join(previous, b);
    }

    void DeleteAtEnd(BlockRow row, Block b, RichEdit edit)
    {
        var rows = VisibleRows();
        int at = rows.IndexOf(row) + 1;
        if (at >= rows.Count) return;
        var next = rows[at].Block;
        if (next.HasText) Join(b, next); else SelectBlocks([next]);
    }

    void Join(Block first, Block second)
    {
        int caret = first.Text.Length;
        Change(() =>
        {
            first.Text.Append(second.Text);
            var (list, index, _) = Find(second.Id)!.Value;
            list.RemoveAt(index);
            list.InsertRange(index, second.Children);
            Row(first).Edit?.Refresh();
        }, first, caret);
    }

    // ---- typing shortcuts

    void OnTyped(BlockRow row, RichEdit edit, string typed)
    {
        var b = row.Block;
        if (b.Type == BlockType.Code) return;
        string text = edit.Doc.Text[..edit.Caret];
        if (edit == row.Edit && b.Type == BlockType.Text)
        {
            BlockType? type = typed == " " ? text switch
            {
                "# " => BlockType.Heading1, "## " => BlockType.Heading2, "### " => BlockType.Heading3, "- " or "* " or "+ " => BlockType.Bullet, "1. " or "1) " => BlockType.Number,
                "[] " or "[ ] " or "[x] " => BlockType.Todo, "> " => BlockType.Quote, ">> " => BlockType.Toggle, "! " => BlockType.Callout, _ => null,
            } : text switch { "```" => BlockType.Code, "---" => BlockType.Divider, _ => null };
            if (type is { } t)
            {
                Change(() =>
                {
                    b.Text.Delete(0, text.Length);
                    b.Checked = text == "[x] ";
                    if (t == BlockType.Divider) { var (list, index, _) = Find(b.Id)!.Value; list.Insert(index, new Block(BlockType.Divider)); }
                    else SetType(b, t);
                }, b);
                Row(b).Edit?.Refresh();
                return;
            }
        }
        foreach (var (mark, kind) in new[] { ("**", MarkKind.Bold), ("~~", MarkKind.Strike), ("`", MarkKind.Code), ("*", MarkKind.Italic), ("_", MarkKind.Italic) })
        {
            if (!text.EndsWith(mark) || text.Length < mark.Length * 2 + 1) continue;
            int inner = text.Length - mark.Length, start = text.LastIndexOf(mark, inner - 1, StringComparison.Ordinal);
            if (start < 0 || inner - start - mark.Length < 1 || char.IsWhiteSpace(text[start + mark.Length]) || char.IsWhiteSpace(text[inner - 1])) continue;
            if (mark.Length == 1 && start > 0 && (text[start - 1] == mark[0] || (mark != "`" && char.IsLetterOrDigit(text[start - 1])))) continue;
            if (edit.Doc.At(start, MarkKind.Code) is not null) continue;
            Before();
            edit.Doc.Delete(inner, mark.Length);
            edit.Doc.Delete(start, mark.Length);
            edit.Doc.Add(kind, start, inner - mark.Length);
            edit.Refresh();
            edit.Select(inner - mark.Length, inner - mark.Length);
            if (kind != MarkKind.Code) edit.Format(kind); // the closing sign ends the style for what is typed next
            Touched();
            return;
        }
        _suggest.Start(row, edit, typed);
    }

    bool Paste(BlockRow row, RichEdit edit, string text)
    {
        var b = row.Block;
        if (text.Length == 0) { PastePicture(b); return true; }
        if (b.Type == BlockType.Code || !text.Contains('\n')) return false;
        var blocks = _copied is { } c && c.Text == text ? [.. c.Blocks.Select(x => x.Copy())] : Markdown.Parse(text);
        if (blocks.Count == 0) return true;
        var last = Block.Walk(blocks).Last();
        Change(() =>
        {
            var tail = b.Text.Slice(edit.End, b.Text.Length - edit.End);
            b.Text.Delete(edit.Start, b.Text.Length - edit.Start);
            var (list, index, _) = Find(b.Id)!.Value;
            list.InsertRange(index + 1, blocks);
            if (tail.Length > 0) list.Insert(index + 1 + blocks.Count, new Block { Text = tail });
            if (b.Text.Length == 0 && b.Children.Count == 0 && b.Type == BlockType.Text) list.RemoveAt(index);
            edit.Refresh();
        }, last, last.Text.Length);
        return true;
    }

    async void PastePicture(Block after)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        if (await clipboard.TryGetFilesAsync() is { Length: > 0 } files) { AddFiles(files.Select(f => f.TryGetLocalPath()).OfType<string>(), after); return; }
        if (await clipboard.TryGetBitmapAsync() is not { } picture) return;
        var dir = Directory.CreateTempSubdirectory("tessera-").FullName;
        var path = System.IO.Path.Combine(dir, "pasted.png");
        picture.Save(path, new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        AddFiles([path], after);
        Directory.Delete(dir, true);
    }

    static readonly string[] PictureTypes = [".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp"];
    public void AddFiles(IEnumerable<string> paths, Block? after)
    {
        var blocks = new List<Block>();
        foreach (var path in paths)
        {
            try
            {
                blocks.Add(new Block(PictureTypes.Contains(System.IO.Path.GetExtension(path).ToLowerInvariant()) ? BlockType.Image : BlockType.File) { Ref = Ws.Attach(path) });
                if (blocks[^1].Type == BlockType.File) blocks[^1].Text = new RichText(System.IO.Path.GetFileName(path));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Shell.Toast($"{System.IO.Path.GetFileName(path)} could not be added: {e.Message}"); }
        }
        if (blocks.Count == 0) return;
        Change(() =>
        {
            var (list, index, _) = (after is null ? null : Find(after.Id)) ?? (Blocks, Blocks.Count - 1, null);
            list.InsertRange(index + 1, blocks);
            if (after is { Type: BlockType.Text } && after.Text.Length == 0 && after.Children.Count == 0) list.Remove(after);
        });
    }

    public async void PickFiles(Block at, bool pictures)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions { AllowMultiple = true, Title = pictures ? "Choose pictures" : "Choose files", FileTypeFilter = pictures ? [FilePickerFileTypes.ImageAll] : null });
        AddFiles(await Ui.Paths(files), at);
    }

    // ---- block commands

    void SetType(Block b, BlockType type)
    {
        if (type == BlockType.Code) { b.Text = new RichText(b.Text.Text); var f = Find(b.Id); f?.List.InsertRange(f.Value.Index + 1, b.Children); b.Children = []; }
        b.Type = type;
        b.Extra = type == BlockType.Callout ? "💡" : null;
        if (type != BlockType.Toggle) b.Collapsed = false;
        if (type == BlockType.Table) b.Cells ??= [.. Enumerable.Range(0, 3).Select(_ => Enumerable.Range(0, 3).Select(_ => new RichText()).ToList())];
        _rows.Remove(b.Id);
    }

    public void TurnInto(IEnumerable<Block> blocks, BlockType type)
    {
        var list = blocks.Where(b => b.HasText).ToList();
        Change(() => list.ForEach(b => SetType(b, type)), list.Count == 1 ? list[0] : null);
    }

    /// <summary>Offers every kind of block for the line below, or for this line while it is empty.</summary>
    public void InsertBelow(Block at)
    {
        var b = at is { Type: BlockType.Text, Text.Length: 0 } ? at : new Block();
        if (b != at) AddAfter(at, b); else FocusBlock(b);
        if (Row(b).Edit is { } e) { e.Replace("/"); Dispatcher.UIThread.Post(() => OpenCommands(Row(b))); }
    }

    public void OfferKinds(BlockRow row) => _suggest.Offer(row, BlockMenu.TurnCommands(this, row.Block));

    public void Forget(BlockRow row) => _rows.Remove(row.Block.Id);
    public void OpenCommands(BlockRow row) { if (row.Edit is { } e) _suggest.Start(row, e, "/"); }
    /// <summary>On phones, where the list of suggestions sits above the keyboard.</summary>
    public Control? SuggestPanel => _suggest.Panel;
    public event Action? Moved;
    public void Rebuild(Block b) { _rows.Remove(b.Id); Refresh(); }

    public void AddAfter(Block b, Block added, bool focus = true)
    {
        var (list, index, _) = Find(b.Id)!.Value;
        Change(() => list.Insert(index + 1, added), focus ? added : null);
    }

    /// <summary>Puts a block in the place of an empty line, or below a line with text.</summary>
    public void Put(Block at, Block added, bool focus = true)
    {
        var (list, index, _) = Find(at.Id)!.Value;
        Change(() =>
        {
            if (at is { Type: BlockType.Text, Text.Length: 0, Children.Count: 0 }) list[index] = added; else list.Insert(index + 1, added);
            if (!added.HasText && list.Count == list.IndexOf(added) + 1) list.Add(new Block());
        }, focus && added.HasText ? added : null);
        if (added.Type == BlockType.Table) Dispatcher.UIThread.Post(() => Row(added).GetVisualDescendants().OfType<RichEdit>().FirstOrDefault()?.Focus());
        else if (!added.HasText && list.ElementAtOrDefault(list.IndexOf(added) + 1) is { HasText: true } next) FocusBlock(next);
    }

    /// <summary>Only the outermost of the given blocks; their children come along anyway.</summary>
    List<Block> Outer(IEnumerable<Block> blocks)
    {
        var set = blocks.ToHashSet();
        return [.. Block.Walk(Blocks).Where(set.Contains).Where(b => { for (var f = Find(b.Id); f?.Parent is { } p; f = Find(p.Id)) if (set.Contains(p)) return false; return true; })];
    }

    public void Delete(IEnumerable<Block> blocks)
    {
        var rows = VisibleRows().Select(r => r.Block).ToList();
        var gone = Outer(blocks);
        var all = Block.Walk(gone).ToHashSet();
        var next = rows.Take(Math.Max(0, rows.FindIndex(all.Contains))).LastOrDefault(b => b.HasText) ?? rows.FirstOrDefault(b => b.HasText && !all.Contains(b));
        Change(() => gone.ForEach(b => { var f = Find(b.Id)!.Value; f.List.RemoveAt(f.Index); }));
        ClearSelection();
        next = next is not null && Find(next.Id) is not null ? next : Blocks[0];
        if (next.HasText) FocusBlock(next, next.Text.Length);
    }

    public void Duplicate(IEnumerable<Block> blocks)
    {
        var from = Outer(blocks);
        var copies = from.Select(b => b.Copy()).ToList();
        var (list, index, _) = Find(from[^1].Id)!.Value;
        Change(() => list.InsertRange(index + 1, copies));
        if (copies.Count == 1 && copies[0].HasText) FocusBlock(copies[0], copies[0].Text.Length); else SelectBlocks(copies);
    }

    public void Indent(IEnumerable<Block> blocks, bool deeper)
    {
        Change(() =>
        {
            foreach (var b in deeper ? Outer(blocks) : Enumerable.Reverse(Outer(blocks)))
            {
                var (list, index, parent) = Find(b.Id)!.Value;
                if (deeper)
                {
                    if (index == 0 || !list[index - 1].CanNest) continue;
                    list.RemoveAt(index);
                    list[index - 1].Children.Add(b);
                    list[index - 1].Collapsed = false;
                }
                else if (parent is { Type: not BlockType.Column })
                {
                    list.RemoveAt(index);
                    var up = Find(parent.Id)!.Value;
                    up.List.Insert(up.Index + 1, b);
                }
            }
        });
        foreach (var r in _rows.Values) r.Update();
    }

    public void Shift(IEnumerable<Block> blocks, int dir)
    {
        var moving = Outer(blocks);
        var (list, first, _) = Find(moving[0].Id)!.Value;
        int last = list.IndexOf(moving[^1]);
        if (last < 0 || (dir < 0 ? first == 0 : last == list.Count - 1)) return;
        Change(() =>
        {
            var other = list[dir < 0 ? first - 1 : last + 1];
            list.Remove(other);
            list.Insert(dir < 0 ? last : first, other);
        });
    }

    public void SetColor(IEnumerable<Block> blocks, string? color)
    {
        var list = blocks.ToList();
        Change(() => list.ForEach(b => b.Color = color));
        list.ForEach(b => Row(b).Update());
    }

    public void TurnIntoPage(Block b)
    {
        var page = Ws.Create(Page.Id, b.Text.Text);
        Ws.SaveContent(page, b.Children);
        var (list, index, _) = Find(b.Id)!.Value;
        Change(() => list[index] = new Block(BlockType.Page) { Ref = page.Id });
    }

    public void MoveToPage(IEnumerable<Block> blocks, Page target)
    {
        var moving = Outer(blocks);
        Ws.SaveContent(target, [.. Ws.Content(target.Id), .. moving.Select(b => b.Copy())]);
        Delete(moving);
        Shell.Toast($"Moved to {target.Name}", "Open", () => Shell.Open(target));
    }

    // ---- block selection

    public HashSet<string> Selected { get; } = [];
    static (string Text, List<Block> Blocks)? _copied;
    string? _selectAnchor;

    public List<Block> SelectedBlocks => [.. Block.Walk(Blocks).Where(b => Selected.Contains(b.Id))];

    public void SelectBlocks(IEnumerable<Block> blocks)
    {
        Selected.Clear();
        Selected.UnionWith(blocks.Select(b => b.Id));
        _selectAnchor = Selected.FirstOrDefault();
        Focus();
        ShowSelection();
    }

    public void ClearSelection()
    {
        if (Selected.Count == 0) return;
        Selected.Clear();
        ShowSelection();
    }

    void ShowSelection()
    {
        // A selected block shows its nested blocks as selected too.
        void Mark(List<Block> list, bool inside)
        {
            foreach (var b in list)
            {
                bool on = inside || Selected.Contains(b.Id);
                if (_rows.TryGetValue(b.Id, out var r)) r.SetSelected(on);
                Mark(b.Children, on);
            }
        }
        Mark(Blocks, false);
        Moved?.Invoke();
    }

    void SelectRange(BlockRow from, BlockRow to)
    {
        var rows = VisibleRows();
        int a = rows.IndexOf(from), b = rows.IndexOf(to);
        if (a < 0 || b < 0) return;
        Selected.Clear();
        Selected.UnionWith(rows[Math.Min(a, b)..(Math.Max(a, b) + 1)].Select(r => r.Block.Id));
        _selectAnchor = from.Block.Id;
        ShowSelection();
    }

    void DragSelect(BlockRow from, PointerEventArgs e)
    {
        if (RowAt(e.GetPosition(this)) is not { } to) return;
        if (!IsFocused) { from.Edit?.Select(0, 0); Focus(); }
        SelectRange(from, to);
    }

    BlockRow? RowAt(Point p) => VisibleRows().Where(r => r.IsAttachedToVisualTree()).Select(r => (Row: r, Box: Box(r)))
        .OrderBy(x => p.X < x.Box.Left || p.X > x.Box.Right ? 1 : 0).ThenBy(x => Math.Max(0, Math.Max(x.Box.Top - p.Y, p.Y - x.Box.Bottom))).Select(x => x.Row).FirstOrDefault();

    Rect Box(Control c) => new(c.TranslatePoint(default, this) ?? default, c.Bounds.Size);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || !IsFocused) return;
        if (e.Is(Key.Z, Keys.Cmd)) { e.Handled = true; Undo(); return; }
        if (e.Is(Key.Z, Keys.Cmd | KeyModifiers.Shift)) { e.Handled = true; Redo(); return; }
        if (Selected.Count == 0) return;
        e.Handled = true;
        var blocks = SelectedBlocks;
        var rows = VisibleRows();
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        switch (e.Key)
        {
            case Key.Escape: ClearSelection(); break;
            case Key.A when e.KeyModifiers == Keys.Cmd: SelectBlocks(Blocks); break;
            case Key.C when e.KeyModifiers == Keys.Cmd: Copy(blocks); break;
            case Key.X when e.KeyModifiers == Keys.Cmd: Copy(blocks); if (!ReadOnly) Delete(blocks); break;
            case Key.Up or Key.Down when e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift:
                int dir = e.Key == Key.Up ? -1 : 1;
                int anchor = Math.Max(0, rows.FindIndex(r => r.Block.Id == _selectAnchor));
                int first = rows.FindIndex(r => Selected.Contains(r.Block.Id)), last = rows.FindLastIndex(r => Selected.Contains(r.Block.Id));
                int end = Math.Clamp((shift ? anchor == first ? last : first : dir < 0 ? first : last) + dir, 0, rows.Count - 1);
                if (shift) SelectRange(rows[anchor], rows[end]); else SelectBlocks([rows[end].Block]);
                rows[end].BringIntoView();
                break;
            case Key.Enter when blocks.Count > 0:
                var b = blocks[0];
                if (b.Type is BlockType.Page or BlockType.Database && Ws.Pages.TryGetValue(b.Ref ?? "", out var p)) Shell.Open(p);
                else if (b.HasText) FocusBlock(b, b.Text.Length);
                break;
            case var _ when ReadOnly: break;
            case Key.Back or Key.Delete: Delete(blocks); break;
            case Key.D when e.KeyModifiers == Keys.Cmd: Duplicate(blocks); break;
            case Key.Tab: Indent(blocks, !shift); break;
            case Key.Up or Key.Down when e.KeyModifiers == (Keys.Cmd | KeyModifiers.Shift): Shift(blocks, e.Key == Key.Up ? -1 : 1); break;
            default: e.Handled = false; break;
        }
    }

    public async void Copy(IEnumerable<Block> blocks)
    {
        var list = Outer(blocks);
        var text = Markdown.Write(list, id => Ws.Pages.GetValueOrDefault(id)).TrimEnd('\n');
        // A single block pastes as text; the newline tells the editor that these are blocks.
        if (!text.Contains('\n')) text += "\n";
        _copied = (text, [.. list.Select(b => b.Copy())]);
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard) await clipboard.SetTextAsync(text);
    }

    // ---- moving blocks with the mouse

    public sealed record Drop(Block Target, bool After, bool Beside);

    public Drop? FindDrop(Point p, HashSet<Block>? moving)
    {
        if (RowAt(p) is not { } row) return null;
        for (Block? b = row.Block; b is not null; b = Find(b.Id)?.Parent) if (moving?.Contains(b) == true) return null;
        var box = Box(row);
        bool beside = moving is not null && p.X > box.Right - Math.Min(90, box.Width / 4) && p.Y >= box.Top && p.Y <= box.Bottom;
        return new Drop(row.Block, p.Y > box.Center.Y, beside);
    }

    public void ShowDrop(Drop? d)
    {
        _dropLine.IsVisible = d is not null;
        if (d is null) return;
        var box = Box(Row(d.Target)).Deflate(new Thickness(BlockRow.Gutter, 0, 0, 0));
        (_dropLine.Width, _dropLine.Height) = d.Beside ? (3.0, box.Height) : (box.Width, 3.0);
        Canvas.SetLeft(_dropLine, d.Beside ? box.Right : box.Left);
        Canvas.SetTop(_dropLine, d.Beside ? box.Top : (d.After ? box.Bottom : box.Top) - 1);
    }

    public void MoveTo(List<Block> blocks, Drop d)
    {
        var moving = Outer(blocks);
        if (Block.Walk(moving).Contains(d.Target)) return;
        Change(() =>
        {
            foreach (var b in moving) { var f = Find(b.Id)!.Value; f.List.RemoveAt(f.Index); }
            var (list, index, parent) = Find(d.Target.Id)!.Value;
            if (d.Beside)
            {
                var column = new Block(BlockType.Column) { Children = moving };
                if (parent is { Type: BlockType.Column } && Find(parent.Id) is { } c) { c.List.Insert(c.Index + 1, column); c.List.ForEach(x => x.Width = 0); }
                else list[index] = new Block(BlockType.Columns) { Children = [new Block(BlockType.Column) { Children = [d.Target] }, column] };
            }
            else if (d.After && d.Target.Children.Count > 0 && !d.Target.Collapsed) d.Target.Children.InsertRange(0, moving);
            else list.InsertRange(index + (d.After ? 1 : 0), moving);
        });
        _rows.Values.Where(r => r.Block.Type == BlockType.Columns).ToList().ForEach(r => Rebuild(r.Block));
    }

    // ---- find in page

    /// <summary>Highlights a text everywhere and returns the rows that contain it.</summary>
    public List<BlockRow> Highlight(string? text)
    {
        foreach (var r in _rows.Values) r.Highlight(text);
        return text is { Length: > 0 } ? [.. VisibleRows().Where(r => r.Block.Texts().Any(t => t.Text.Contains(text, StringComparison.CurrentCultureIgnoreCase)))] : [];
    }
}
