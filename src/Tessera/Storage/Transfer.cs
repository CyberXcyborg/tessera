using System.IO.Compression;
using System.Text.RegularExpressions;
using Tessera.Database;
using Tessera.Model;

namespace Tessera.Storage;

/// <summary>Export to folders of Markdown, HTML and CSV, and import of such files (also of ZIP exports from other programs).</summary>
public static partial class Transfer
{
    public static string Safe(string name)
    {
        name = string.Concat(name.Select(c => char.IsControl(c) || "/\\:*?\"<>|".Contains(c) ? '-' : c)).Trim(' ', '.');
        return name.Length == 0 ? "Untitled" : name.Length > 80 ? name[..80].TrimEnd() : name;
    }

    /// <summary>Writes the page and everything below it into the folder. Never overwrites existing files.</summary>
    public static void Export(Workspace ws, Page page, string dir, bool html) => Export(ws, [page], dir, html);

    public static void Export(Workspace ws, IEnumerable<Page> pages, string dir, bool html)
    {
        // All names are chosen first, so that links between the pages can become links between the files.
        var files = new Dictionary<string, string>();
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Plan(Page page, string dir)
        {
            string name = Safe(page.Name), ext = page.IsDatabase ? ".csv" : html ? ".html" : ".md";
            for (int n = 2; !taken.Add(Path.Combine(dir, name)) || File.Exists(Path.Combine(dir, name + ext)) || Directory.Exists(Path.Combine(dir, name)); n++) name = $"{Safe(page.Name)} {n}";
            files[page.Id] = Path.Combine(dir, name + ext);
            foreach (var child in ws.Children(page.Id))
                if (!page.IsDatabase || ws.Content(child.Id).Any(b => b.Type != BlockType.Text || b.Text.Length > 0)) Plan(child, Path.Combine(dir, name));
        }
        foreach (var page in pages.ToList()) Plan(page, dir);
        foreach (var (id, path) in files) Write(ws, ws.Pages[id], path, html, files);
    }

    [GeneratedRegex(Markdown.PageLink + "([0-9a-f]+)")] private static partial Regex Links();

