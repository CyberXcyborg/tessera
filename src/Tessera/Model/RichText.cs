namespace Tessera.Model;

public enum MarkKind { Bold, Italic, Underline, Strike, Code, Link, Color, Highlight, Page }

public sealed record Mark(int Start, int End, MarkKind Kind, string? Value = null);

/// <summary>Plain text plus formatting ranges. All edits keep the ranges valid.</summary>
public sealed class RichText
{
    public string Text { get; set; } = "";
    public List<Mark> Marks { get; set; } = [];

    public RichText() { }
    public RichText(string text) => Text = text;
    public int Length => Text.Length;
    public RichText Clone() => new(Text) { Marks = [.. Marks] };

    // Typing right after a link, code span or page mention leaves it; other formatting continues.
    static bool Continues(MarkKind k) => k is not (MarkKind.Link or MarkKind.Code or MarkKind.Page);

    public void Insert(int at, string s)
    {
        Text = Text.Insert(at, s);
        for (int i = 0; i < Marks.Count; i++)
        {
            var m = Marks[i];
            int start = m.Start >= at ? m.Start + s.Length : m.Start;
            int end = m.End > at || (m.End == at && m.Start < at && Continues(m.Kind)) ? m.End + s.Length : m.End;
            Marks[i] = m with { Start = start, End = end };
        }
    }

    public void Insert(int at, RichText other)
    {
        var tail = Slice(at, Length - at);
        Delete(at, Length - at);
        Append(other);
        Append(tail);
    }

    public void Delete(int at, int count)
    {
        if (count <= 0) return;
        Text = Text.Remove(at, count);
        int Shift(int p) => p <= at ? p : Math.Max(at, p - count);
        Marks = [.. Marks.Select(m => m with { Start = Shift(m.Start), End = Shift(m.End) }).Where(m => m.End > m.Start)];
    }

    public RichText Slice(int at, int count) => new(Text.Substring(at, count))
    {
        Marks = [.. Marks.Where(m => m.End > at && m.Start < at + count)
            .Select(m => m with { Start = Math.Max(m.Start, at) - at, End = Math.Min(m.End, at + count) - at })],
    };

    public void Append(RichText other)
    {
        int n = Length;
        Text += other.Text;
        Marks.AddRange(other.Marks.Select(m => m with { Start = m.Start + n, End = m.End + n }));
        Merge();
    }

    public void Add(MarkKind kind, int start, int end, string? value = null)
    {
        if (end <= start) return;
        Remove(kind, start, end);
        Marks.Add(new Mark(start, end, kind, value));
        Merge();
    }

    public void Remove(MarkKind kind, int start, int end)
    {
        var result = new List<Mark>();
        foreach (var m in Marks)
        {
            if (m.Kind != kind || m.End <= start || m.Start >= end) { result.Add(m); continue; }
            if (m.Start < start) result.Add(m with { End = start });
            if (m.End > end) result.Add(m with { Start = end });
        }
        Marks = result;
    }

    public void Toggle(MarkKind kind, int start, int end)
    {
        if (Has(kind, start, end)) Remove(kind, start, end); else Add(kind, start, end);
    }

    /// <summary>True when every character in the range carries the mark.</summary>
    public bool Has(MarkKind kind, int start, int end)
    {
        int pos = start;
        foreach (var m in Marks.Where(m => m.Kind == kind).OrderBy(m => m.Start))
            if (m.Start <= pos && m.End > pos) pos = m.End;
        return end > start && pos >= end;
    }

    public Mark? At(int pos, params MarkKind[] kinds) =>
        Marks.FirstOrDefault(m => kinds.Contains(m.Kind) && m.Start <= pos && pos < m.End);

    void Merge()
    {
        var result = new List<Mark>();
        foreach (var m in Marks.OrderBy(m => m.Kind).ThenBy(m => m.Start))
        {
            if (result.Count > 0 && result[^1] is var p && p.Kind == m.Kind && p.Value == m.Value && m.Kind != MarkKind.Page && m.Start <= p.End)
                result[^1] = p with { End = Math.Max(p.End, m.End) };
            else result.Add(m);
        }
        Marks = result;
    }
}
