using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Tessera.Model;

namespace Tessera.Storage;

/// <summary>Reads and writes pages as Markdown, and writes them as HTML.</summary>
public static partial class Markdown
{
    public const string PageLink = "tessera://page/";

    // ---- reading

    [GeneratedRegex("""
        \\(?<esc>[\\`*_~\[\]<>\#+\-.)|])
        |`(?<code>[^`]+)`
        |\*\*(?<bold>.+?)\*\*(?!\*)
        |~~(?<strike>.+?)~~
        |<u>(?<under>.+?)</u>
        |\[(?<label>(?:\\.|[^\]\\])*)\]\((?<url>[^)\s]+)\)
        |(?<![\w*\\])\*(?<it1>[^*\s](?:[^*]*[^*\s])?)\*(?!\w)
        |(?<![\w\\])_(?<it2>[^_\s](?:[^_]*[^_\s])?)_(?!\w)
        """, RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex Inline();

    public static RichText ParseInline(string s)
    {
        var result = new RichText();
        int pos = 0;
        foreach (Match m in Inline().Matches(s))
        {
            result.Append(new RichText(s[pos..m.Index]));
            pos = m.Index + m.Length;
            if (m.Groups["esc"].Success) { result.Append(new RichText(m.Groups["esc"].Value)); continue; }
            var (kind, body, value) =
                m.Groups["code"].Success ? (MarkKind.Code, new RichText(m.Groups["code"].Value), null)
                : m.Groups["bold"].Success ? (MarkKind.Bold, ParseInline(m.Groups["bold"].Value), null)
                : m.Groups["strike"].Success ? (MarkKind.Strike, ParseInline(m.Groups["strike"].Value), null)
                : m.Groups["under"].Success ? (MarkKind.Underline, ParseInline(m.Groups["under"].Value), null)
                : m.Groups["url"].Success ? (MarkKind.Link, ParseInline(m.Groups["label"].Value), m.Groups["url"].Value)
                : (MarkKind.Italic, ParseInline(m.Groups["it1"].Success ? m.Groups["it1"].Value : m.Groups["it2"].Value), (string?)null);
            if (value?.StartsWith(PageLink) == true) (kind, value) = (MarkKind.Page, value[PageLink.Length..]);
            body.Add(kind, 0, body.Length, value);
            result.Append(body);
        }
        result.Append(new RichText(s[pos..]));
        return result;
    }

    [GeneratedRegex(@"^(?<mark>[-*+]|\d{1,9}[.)])\s+(?<rest>.*)$")] private static partial Regex ListItem();
    [GeneratedRegex(@"^\[(?<x>[ xX])\]\s*(?<rest>.*)$")] private static partial Regex TodoItem();
    [GeneratedRegex(@"^!\[(?<cap>[^\]]*)\]\((?<src>[^)]+)\)$")] private static partial Regex ImageLine();
    [GeneratedRegex(@"^\|?[\s:|-]*-[\s:|-]*\|?$")] private static partial Regex TableRule();
    [GeneratedRegex(@"(?<!\\)\|")] private static partial Regex CellBreak();

    static int Indent(string line)
    {
        int n = 0;
        foreach (char c in line) { if (c == ' ') n++; else if (c == '\t') n += 4; else break; }
        return n;
    }

    public static List<Block> Parse(string markdown)
    {
        var root = new List<Block>();
        // Open containers: content indented deeper than Indent belongs to List.
        var open = new Stack<(int Indent, List<Block> List, bool Details)>();
        open.Push((-1, root, false));
        var lines = markdown.ReplaceLineEndings("\n").Split('\n');
        Block? paragraph = null;
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i], t = line.Trim();
            int indent = Indent(line);
            if (t.Length == 0) { paragraph = null; continue; }
            if (t == "</details>")
            {
                while (open.Count > 1 && !open.Pop().Details) { }
                paragraph = null;
                continue;
            }
            while (open.Count > 1 && !open.Peek().Details && indent <= open.Peek().Indent && paragraph is null) open.Pop();
            var list = open.Peek().List;
            void Add(Block b, bool container = false)
            {
                if (container) while (open.Count > 1 && !open.Peek().Details && indent <= open.Peek().Indent) open.Pop();
                open.Peek().List.Add(b);
                paragraph = null;
                if (container) open.Push((indent, b.Children, false));
            }
            if (t.StartsWith("```"))
            {
                var code = new List<string>();
                for (i++; i < lines.Length && lines[i].Trim() != "```"; i++) code.Add(lines[i][Math.Min(indent, Indent(lines[i]))..]);
                Add(new Block(BlockType.Code, string.Join('\n', code)) { Extra = t[3..].Trim() is { Length: > 0 } lang ? lang : null });
            }
            else if (t == "<details>" && i + 1 < lines.Length && lines[i + 1].Trim() is var s && s.StartsWith("<summary>"))
            {
                i++;
                var toggle = new Block(BlockType.Toggle) { Text = ParseInline(s.Replace("<summary>", "").Replace("</summary>", "")) };
                Add(toggle);
                open.Push((-1, toggle.Children, true));
            }
            else if (t.StartsWith('#') && t.TrimStart('#') is var h && h.StartsWith(' '))
                Add(new Block(BlockType.Heading1 + Math.Min(t.Length - h.Length, 3) - 1) { Text = ParseInline(h.Trim()) });
            else if (t is "---" or "***" or "___") Add(new Block(BlockType.Divider));
            else if (t.StartsWith('>'))
            {
                var quote = new List<string>();
                for (; i < lines.Length && lines[i].TrimStart().StartsWith('>'); i++) quote.Add(lines[i].TrimStart()[1..].TrimStart(' '));
                i--;
                bool callout = quote[0].StartsWith("[!") && quote[0].Contains(']');
                string? icon = callout ? quote[0][2..quote[0].IndexOf(']')] : null;
                if (callout) quote.RemoveAt(0);
                Add(new Block(callout ? BlockType.Callout : BlockType.Quote) { Text = ParseInline(string.Join('\n', quote)), Extra = icon });
            }
            else if (ImageLine().Match(t) is { Success: true } img)
                Add(new Block(BlockType.Image, img.Groups["cap"].Value) { Ref = img.Groups["src"].Value });
            else if (t.StartsWith('|') && i + 1 < lines.Length && TableRule().IsMatch(lines[i + 1].Trim()))
            {
                var cells = new List<List<RichText>>();
                for (; i < lines.Length && lines[i].Trim().StartsWith('|'); i++)
                    if (!TableRule().IsMatch(lines[i].Trim()))
                        cells.Add([.. CellBreak().Split(lines[i].Trim().Trim('|')).Select(c => ParseInline(c.Trim().Replace("\\|", "|").Replace("<br>", "\n")))]);
                i--;
                int width = cells.Max(r => r.Count);
                foreach (var r in cells) while (r.Count < width) r.Add(new RichText());
                Add(new Block(BlockType.Table) { Cells = cells, Checked = true });
            }
            else if (ListItem().Match(t) is { Success: true } li)
            {
                string rest = li.Groups["rest"].Value;
                var todo = TodoItem().Match(rest);
                Add(todo.Success
                    ? new Block(BlockType.Todo) { Text = ParseInline(todo.Groups["rest"].Value), Checked = todo.Groups["x"].Value != " " }
                    : new Block(char.IsDigit(t[0]) ? BlockType.Number : BlockType.Bullet) { Text = ParseInline(rest) }, container: true);
            }
            else if (paragraph is not null) paragraph.Text.Append(ParseInline("\n" + t));
            else
            {
                paragraph = new Block { Text = ParseInline(t) };
                list.Add(paragraph);
            }
        }
        return root;
    }

