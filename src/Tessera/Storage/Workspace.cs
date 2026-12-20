using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Tessera.Model;
using Tessera.Sync;

namespace Tessera.Storage;

public sealed record SearchHit(Page Page, string Snippet);
public sealed record Comment(string Id, string PageId, string? Author, string Text, DateTime Created, bool Resolved);
/// <summary>A local change the server does not have yet. Count tells whether it changed again while it was being sent.</summary>
public sealed record Pending(string Kind, string Id, long Rev, bool Deleted, JsonObject? Data, long Count);
public sealed record Version(long Id, DateTime At, string Title, string Content);

/// <summary>
/// All user data: one SQLite file plus a folder of attachments. Page details stay in memory,
/// page contents are read on demand.
/// </summary>
public sealed class Workspace : IDisposable
{
    readonly SqliteConnection _db;
    readonly FileStream _lock;
    public string Dir { get; }
    public string Files { get; }
    public Dictionary<string, Page> Pages { get; } = [];
    /// <summary>Raised when the page tree, a page's details or a row's values change.</summary>
    public event Action? Changed;
    /// <summary>Raised before changes from the server are applied, so that open editors save first.</summary>
    public event Action? Flushing;
    /// <summary>Raised with the page id after the server changed a page's content.</summary>
    public event Action<string>? ContentChanged;
    /// <summary>Raised when there is something new to send.</summary>
    public event Action? Dirty;
    /// <summary>The signed-in account, when this workspace lives on a server.</summary>
    public string? Me { get; set; }
    public bool ReadOnly { get; set; }
    public List<Member> Members { get; private set; } = [];