    static void Write(Workspace ws, Page page, string path, bool html, Dictionary<string, string> files)
    {
        string dir = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);
        if (page.IsDatabase) { File.WriteAllText(path, new Rows(ws, page).ToCsv(), new System.Text.UTF8Encoding(true)); return; }
        var blocks = ws.Content(page.Id);
        foreach (var b in Block.Walk(blocks).Where(b => b.Type is BlockType.Image or BlockType.File && b.Ref is not null && File.Exists(ws.FilePath(b.Ref))))
        {
            Directory.CreateDirectory(Path.Combine(dir, "files"));
            File.Copy(ws.FilePath(b.Ref!), Path.Combine(dir, "files", Path.GetFileName(b.Ref!)), true);
            b.Ref = "files/" + Uri.EscapeDataString(b.Ref!);
        }
        Page? Find(string id) => ws.Pages.GetValueOrDefault(id);
        var text = html ? Markdown.Html(page, blocks, Find) : $"# {Markdown.WriteInline(new RichText($"{page.Icon} {page.Name}".Trim()))}\n\n{Markdown.Write(blocks, Find)}";
        File.WriteAllText(path, Links().Replace(text, m => files.TryGetValue(m.Groups[1].Value, out var to)
            ? string.Join('/', Path.GetRelativePath(dir, to).Split(Path.DirectorySeparatorChar).Select(Uri.EscapeDataString)) : m.Value));
    }

    [GeneratedRegex(@"\s+[0-9a-f]{32}(_all)?$")] private static partial Regex IdSuffix();
    static string Title(string path) => IdSuffix().Replace(Path.GetFileNameWithoutExtension(path), "");

    /// <summary>Imports files, folders or ZIP archives and returns the new top-level pages.</summary>
    public static List<Page> Import(Workspace ws, IEnumerable<string> paths, string? parent = null)
    {
        var made = new Dictionary<string, Page>(StringComparer.OrdinalIgnoreCase);
        var top = new List<Page>();
        foreach (var path in paths)
        {
            if (path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                var temp = Directory.CreateTempSubdirectory("tessera-import-").FullName;
                try
                {
                    ZipFile.ExtractToDirectory(path, temp);
                    foreach (var inner in Directory.GetFiles(temp, "*.zip", SearchOption.AllDirectories)) ZipFile.ExtractToDirectory(inner, Path.GetDirectoryName(inner)!, true);
                    top.AddRange(Folder(ws, temp, parent, made));
                    Link(ws, made);
                    made.Clear();
                }
                finally { Directory.Delete(temp, true); }
            }
            else if (Directory.Exists(path)) top.AddRange(Folder(ws, path, parent, made));
            else if (One(ws, path, parent, made) is { } page) top.Add(page);
        }
        Link(ws, made);
        return top;
    }

    static List<Page> Folder(Workspace ws, string dir, string? parent, Dictionary<string, Page> made)
    {
        var result = new List<Page>();
        var files = Directory.GetFiles(dir).Order().ToList();
        // Some exports contain a database twice: the current view, and "_all" with every row.
        files.RemoveAll(f => f.EndsWith(".csv") && files.Contains(f[..^4] + "_all.csv"));
        foreach (var f in files) if (One(ws, f, parent, made) is { } p) result.Add(p);
        foreach (var sub in Directory.GetDirectories(dir).Order())
        {
            var owner = result.FirstOrDefault(p => made.Any(m => m.Value == p && (m.Key == sub + "_all.csv" || Path.ChangeExtension(m.Key, null) == sub || Title(m.Key) == Title(sub + ".x") && Path.GetDirectoryName(m.Key) == dir)));
            if (owner is null)
            {
                if (Path.GetFileName(sub).StartsWith('.') || !Directory.EnumerateFiles(sub, "*", SearchOption.AllDirectories).Any(f => f.EndsWith(".md") || f.EndsWith(".csv"))) continue;
                result.Add(owner = ws.Create(parent, Title(sub + ".x")));
            }
            if (owner.IsDatabase) Rows_(ws, owner, sub, made); else Folder(ws, sub, owner.Id, made);
        }
        return result;
    }

    /// <summary>Gives the rows of an imported database the content of their page files.</summary>
    static void Rows_(Workspace ws, Page db, string dir, Dictionary<string, Page> made)
    {
        var rows = ws.Children(db.Id).ToList();
        foreach (var f in Directory.GetFiles(dir, "*.md"))
        {
            var (title, blocks) = Read(ws, f);
            if (rows.FirstOrDefault(r => r.Title == title) is not { } row) continue;
            rows.Remove(row);
            // The first lines repeat the property values that are already in the table.
            var names = db.Schema!.Properties.Select(p => p.Name + ": ").ToList();
            if (blocks.FirstOrDefault() is { Type: BlockType.Text } first && first.Text.Text.Split('\n').All(l => names.Any(l.StartsWith))) blocks.RemoveAt(0);
            ws.SaveContent(row, blocks);
            made[f] = row;
            if (Directory.Exists(Path.ChangeExtension(f, null))) Folder(ws, Path.ChangeExtension(f, null), row.Id, made);
        }
    }

    static Page? One(Workspace ws, string path, string? parent, Dictionary<string, Page> made)
    {
        Page page;
        switch (Path.GetExtension(path).ToLowerInvariant())
        {
            case ".md" or ".markdown" or ".txt":
                var (title, blocks) = Read(ws, path);
                page = ws.Create(parent, title);
                ws.SaveContent(page, blocks);
                break;
            case ".csv": page = Rows.FromCsv(ws, Title(path), File.ReadAllText(path), parent); break;
            default: return null;
        }
        // Links point to the view's file, also when the complete one was taken.
        if (path.EndsWith("_all.csv")) made[path[..^8] + ".csv"] = page;
        return made[path] = page;
    }

    static (string Title, List<Block> Blocks) Read(Workspace ws, string path)
    {
        var blocks = Markdown.Parse(File.ReadAllText(path));
        string title = Title(path);
        if (blocks.FirstOrDefault() is { Type: BlockType.Heading1 } h) { title = h.Text.Text.Trim(); blocks.RemoveAt(0); }
        string dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
        // Only files next to the document are taken, never files elsewhere on the disk.
        string? Near(string address) =>
            !address.Contains("://") && Path.GetFullPath(Path.Combine(dir, Uri.UnescapeDataString(address))) is var file && file.StartsWith(dir + Path.DirectorySeparatorChar) && File.Exists(file) ? file : null;
        foreach (var b in Block.Walk(blocks))
            if (b is { Type: BlockType.Image, Ref: { } picture })
            {
                if (Near(picture) is { } file) b.Ref = ws.Attach(file); else b.Type = BlockType.Bookmark;
            }
            // A line that is only a link to another kind of file is an attachment.
            else if (b.Type == BlockType.Text && b.Text.Marks is [{ Kind: MarkKind.Link, Start: 0, Value: { } address } m] && m.End == b.Text.Length
                && Path.GetExtension(address).ToLowerInvariant() is not (".md" or ".csv" or ".html") && Near(address) is { } attached)
                (b.Type, b.Ref, b.Text) = (BlockType.File, ws.Attach(attached), new RichText(b.Text.Text));
        return (title, blocks);
    }

    /// <summary>Turns links between the imported files into links between the new pages.</summary>
    static void Link(Workspace ws, Dictionary<string, Page> made)
    {
        foreach (var (path, page) in made.Where(m => !m.Value.IsDatabase))
        {
            var blocks = ws.Content(page.Id);
            bool changed = false;
            foreach (var b in Block.Walk(blocks))
                foreach (var t in b.Texts())
                    for (int i = 0; i < t.Marks.Count; i++)
                    {
                        var m = t.Marks[i];
                        if (m.Kind != MarkKind.Link || m.Value is null || m.Value.Contains("://")) continue;
                        if (!made.TryGetValue(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, Uri.UnescapeDataString(m.Value))), out var target)) continue;
                        changed = true;
                        t.Marks[i] = m with { Kind = MarkKind.Page, Value = target.Id };
                        if (b.Type == BlockType.Text && m.Start == 0 && m.End == t.Length) (b.Type, b.Ref, b.Text) = (target.IsDatabase ? BlockType.Database : BlockType.Page, target.Id, new RichText());
                    }
            if (changed) ws.SaveContent(page, blocks);
        }
    }
}