    // ---- writing

    [GeneratedRegex(@"[\\`*_~\[\]]|<(?=/?u>)")] private static partial Regex Special();
    [GeneratedRegex(@"^(\s*\d*)([-+>#|.)])(?=\s|$|[^\w\s])")] private static partial Regex LineStart();

    /// <summary>Calls back for each run of text with the marks that cover it.</summary>
    public static void Runs(RichText t, Action<string, List<Mark>> run)
    {
        var cuts = t.Marks.SelectMany(m => new[] { m.Start, m.End }).Append(0).Append(t.Length).Distinct().Order().ToList();
        for (int i = 0; i + 1 < cuts.Count; i++)
            run(t.Text[cuts[i]..cuts[i + 1]], [.. t.Marks.Where(m => m.Start <= cuts[i] && m.End >= cuts[i + 1])]);
    }

    public static string WriteInline(RichText t)
    {
        var sb = new StringBuilder();
        Runs(t, (s, marks) =>
        {
            bool Is(MarkKind k) => marks.Any(m => m.Kind == k);
            var core = s.Trim();
            if (core.Length == 0) { sb.Append(s); return; }
            int lead = s.IndexOf(core, StringComparison.Ordinal);
            string x = Is(MarkKind.Code) ? $"`{core}`" : Special().Replace(core, @"\$0");
            if (Is(MarkKind.Italic)) x = $"_{x}_";
            if (Is(MarkKind.Bold)) x = $"**{x}**";
            if (Is(MarkKind.Strike)) x = $"~~{x}~~";
            if (Is(MarkKind.Underline)) x = $"<u>{x}</u>";
            if (marks.FirstOrDefault(m => m.Kind == MarkKind.Link) is { } link) x = $"[{x}]({link.Value})";
            if (marks.FirstOrDefault(m => m.Kind == MarkKind.Page) is { } page) x = $"[{x}]({PageLink}{page.Value})";
            sb.Append(s[..lead]).Append(x).Append(s[(lead + core.Length)..]);
        });
        return sb.ToString();
    }