    public static string DefaultDir => Environment.GetEnvironmentVariable("TESSERA_DATA") is { Length: > 0 } dir ? dir
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create), "Tessera");

    /// <summary>Throws IOException when another copy of the program has this workspace open.</summary>
    public Workspace(string dir)
    {
        Dir = dir;
        Files = Path.Combine(dir, "files");
        Directory.CreateDirectory(Files);
        // Two programs writing the same workspace would overwrite each other's pages.
        _lock = new FileStream(Path.Combine(dir, "workspace.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        _db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(dir, "workspace.db"), Pooling = false }.ToString());
        _db.Open();
        Run("""
            PRAGMA journal_mode=WAL;
            PRAGMA synchronous=NORMAL;
            CREATE TABLE IF NOT EXISTS pages(id TEXT PRIMARY KEY, parent TEXT, title TEXT NOT NULL, sort REAL NOT NULL,
                created TEXT NOT NULL, updated TEXT NOT NULL, trashed TEXT, meta TEXT NOT NULL, content TEXT NOT NULL DEFAULT '[]',
                editor TEXT, rev INTEGER NOT NULL DEFAULT 0, base TEXT, dirty INTEGER NOT NULL DEFAULT 1);
            CREATE TABLE IF NOT EXISTS links(src TEXT NOT NULL, dst TEXT NOT NULL, PRIMARY KEY(src, dst)) WITHOUT ROWID;
            CREATE INDEX IF NOT EXISTS links_dst ON links(dst);
            CREATE TABLE IF NOT EXISTS history(id INTEGER PRIMARY KEY, page TEXT NOT NULL, at TEXT NOT NULL, title TEXT NOT NULL, content TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS history_page ON history(page, id);
            CREATE TABLE IF NOT EXISTS comments(id TEXT PRIMARY KEY, page TEXT NOT NULL, author TEXT, text TEXT NOT NULL, created TEXT NOT NULL,
                resolved INTEGER NOT NULL DEFAULT 0, rev INTEGER NOT NULL DEFAULT 0, dirty INTEGER NOT NULL DEFAULT 1);
            CREATE TABLE IF NOT EXISTS files(name TEXT PRIMARY KEY, rev INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE IF NOT EXISTS gone(kind TEXT NOT NULL, id TEXT NOT NULL, rev INTEGER NOT NULL, PRIMARY KEY(kind, id));
            CREATE TABLE IF NOT EXISTS settings(key TEXT PRIMARY KEY, value TEXT NOT NULL);
            CREATE VIRTUAL TABLE IF NOT EXISTS search USING fts5(id UNINDEXED, title, body, tokenize="unicode61 remove_diacritics 2");
            """);
        foreach (var r in Query("SELECT id,parent,title,sort,created,updated,trashed,meta,editor FROM pages"))
        {
            var p = Json.Read<Page>((string)r[7]!);
            (p.Id, p.ParentId, p.Title, p.Sort) = ((string)r[0]!, (string?)r[1], (string)r[2]!, Convert.ToDouble(r[3], CultureInfo.InvariantCulture));
            (p.Created, p.Updated) = (Time((string)r[4]!), Time((string)r[5]!));
            p.Trashed = r[6] is string t ? Time(t) : null;
            p.Editor = (string?)r[8];
            Pages[p.Id] = p;
        }
        if (this["members"] is { Length: > 0 } members) Members = Json.Read<List<Member>>(members);
        Backup();
    }

    // ---- pages

    public Page Create(string? parentId = null, string title = "", Schema? schema = null, Dictionary<string, string>? props = null)
    {
        var page = new Page { ParentId = parentId, Title = title, Schema = schema, Sort = NextSort(parentId), Props = props ?? [], Editor = Me };
        Pages[page.Id] = page;
        Write(page, "[]");
        Index(page, []);
        Changed?.Invoke();
        return page;
    }

    double NextSort(string? parentId) => Pages.Values.Where(p => p.ParentId == parentId).Select(p => p.Sort).DefaultIfEmpty(0).Max() + 1;

    void Write(Page p, string? content)
    {
        var args = new (string, object?)[]
        {
            ("$id", p.Id), ("$parent", p.ParentId), ("$title", p.Title), ("$sort", p.Sort), ("$created", Time(p.Created)),
            ("$updated", Time(p.Updated)), ("$trashed", p.Trashed is { } t ? Time(t) : null), ("$meta", Json.Write(p)), ("$content", content ?? "[]"), ("$editor", p.Editor),
        };
        Run($"""
            INSERT INTO pages(id,parent,title,sort,created,updated,trashed,meta,content,editor)
            VALUES($id,$parent,$title,$sort,$created,$updated,$trashed,$meta,$content,$editor)
            ON CONFLICT(id) DO UPDATE SET parent=$parent,title=$title,sort=$sort,updated=$updated,trashed=$trashed,meta=$meta,editor=$editor,dirty=dirty+1
            {(content is null ? "" : ",content=$content")}
            """, args);
        Dirty?.Invoke();
    }

    /// <summary>Saves title, icon, values and other details (not the content).</summary>
    public void Save(Page p, bool touch = true)
    {
        if (!Pages.ContainsKey(p.Id)) return;
        if (touch) Touch(p);
        Write(p, null);
        Run("UPDATE search SET title=$t WHERE id=$id", ("$t", p.Title), ("$id", p.Id));
        Changed?.Invoke();
    }

    void Touch(Page p) => (p.Updated, p.Editor) = (DateTime.UtcNow, Me);

    public List<Block> Content(string id)
    {
        var json = Query("SELECT content FROM pages WHERE id=$id", ("$id", id)).FirstOrDefault()?[0] as string;
        var blocks = json is null ? [] : Json.Read<List<Block>>(json);
        // A mention shows the page's current name, not the one it had when it was typed.
        foreach (var text in Block.Walk(blocks).SelectMany(b => b.Texts()).Where(t => t.Marks.Any(m => m.Kind == MarkKind.Page)))
            foreach (var m in text.Marks.Where(m => m.Kind == MarkKind.Page).OrderByDescending(m => m.Start).ToList())
                if (Pages.TryGetValue(m.Value ?? "", out var target) && text.Text[m.Start..m.End] != target.Name)
                {
                    text.Delete(m.Start, m.End - m.Start);
                    text.Insert(m.Start, new RichText(target.Name) { Marks = [m with { Start = 0, End = target.Name.Length }] });
                }
        return blocks;
    }

    public void SaveContent(Page page, List<Block> blocks)
    {
        if (!Pages.ContainsKey(page.Id)) return;
        var json = Json.Write(blocks);
        using (var tx = _db.BeginTransaction())
        {
            Snapshot(page, json);
            Touch(page);
            Write(page, json);
            Index(page, blocks);
            tx.Commit();
        }
        Changed?.Invoke();
    }

    void Index(Page page, List<Block> blocks)
    {
        var all = Block.Walk(blocks).ToList();
        Run("DELETE FROM search WHERE id=$id; INSERT INTO search(id,title,body) VALUES($id,$title,$body)", ("$id", page.Id), ("$title", page.Title),
            ("$body", string.Join('\n', all.SelectMany(b => b.Texts()).Select(t => t.Text).Where(t => t.Length > 0))));
        Run("DELETE FROM links WHERE src=$id", ("$id", page.Id));
        var targets = all.Where(b => b.Type is BlockType.Page or BlockType.Database).Select(b => b.Ref)
            .Concat(all.SelectMany(b => b.Texts()).SelectMany(t => t.Marks).Where(m => m.Kind == MarkKind.Page).Select(m => m.Value));
        foreach (var dst in targets.OfType<string>().Distinct())
            Run("INSERT OR IGNORE INTO links VALUES($s,$d)", ("$s", page.Id), ("$d", dst));
    }

    /// <summary>Keeps the stored content as a version before it is replaced, at most once every ten minutes.</summary>
    void Snapshot(Page page, string newContent)
    {
        var old = Query("SELECT content FROM pages WHERE id=$id", ("$id", page.Id)).FirstOrDefault()?[0] as string;
        if (old is null or "[]" || old == newContent) return;
        var last = Query("SELECT at FROM history WHERE page=$id ORDER BY id DESC LIMIT 1", ("$id", page.Id)).FirstOrDefault()?[0] as string;
        if (last is not null && DateTime.UtcNow - Time(last) < TimeSpan.FromMinutes(10)) return;
        AddVersion(page, old);
    }

    void AddVersion(Page page, string content) => Run("""
        INSERT INTO history(page,at,title,content) VALUES($id,$at,$title,$content);
        DELETE FROM history WHERE page=$id AND id NOT IN (SELECT id FROM history WHERE page=$id ORDER BY id DESC LIMIT 50);
        """, ("$id", page.Id), ("$at", Time(DateTime.UtcNow)), ("$title", page.Title), ("$content", content));

    public List<Version> History(Page page) => [.. Query("SELECT id,at,title,content FROM history WHERE page=$id ORDER BY id DESC", ("$id", page.Id))
        .Select(r => new Version((long)r[0]!, Time((string)r[1]!), (string)r[2]!, (string)r[3]!))];

    public void Restore(Page page, Version v)
    {
        AddVersion(page, Json.Write(Content(page.Id)));
        SaveContent(page, Json.Read<List<Block>>(v.Content));
    }

    public IEnumerable<Page> Children(string? parentId) =>
        Pages.Values.Where(p => p.ParentId == parentId && p.Trashed is null).OrderBy(p => p.Sort);

    public Page? Parent(Page p) => p.ParentId is { } id ? Pages.GetValueOrDefault(id) : null;

    /// <summary>From the top-level page down to the page itself.</summary>
    public List<Page> Path_(Page page)
    {
        var path = new List<Page>();
        for (Page? p = page; p is not null && !path.Contains(p); p = Parent(p)) path.Insert(0, p);
        return path;
    }

    public bool IsTrashed(Page p) => Path_(p).Any(x => x.Trashed is not null);
    public bool IsRow(Page p) => Parent(p)?.IsDatabase == true;

    /// <summary>Moves a page under a new parent, before the given sibling (or last). Refuses to create a loop.</summary>
    public bool Move(Page page, string? parentId, Page? before = null)
    {
        if (parentId is not null && Path_(Pages[parentId]).Contains(page)) return false;
        var siblings = Pages.Values.Where(p => p.ParentId == parentId && p != page).OrderBy(p => p.Sort).ToList();
        int at = before is null ? siblings.Count : siblings.IndexOf(before);
        siblings.Insert(at < 0 ? siblings.Count : at, page);
        page.ParentId = parentId;
        using (var tx = _db.BeginTransaction())
        {
            for (int i = 0; i < siblings.Count; i++)
                if (siblings[i].Sort != i + 1 || siblings[i] == page) { siblings[i].Sort = i + 1; Write(siblings[i], null); }
            tx.Commit();
        }
        Changed?.Invoke();
        return true;
    }

    public void SetTrashed(Page page, bool trashed)
    {
        page.Trashed = trashed ? DateTime.UtcNow : null;
        // A restored page whose parent is gone or still in the trash would be unreachable.
        if (!trashed && page.ParentId is { } id && (!Pages.TryGetValue(id, out var parent) || IsTrashed(parent)))
        {
            page.ParentId = null;
            page.Sort = NextSort(null);
        }
        Save(page, touch: false);
    }

    public void DeleteForever(Page page)
    {
        using (var tx = _db.BeginTransaction())
        {
            foreach (var p in Descendants(page).Prepend(page).ToList())
            {
                Run("""
                    INSERT OR REPLACE INTO gone SELECT 'page',id,rev FROM pages WHERE id=$id AND rev>0;
                    DELETE FROM pages WHERE id=$id; DELETE FROM search WHERE id=$id; DELETE FROM links WHERE src=$id;
                    DELETE FROM history WHERE page=$id; DELETE FROM comments WHERE page=$id;
                    """, ("$id", p.Id));
                Pages.Remove(p.Id);
            }
            tx.Commit();
        }
        Dirty?.Invoke();
        Changed?.Invoke();
    }

    public IEnumerable<Page> Descendants(Page page) =>
        Pages.Values.Where(p => p.ParentId == page.Id).ToList().SelectMany(p => Descendants(p).Prepend(p));

    /// <summary>Copies a page with everything below it; links inside the copy point to the copied pages.</summary>
    public Page Duplicate(Page source)
    {
        var all = Descendants(source).Where(p => !IsTrashed(p) || IsTrashed(source)).Prepend(source).ToList();
        var ids = all.ToDictionary(p => p.Id, _ => Ids.New());
        string Remap(string json) => ids.Aggregate(json, (s, kv) => s.Replace(kv.Key, kv.Value));
        Page? copy = null;
        using (var tx = _db.BeginTransaction())
        {
            foreach (var p in all)
            {
                var c = Json.Read<Page>(Remap(Json.Write(p)));
                (c.Id, c.Title, c.Sort) = (ids[p.Id], p == source ? p.Name + " (copy)" : p.Title, p == source ? NextSort(p.ParentId) : p.Sort);
                c.ParentId = p == source ? p.ParentId : ids[p.ParentId!];
                c.Favorite = false;
                var blocks = Json.Read<List<Block>>(Remap(Json.Write(Content(p.Id))));
                Pages[c.Id] = c;
                Write(c, Json.Write(blocks));
                Index(c, blocks);
                copy ??= c;
            }
            tx.Commit();
        }
        Changed?.Invoke();
        return copy!;
    }

    // ---- search, links, comments, settings

    public List<SearchHit> Search(string text)
    {
        var words = text.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries).Select(w => $"\"{w.Replace("\"", "\"\"")}\"*").ToList();
        if (words.Count == 0)
            return [.. Pages.Values.Where(p => !IsTrashed(p)).OrderByDescending(p => p.Updated).Take(12).Select(p => new SearchHit(p, ""))];
        return [.. Query("""
                SELECT id, snippet(search,2,'','','…',12) FROM search WHERE search MATCH $q ORDER BY bm25(search,0,8,1) LIMIT 60
                """, ("$q", string.Join(' ', words)))
            .Where(r => Pages.TryGetValue((string)r[0]!, out var p) && !IsTrashed(p)).Take(30)
            .Select(r => new SearchHit(Pages[(string)r[0]!], ((string)r[1]!).ReplaceLineEndings(" ")))];
    }

    public List<Page> Backlinks(Page page) => [.. Query("SELECT src FROM links WHERE dst=$id", ("$id", page.Id))
        .Select(r => Pages.GetValueOrDefault((string)r[0]!)).OfType<Page>().Where(p => p != page && !IsTrashed(p))];

    public List<Comment> Comments(Page page) => [.. Query("SELECT id,author,text,created,resolved FROM comments WHERE page=$id ORDER BY created", ("$id", page.Id))
        .Select(r => new Comment((string)r[0]!, page.Id, (string?)r[1], (string)r[2]!, Time((string)r[3]!), (long)r[4]! != 0))];

    public void AddComment(Page page, string text)
    {
        Run("INSERT INTO comments(id,page,author,text,created) VALUES($i,$p,$a,$t,$c)",
            ("$i", Ids.New()), ("$p", page.Id), ("$a", Me), ("$t", text), ("$c", Time(DateTime.UtcNow)));
        Dirty?.Invoke();
    }

    public void SetResolved(Comment c, bool resolved)
    {
        Run("UPDATE comments SET resolved=$r,dirty=dirty+1 WHERE id=$id", ("$r", resolved ? 1 : 0), ("$id", c.Id));
        Dirty?.Invoke();
    }

    public void DeleteComment(Comment c)
    {
        Run("INSERT OR REPLACE INTO gone SELECT 'comment',id,rev FROM comments WHERE id=$id AND rev>0; DELETE FROM comments WHERE id=$id", ("$id", c.Id));
        Dirty?.Invoke();
    }

    public string? this[string key]
    {
        get => Query("SELECT value FROM settings WHERE key=$k", ("$k", key)).FirstOrDefault()?[0] as string;
        set => Run("INSERT INTO settings VALUES($k,$v) ON CONFLICT(key) DO UPDATE SET value=$v", ("$k", key), ("$v", value ?? ""));
    }

    // ---- attachments

    /// <summary>Copies a file into the workspace and returns its stored name.</summary>
    public string Attach(string path)
    {
        var name = Ids.New()[..8] + "-" + Path.GetFileName(path);
        File.Copy(path, Path.Combine(Files, name));
        Run("INSERT INTO files(name) VALUES($n)", ("$n", name));
        Dirty?.Invoke();
        return name;
    }

    public string FilePath(string name) => Path.Combine(Files, Path.GetFileName(name));

    // ---- sync (used by SyncClient)

    public void SetMembers(WorkspaceInfo info)
    {
        ReadOnly = info.Role == Roles.Viewer;
        if (Members.SequenceEqual(info.Members)) return;
        Members = info.Members;
        this["members"] = Json.Write(Members);
        Changed?.Invoke();
    }

    public List<Pending> PendingChanges()
    {
        var result = new List<Pending>();
        foreach (var r in Query("SELECT id,rev,dirty,parent,title,sort,created,updated,trashed,meta,content,editor FROM pages WHERE dirty>0 ORDER BY created"))
            result.Add(new Pending("page", (string)r[0]!, (long)r[1]! is < 0 and var n ? -n - 1 : (long)r[1]!, false, PageData(r, 3), (long)r[2]!));
        foreach (var r in Query("SELECT id,rev,dirty,page,author,text,created,resolved FROM comments WHERE dirty>0"))
            result.Add(new Pending("comment", (string)r[0]!, (long)r[1]!, false, new JsonObject
            {
                ["page"] = (string)r[3]!, ["author"] = (string?)r[4], ["text"] = (string)r[5]!, ["created"] = (string)r[6]!, ["resolved"] = (long)r[7]! != 0,
            }, (long)r[2]!));
        foreach (var r in Query("SELECT kind,id,rev FROM gone")) result.Add(new Pending((string)r[0]!, (string)r[1]!, (long)r[2]!, true, null, 0));
        return result;
    }

    static JsonObject PageData(object?[] r, int i) => new()
    {
        ["parent"] = (string?)r[i], ["title"] = (string)r[i + 1]!, ["sort"] = Convert.ToDouble(r[i + 2], CultureInfo.InvariantCulture),
        ["created"] = (string)r[i + 3]!, ["updated"] = (string)r[i + 4]!, ["trashed"] = (string?)r[i + 5],
        ["meta"] = JsonNode.Parse((string)r[i + 6]!), ["content"] = JsonNode.Parse((string)r[i + 7]!), ["editor"] = (string?)r[i + 8],
    };

    /// <summary>The server accepted a change. It stays pending if it was edited again in the meantime.</summary>
    public void Accepted(Pending p, long rev)
    {
        if (p.Deleted) Run("DELETE FROM gone WHERE kind=$k AND id=$id", ("$k", p.Kind), ("$id", p.Id));
        else if (p.Kind == "comment") Run("UPDATE comments SET rev=$r,dirty=CASE WHEN dirty=$c THEN 0 ELSE dirty END WHERE id=$id", ("$r", rev), ("$c", p.Count), ("$id", p.Id));
        else Run("UPDATE pages SET rev=$r,base=$b,dirty=CASE WHEN dirty=$c THEN 0 ELSE dirty END WHERE id=$id",
            ("$r", rev), ("$b", p.Data!.ToJsonString()), ("$c", p.Count), ("$id", p.Id));
    }

    /// <summary>Takes over changes from the server, merging them with local changes that were not sent yet.</summary>
    public void Apply(IEnumerable<Record> records)
    {
        Flushing?.Invoke();
        var contents = new List<string>();
        using (var tx = _db.BeginTransaction())
        {
            foreach (var r in records)
            {
                if (r.Kind == "page") { if (ApplyPage(r)) contents.Add(r.Id); }
                else if (r.Kind == "comment") ApplyComment(r);
                else if (r.Kind == "file" && !r.Deleted)
                    Run("INSERT INTO files VALUES($n,$r) ON CONFLICT(name) DO UPDATE SET rev=$r", ("$n", r.Id), ("$r", r.Rev));
            }
            tx.Commit();
        }
        // Two people can each move one page into the other; neither would be reachable any more.
        foreach (var id in contents)
            if (Pages.TryGetValue(id, out var p) && Path_(p)[0].ParentId is { } top && Pages.ContainsKey(top)) { p.ParentId = null; Save(p); }
        foreach (var id in contents) ContentChanged?.Invoke(id);
        Changed?.Invoke();
    }

    bool ApplyPage(Record r)
    {
        var row = Query("SELECT rev,dirty,base,parent,title,sort,created,updated,trashed,meta,content,editor FROM pages WHERE id=$id", ("$id", r.Id)).FirstOrDefault();
        bool dirty = row is not null && (long)row[1]! > 0;
        if (row is not null && (long)row[0]! >= r.Rev) return false;
        if (r.Deleted)
        {
            Run("DELETE FROM gone WHERE kind='page' AND id=$id", ("$id", r.Id));
            if (row is null) return false;
            // Somebody deleted the page while there are unsent edits here: keep it, the next push brings it back.
            if (dirty) { Run("UPDATE pages SET rev=$r,base=NULL WHERE id=$id", ("$r", r.Rev), ("$id", r.Id)); return false; }
            Run("DELETE FROM pages WHERE id=$id; DELETE FROM search WHERE id=$id; DELETE FROM links WHERE src=$id; DELETE FROM comments WHERE page=$id", ("$id", r.Id));
            Pages.Remove(r.Id);
            return true;
        }
        Run("DELETE FROM gone WHERE kind='page' AND id=$id", ("$id", r.Id));
        var remote = (JsonObject)r.Data!;
        if (row is not null && (long)row[0]! < 0) // see ServerWasRestored
        {
            if (string.CompareOrdinal((string)row[7]!, (string?)remote["updated"]) > 0)
            {
                // Stays below zero until the server has taken it: when others connect at the same moment, their older copy must not be merged in either.
                Run("UPDATE pages SET rev=$r WHERE id=$id", ("$r", -r.Rev - 1), ("$id", r.Id));
                return false;
            }
            dirty = false;
        }
        var data = dirty ? Merge.Page(row![2] is string b ? JsonNode.Parse(b) as JsonObject : null, PageData(row, 3), remote) : remote;
        var page = Json.Read<Page>(data["meta"]!.ToJsonString());
        (page.Id, page.ParentId, page.Title, page.Sort) = (r.Id, (string?)data["parent"], (string?)data["title"] ?? "", (double)data["sort"]!);
        (page.Created, page.Updated, page.Editor) = (Time((string)data["created"]!), Time((string)data["updated"]!), (string?)data["editor"]);
        page.Trashed = (string?)data["trashed"] is { } t ? Time(t) : null;
        // Open views hold on to the page object, so it is updated in place.
        if (Pages.TryGetValue(r.Id, out var existing)) { existing.Take(page); page = existing; }
        else Pages[r.Id] = page;
        var blocks = Json.Read<List<Block>>(data["content"]!.ToJsonString());
        var content = Json.Write(blocks);
        if (row is not null) Snapshot(page, content);
        Write(page, content);
        Run("UPDATE pages SET rev=$r,base=$b,dirty=$d WHERE id=$id", ("$r", r.Rev), ("$b", remote.ToJsonString()),
            ("$d", dirty && !JsonNode.DeepEquals(data, remote) ? (long)row![1]! + 1 : 0), ("$id", r.Id));
        Index(page, blocks);
        return true;
    }

    void ApplyComment(Record r)
    {
        Run("DELETE FROM gone WHERE kind='comment' AND id=$id", ("$id", r.Id));
        if (r.Deleted) { Run("DELETE FROM comments WHERE id=$id", ("$id", r.Id)); return; }
        Run("""
            INSERT INTO comments(id,page,author,text,created,resolved,rev,dirty) VALUES($id,$p,$a,$t,$c,$s,$r,0)
            ON CONFLICT(id) DO UPDATE SET author=$a,text=$t,resolved=$s,rev=$r,dirty=0 WHERE rev<$r
            """, ("$id", r.Id), ("$p", (string?)r.Data!["page"]), ("$a", (string?)r.Data["author"]), ("$t", (string?)r.Data["text"]),
            ("$c", (string?)r.Data["created"]), ("$s", (bool?)r.Data["resolved"] == true ? 1 : 0), ("$r", r.Rev));
    }

    public List<string> FilesToSend() => [.. Query("SELECT name FROM files WHERE rev=0").Select(r => (string)r[0]!).Where(n => File.Exists(FilePath(n)))];
    public List<string> FilesToFetch() => [.. Query("SELECT name FROM files WHERE rev>0").Select(r => (string)r[0]!).Where(n => !File.Exists(FilePath(n)))];
    public void FileSent(string name, long rev) => Run("UPDATE files SET rev=$r WHERE name=$n", ("$r", rev), ("$n", name));
    public void FileFetched()
    {
        Flushing?.Invoke(); // or an open page would go back to what was saved last
        foreach (var id in Pages.Keys.ToList()) ContentChanged?.Invoke(id);
        Changed?.Invoke();
    }

    /// <summary>Forgets what a server knows, so that everything is sent again to the next one.</summary>
    public void ResetSync()
    {
        Run("UPDATE pages SET rev=0,base=NULL,dirty=1; UPDATE comments SET rev=0,dirty=1; UPDATE files SET rev=0; DELETE FROM gone; DELETE FROM settings WHERE key IN ('cursor','members','epoch')");
        (Members, Me, ReadOnly) = ([], null, false);
    }

    /// <summary>The server was set back to a backup. Everything is compared again; of each page the newer version stays, and what the backup lacks is sent.
    /// Until then a page has the revision -1 - N, where N is the one on the server.</summary>
    public void ServerWasRestored() =>
        Run("UPDATE pages SET rev=-1,base=NULL,dirty=dirty+1; UPDATE comments SET rev=0,dirty=dirty+1; UPDATE files SET rev=0; DELETE FROM settings WHERE key='cursor'");

    // ---- database plumbing

    /// <summary>One copy per day, the last seven are kept.</summary>
    void Backup()
    {
        var dir = Path.Combine(Dir, "backups");
        var target = Path.Combine(dir, $"workspace-{DateTime.Now:yyyy-MM-dd}.db");
        if (Pages.Count == 0 || File.Exists(target)) return;
        Directory.CreateDirectory(dir);
        Run("VACUUM INTO $f", ("$f", target));
        foreach (var old in Directory.GetFiles(dir, "workspace-*.db").OrderDescending().Skip(7)) File.Delete(old);
    }

    static string Time(DateTime t) => t.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
    static DateTime Time(string s) => DateTime.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    SqliteCommand Command(string sql, (string, object?)[] args)
    {
        var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (k, v) in args) cmd.Parameters.AddWithValue(k, v ?? DBNull.Value);
        return cmd;
    }

    void Run(string sql, params (string, object?)[] args)
    {
        using var cmd = Command(sql, args);
        cmd.ExecuteNonQuery();
    }

    List<object?[]> Query(string sql, params (string, object?)[] args)
    {
        using var cmd = Command(sql, args);
        using var reader = cmd.ExecuteReader();
        var rows = new List<object?[]>();
        while (reader.Read())
            rows.Add([.. Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? null : reader.GetValue(i))]);
        return rows;
    }

    public void Dispose()
    {
        _db.Dispose();
        _lock.Dispose();
    }
}
