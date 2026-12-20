using System.Text.RegularExpressions;
using Avalonia.Media;
using Tessera.UI;

namespace Tessera.Editor;

/// <summary>Simple colouring of comments, strings, numbers and common keywords.</summary>
// shortcut: one keyword list for all languages; use real grammars when wrong colours start to bother people.
static partial class Highlighter
{
    public static readonly string[] Languages = ["plain", "bash", "c", "cpp", "csharp", "css", "go", "html", "java", "javascript", "json", "kotlin", "lua", "markdown", "php", "python", "ruby", "rust", "sql", "swift", "typescript", "xml", "yaml"];

    [GeneratedRegex("""(?<s>"(?:\\.|[^"\\\n])*"|'(?:\\.|[^'\\\n])*'|`(?:\\.|[^`\\])*`)|(?<c>/\*[\s\S]*?\*/|<!--[\s\S]*?-->|//[^\n]*)|(?<h>\#[^\n]*)|(?<d>--[^\n]*)|(?<n>\b\d[\w.]*\b)|(?<w>\b[A-Za-z_]\w*\b)""")]
    private static partial Regex Token();

    static readonly HashSet<string> Keywords = [.. """
        abstract and as async await base bool boolean break byte case catch char class const continue def default defer del delete do double elif else end enum except export extends extern
        false final finally float fn for foreach from func function go if impl implements import in include inner int interface internal is join lambda let long match mod module mut namespace
        new nil none not null object or order override package pass private protected pub public raise readonly record ref return select self short sizeof static string struct super switch
        table template then this throw trait true try type typeof union unless unsigned until update use using val values var virtual void where while with yield group by insert into set create
        """.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)];

    public static IEnumerable<(int, int, IBrush)> Colors(string text, string? language)
    {
        if (language is null or "plain" or "markdown") yield break;
        bool hash = language is "python" or "bash" or "ruby" or "yaml" or "php", dash = language is "sql" or "lua";
        foreach (Match m in Token().Matches(text))
        {
            string? color = m.Groups["s"].Success ? "lime" : m.Groups["c"].Success || (hash && m.Groups["h"].Success) || (dash && m.Groups["d"].Success) ? "stone"
                : m.Groups["n"].Success ? "amber" : m.Groups["w"].Success && Keywords.Contains(language == "sql" ? m.Value.ToLowerInvariant() : m.Value) ? "violet" : null;
            if (color is not null) yield return (m.Index, m.Index + m.Length, Palette.Text(color));
        }
    }
}