    public static string Write(IEnumerable<Block> blocks, Func<string, Page?>? page = null, int depth = 0)
    {
        var sb = new StringBuilder();
        string pad = new(' ', depth * 4);
        int number = 0;
        Block? previous = null;
        void Line(string s) => sb.Append(pad).Append(s.Replace("\n", "\n" + pad)).Append('\n');
        foreach (var b in blocks)
        {
            number = b.Type == BlockType.Number ? number + 1 : 0;
            if (previous is not null && !(previous.IsList && b.Type == previous.Type && b.Type != BlockType.Toggle)) sb.Append('\n');
            previous = b;
            string text = WriteInline(b.Text);
            bool nested = true;
            switch (b.Type)
            {
                case BlockType.Heading1 or BlockType.Heading2 or BlockType.Heading3: Line(new string('#', b.Type - BlockType.Heading1 + 1) + " " + text); nested = false; break;
                case BlockType.Bullet: Line("- " + text); break;
                case BlockType.Number: Line($"{number}. {text}"); break;
                case BlockType.Todo: Line($"- [{(b.Checked ? 'x' : ' ')}] {text}"); break;
                case BlockType.Toggle:
                    Line($"<details>\n<summary>{text}</summary>\n");
                    sb.Append(Write(b.Children, page, depth)).Append('\n');
                    Line("</details>");
                    continue;
                case BlockType.Quote: Line("> " + text.Replace("\n", "\n> ")); nested = false; break;
                case BlockType.Callout: Line($"> [!{b.Extra}]\n> " + text.Replace("\n", "\n> ")); nested = false; break;
                case BlockType.Code: Line($"```{b.Extra}\n{b.Text.Text}\n```"); break;
                case BlockType.Divider: Line("---"); break;
                case BlockType.Image: Line($"![{b.Text.Text}]({b.Ref})"); break;
                case BlockType.File or BlockType.Bookmark: Line($"[{(b.Text.Length > 0 ? text : b.Ref)}]({b.Ref})"); break;
                case BlockType.Page or BlockType.Database: Line($"[{page?.Invoke(b.Ref ?? "")?.Name ?? "Page"}]({PageLink}{b.Ref})"); break;
                case BlockType.Table:
                    var rows = b.Cells ?? [];
                    for (int r = 0; r < rows.Count; r++)
                    {
                        Line("| " + string.Join(" | ", rows[r].Select(c => WriteInline(c).Replace("|", "\\|").Replace("\n", "<br>"))) + " |");
                        if (r == 0) Line("|" + string.Concat(rows[r].Select(_ => " --- |")));
                    }
                    break;
                case BlockType.Contents: continue;
                case BlockType.Columns or BlockType.Column: sb.Append(Write(b.Children, page, depth)); continue;
                default: Line(LineStart().Replace(text, @"$1\$2")); nested = false; break;
            }
            if (b.Children.Count > 0) sb.Append(Write(b.Children, page, nested ? depth + 1 : depth));
        }
        return sb.ToString();
    }

    // ---- HTML

    static string E(string s) => WebUtility.HtmlEncode(s);

    static string HtmlInline(RichText t)
    {
        var sb = new StringBuilder();
        Runs(t, (s, marks) =>
        {
            string x = E(s).Replace("\n", "<br>");
            foreach (var m in marks)
                x = m.Kind switch
                {
                    MarkKind.Bold => $"<strong>{x}</strong>",
                    MarkKind.Italic => $"<em>{x}</em>",
                    MarkKind.Underline => $"<u>{x}</u>",
                    MarkKind.Strike => $"<s>{x}</s>",
                    MarkKind.Code => $"<code>{x}</code>",
                    MarkKind.Link when Uri.TryCreate(m.Value, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" or "mailto" => $"<a href=\"{E(m.Value!)}\">{x}</a>",
                    MarkKind.Page => $"<a href=\"{PageLink}{E(m.Value ?? "")}\">{x}</a>",
                    MarkKind.Highlight => $"<mark class=\"{E(m.Value ?? "")}\">{x}</mark>",
                    MarkKind.Color => $"<span class=\"{E(m.Value ?? "")}\">{x}</span>",
                    _ => x,
                };
            sb.Append(x);
        });
        return sb.ToString();
    }

    public static string Html(Page page, List<Block> blocks, Func<string, Page?> find)
    {
        var sb = new StringBuilder();
        void Body(List<Block> list)
        {
            for (int i = 0; i < list.Count; i++)
            {
                var b = list[i];
                string t = HtmlInline(b.Text);
                void Wrap(string open, string close) { sb.Append(open); Body(b.Children); sb.Append(close).Append('\n'); }
                if (b.Type is BlockType.Bullet or BlockType.Number or BlockType.Todo)
                {
                    string tag = b.Type == BlockType.Number ? "ol" : "ul";
                    if (i == 0 || list[i - 1].Type != b.Type) sb.Append('<').Append(tag).Append(b.Type == BlockType.Todo ? " class=\"todo\"" : "").Append(">\n");
                    Wrap("<li>" + (b.Type == BlockType.Todo ? $"<input type=\"checkbox\" disabled{(b.Checked ? " checked" : "")}> " : "") + t, "</li>");
                    if (i + 1 == list.Count || list[i + 1].Type != b.Type) sb.Append("</").Append(tag).Append(">\n");
                    continue;
                }
                switch (b.Type)
                {
                    case BlockType.Heading1 or BlockType.Heading2 or BlockType.Heading3:
                        int level = b.Type - BlockType.Heading1 + 2;
                        Wrap($"<h{level}>{t}</h{level}>", ""); break;
                    case BlockType.Toggle: Wrap($"<details{(b.Collapsed ? "" : " open")}><summary>{t}</summary>", "</details>"); break;
                    case BlockType.Quote: Wrap($"<blockquote>{t}", "</blockquote>"); break;
                    case BlockType.Callout: Wrap($"<aside><span>{E(b.Extra ?? "")}</span> {t}", "</aside>"); break;
                    case BlockType.Code: sb.Append($"<pre><code>{E(b.Text.Text)}</code></pre>\n"); break;
                    case BlockType.Divider: sb.Append("<hr>\n"); break;
                    case BlockType.Image: sb.Append($"<figure><img src=\"{E(b.Ref ?? "")}\" alt=\"\"><figcaption>{t}</figcaption></figure>\n"); break;
                    case BlockType.File or BlockType.Bookmark: sb.Append($"<p><a href=\"{E(b.Ref ?? "")}\">{(t.Length > 0 ? t : E(b.Ref ?? ""))}</a></p>\n"); break;
                    case BlockType.Page or BlockType.Database: sb.Append($"<p><a href=\"{PageLink}{E(b.Ref ?? "")}\">{E(find(b.Ref ?? "")?.Name ?? "Page")}</a></p>\n"); break;
                    case BlockType.Table:
                        sb.Append("<table>");
                        foreach (var r in b.Cells ?? []) sb.Append("<tr>").Append(string.Concat(r.Select(c => $"<td>{HtmlInline(c)}</td>"))).Append("</tr>");
                        sb.Append("</table>\n"); break;
                    case BlockType.Columns: Wrap("<div class=\"cols\">", "</div>"); break;
                    case BlockType.Column: Wrap("<div>", "</div>"); break;
                    case BlockType.Contents: break;
                    default: Wrap($"<p>{t}</p>", ""); break;
                }
            }
        }
        Body(blocks);
        return $$"""
            <!doctype html>
            <html><head><meta charset="utf-8"><title>{{E(page.Name)}}</title><style>
            body{font:16px/1.6 system-ui,sans-serif;max-width:46rem;margin:3rem auto;padding:0 1rem;color:#1d2433}
            pre,aside{background:#eef3f3;padding:.8rem 1rem;border-radius:6px;overflow:auto}blockquote{border-left:3px solid #0b7a75;margin:0;padding-left:1rem}
            table{border-collapse:collapse}td{border:1px solid #cfd8dc;padding:.3rem .6rem}img{max-width:100%}.cols{display:flex;gap:2rem}.cols>div{flex:1}.todo{list-style:none;padding-left:.5rem}
            </style></head><body><h1>{{E($"{page.Icon} {page.Name}".Trim())}}</h1>
            {{sb}}</body></html>
            """;
    }
}
