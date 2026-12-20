using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Tessera.Sync;

namespace Tessera.Server;

public sealed class Refused(int status, string message) : Exception(message) { public int Status => status; }

/// <summary>Accounts, workspaces and synced records in one SQLite file. Every call takes the same lock.</summary>
// shortcut: one lock and one connection, fine for a team; use a connection per request when hundreds of people sync at once.
public sealed class Store : IDisposable
{
    const int Iterations = 600_000;
    readonly SqliteConnection _db;
    readonly Lock _gate = new();
    public string Files { get; }
    readonly string _epoch;

    public Store(string dir)
    {
        Directory.CreateDirectory(dir);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Files = Path.Combine(dir, "files");
        _db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(dir, "server.db"), Pooling = false, ForeignKeys = true }.ToString());
        _db.Open();
        Run("""
            PRAGMA journal_mode=WAL;
            PRAGMA busy_timeout=5000;
            CREATE TABLE IF NOT EXISTS users(id TEXT PRIMARY KEY, email TEXT NOT NULL UNIQUE COLLATE NOCASE, name TEXT NOT NULL, password TEXT NOT NULL, created TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS tokens(hash TEXT PRIMARY KEY, user TEXT NOT NULL REFERENCES users(id) ON DELETE CASCADE, created TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS workspaces(id TEXT PRIMARY KEY, name TEXT NOT NULL, rev INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE IF NOT EXISTS members(workspace TEXT NOT NULL REFERENCES workspaces(id) ON DELETE CASCADE, user TEXT NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                role TEXT NOT NULL, PRIMARY KEY(workspace, user));
            CREATE TABLE IF NOT EXISTS invites(hash TEXT PRIMARY KEY, workspace TEXT NOT NULL REFERENCES workspaces(id) ON DELETE CASCADE, role TEXT NOT NULL, expires TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS records(workspace TEXT NOT NULL REFERENCES workspaces(id) ON DELETE CASCADE, kind TEXT NOT NULL, id TEXT NOT NULL, rev INTEGER NOT NULL,
                deleted INTEGER NOT NULL, data TEXT, editor TEXT, PRIMARY KEY(workspace, kind, id));
            CREATE INDEX IF NOT EXISTS records_rev ON records(workspace, rev);
            CREATE TABLE IF NOT EXISTS epoch(id TEXT NOT NULL);
            """);
        if (Query("SELECT id FROM epoch").Count == 0) Run("INSERT INTO epoch VALUES($i)", ("$i", NewId()));
        _epoch = (string)Query("SELECT id FROM epoch")[0][0]!;
    }

    // ---- accounts

    static string Now => DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
    static string NewId() => Guid.NewGuid().ToString("N");
    static string Secret(int bytes) => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(bytes));
    static string Hash(string secret) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));

    static string HashPassword(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var key = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);
        return $"{Iterations}.{Convert.ToBase64String(salt)}.{Convert.ToBase64String(key)}";
    }

    static bool CheckPassword(string password, string stored)
    {
        var p = stored.Split('.');
        var key = Convert.FromBase64String(p[2]);
        return CryptographicOperations.FixedTimeEquals(key,
            Rfc2898DeriveBytes.Pbkdf2(password, Convert.FromBase64String(p[1]), int.Parse(p[0], CultureInfo.InvariantCulture), HashAlgorithmName.SHA256, key.Length));
    }

    static readonly string NoSuchUser = HashPassword(Secret(16));

    /// <summary>The code for creating the very first account; null once somebody has an account.</summary>
    public string? SetupCode { get; private set; }

    public string? PrepareSetup()
    {
        lock (_gate) return SetupCode = (long)Query("SELECT count(*) FROM users")[0][0]! == 0 ? Secret(6) : null;
    }

    public Session Register(Register r)
    {
        string email = r.Email.Trim(), name = r.Name.Trim();
        if (email.Length is < 3 or > 200 || !email.Contains('@')) throw new Refused(400, "Enter a valid email address.");
        if (name.Length is 0 or > 100) throw new Refused(400, "Enter your name.");
        CheckLength(r.Password);
        string password = HashPassword(r.Password), code = r.Code.Trim().ToLowerInvariant();
        lock (_gate)
        {
            using var tx = _db.BeginTransaction();
            bool setup = SetupCode is { } s && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(s), Encoding.UTF8.GetBytes(code));
            if (!setup && FindInvite(code) is null) throw new Refused(403, "This code is not valid or has expired. Ask for a new invitation.");
            if (Query("SELECT 1 FROM users WHERE email=$e", ("$e", email)).Count > 0) throw new Refused(409, "There is already an account with this email address. Sign in instead.");
            var user = new User(NewId(), name, email);
            Run("INSERT INTO users VALUES($i,$e,$n,$p,$c)", ("$i", user.Id), ("$e", email), ("$n", name), ("$p", password), ("$c", Now));
            if (!setup) UseInvite(user.Id, code);
            var token = NewToken(user.Id);
            tx.Commit();
            SetupCode = null;
            return new Session(token, user);
        }
    }

    static void CheckLength(string password)
    {
        if (password.Length is < 10 or > 200) throw new Refused(400, "The password needs at least 10 characters.");
    }

    public Session Login(Login l)
    {
        object?[]? row;
        lock (_gate) row = Query("SELECT id,name,email,password FROM users WHERE email=$e", ("$e", l.Email.Trim())).FirstOrDefault();
        // The slow check runs outside the lock, and also for unknown addresses so that the timing tells nothing.
        bool ok = CheckPassword(l.Password, (string?)row?[3] ?? NoSuchUser);
        if (row is null || !ok) throw new Refused(401, "The email address or password is wrong.");
        lock (_gate) return new Session(NewToken((string)row[0]!), new User((string)row[0]!, (string)row[1]!, (string)row[2]!));
    }

    string NewToken(string user)
    {
        var token = Secret(32);
        Run("INSERT INTO tokens VALUES($h,$u,$c)", ("$h", Hash(token)), ("$u", user), ("$c", Now));
        return token;
    }

    public User? FromToken(string token)
    {
        lock (_gate)
            return Query("SELECT u.id,u.name,u.email FROM tokens t JOIN users u ON u.id=t.user WHERE t.hash=$h", ("$h", Hash(token)))
                .Select(r => new User((string)r[0]!, (string)r[1]!, (string)r[2]!)).FirstOrDefault();
    }

    public void Logout(string token) { lock (_gate) Run("DELETE FROM tokens WHERE hash=$h", ("$h", Hash(token))); }

    /// <summary>Sets a new password and signs the account out everywhere.</summary>
    public bool ResetPassword(string email, string password)
    {
        CheckLength(password);
        lock (_gate)
        {
            if (Query("SELECT id FROM users WHERE email=$e", ("$e", email)).FirstOrDefault() is not { } row) return false;
            Run("UPDATE users SET password=$p WHERE id=$i; DELETE FROM tokens WHERE user=$i", ("$p", HashPassword(password)), ("$i", row[0]));
            return true;
        }
    }

    // ---- workspaces and members

    public string? Role(string workspace, string user)
    {
        lock (_gate) return Query("SELECT role FROM members WHERE workspace=$w AND user=$u", ("$w", workspace), ("$u", user)).FirstOrDefault()?[0] as string;
    }

    public Me Me(User user)
    {
        lock (_gate)
            return new Me(user, [.. Query("SELECT workspace FROM members WHERE user=$u", ("$u", user.Id)).Select(r => Info((string)r[0]!, user.Id))]);
    }

    WorkspaceInfo Info(string id, string user)
    {
        var members = Query("SELECT u.id,u.name,u.email,m.role FROM members m JOIN users u ON u.id=m.user WHERE m.workspace=$w ORDER BY u.name", ("$w", id))
            .Select(r => new Member((string)r[0]!, (string)r[1]!, (string)r[2]!, (string)r[3]!)).ToList();
        return new WorkspaceInfo(id, (string)Query("SELECT name FROM workspaces WHERE id=$w", ("$w", id))[0][0]!, members.First(m => m.Id == user).Role, members, _epoch);
    }

    public WorkspaceInfo Create(User user, NewWorkspace w)
    {
        if (!Guid.TryParseExact(w.Id, "N", out _) || w.Name.Trim().Length is 0 or > 100) throw new Refused(400, "Give the workspace a name.");
        lock (_gate)
        {
            if (Query("SELECT 1 FROM workspaces WHERE id=$w", ("$w", w.Id)).Count > 0) throw new Refused(409, "This workspace is already on the server.");
            using var tx = _db.BeginTransaction();
            Run("INSERT INTO workspaces(id,name) VALUES($w,$n); INSERT INTO members VALUES($w,$u,'owner')", ("$w", w.Id), ("$n", w.Name.Trim()), ("$u", user.Id));
            tx.Commit();
            return Info(w.Id, user.Id);
        }
    }

    public void Rename(string workspace, string name)
    {
        if (name.Trim().Length is 0 or > 100) throw new Refused(400, "Give the workspace a name.");
        lock (_gate) Run("UPDATE workspaces SET name=$n WHERE id=$w", ("$n", name.Trim()), ("$w", workspace));
    }

    public Invite Invite(string workspace, string role)
    {
        if (!Roles.All.Contains(role)) throw new Refused(400, "Unknown role.");
        var code = Secret(10);
        var expires = DateTime.UtcNow.AddDays(7);
        lock (_gate) Run("DELETE FROM invites WHERE expires<$now; INSERT INTO invites VALUES($h,$w,$r,$e)",
            ("$now", Now), ("$h", Hash(code)), ("$w", workspace), ("$r", role), ("$e", expires.ToString("O", CultureInfo.InvariantCulture)));
        return new Invite(code, expires);
    }

    (string Workspace, string Role)? FindInvite(string code) =>
        Query("SELECT workspace,role FROM invites WHERE hash=$h AND expires>$now", ("$h", Hash(code)), ("$now", Now)).FirstOrDefault() is { } r ? ((string)r[0]!, (string)r[1]!) : null;

    /// <summary>An invitation works once and never lowers the role of somebody who is already a member.</summary>
    string UseInvite(string user, string code)
    {
        var (workspace, role) = FindInvite(code) ?? throw new Refused(403, "This code is not valid or has expired. Ask for a new invitation.");
        Run("INSERT OR IGNORE INTO members VALUES($w,$u,$r); DELETE FROM invites WHERE hash=$h", ("$w", workspace), ("$u", user), ("$r", role), ("$h", Hash(code)));
        return workspace;
    }

    public WorkspaceInfo Join(User user, string code)
    {
        lock (_gate)
        {
            using var tx = _db.BeginTransaction();
            var info = Info(UseInvite(user.Id, code.Trim().ToLowerInvariant()), user.Id);
            tx.Commit();
            return info;
        }
    }

    /// <summary>Changes a member's role, or removes the member when role is null. A workspace always keeps an owner.</summary>
    public void SetRole(string workspace, string user, string? role)
    {
        if (role is not null && !Roles.All.Contains(role)) throw new Refused(400, "Unknown role.");
        lock (_gate)
        {
            if (role != Roles.Owner && Query("SELECT 1 FROM members WHERE workspace=$w AND role='owner' AND user<>$u", ("$w", workspace), ("$u", user)).Count == 0)
                throw new Refused(409, "A workspace needs at least one owner.");
            if (role is null) Run("DELETE FROM members WHERE workspace=$w AND user=$u", ("$w", workspace), ("$u", user));
            else Run("UPDATE members SET role=$r WHERE workspace=$w AND user=$u", ("$r", role), ("$w", workspace), ("$u", user));
        }
    }

    // ---- records

    static Record ToRecord(object?[] r) =>
        new((string)r[0]!, (string)r[1]!, (long)r[2]!, (long)r[3]! != 0, r[4] is string d ? JsonNode.Parse(d) : null, (string?)r[5]);

    public Changes Changes(string workspace, long since)
    {
        const int page = 200;
        lock (_gate)
        {
            var records = Query($"SELECT kind,id,rev,deleted,data,editor FROM records WHERE workspace=$w AND rev>$s ORDER BY rev LIMIT {page}", ("$w", workspace), ("$s", since)).Select(ToRecord).ToList();
            return new Changes(records, records.Count > 0 ? records[^1].Rev : since, records.Count == page);
        }
    }

    /// <summary>Stores a change made on the current revision. Otherwise returns the newer record so that the program can merge.</summary>
    public (long Rev, Record? Conflict) Put(string workspace, User user, string kind, string id, Push push)
    {
        if (kind is not ("page" or "comment" or "file") || id.Length is 0 or > 300 || (!push.Deleted && push.Data is not JsonObject)) throw new Refused(400, "The change is not valid.");
        lock (_gate)
        {
            using var tx = _db.BeginTransaction();
            var current = Query("SELECT kind,id,rev,deleted,data,editor FROM records WHERE workspace=$w AND kind=$k AND id=$i", ("$w", workspace), ("$k", kind), ("$i", id)).Select(ToRecord).FirstOrDefault();
            if ((current?.Rev ?? 0) != push.BaseRev) return (0, current ?? new Record(kind, id, 0, true, null, null));
            // Nobody can write a comment in somebody else's name.
            if (kind == "comment" && push.Data is JsonObject comment) comment["author"] = (string?)(current?.Data?["author"]) ?? user.Id;
            long rev = (long)Query("UPDATE workspaces SET rev=rev+1 WHERE id=$w RETURNING rev", ("$w", workspace))[0][0]!;
            Run("INSERT OR REPLACE INTO records VALUES($w,$k,$i,$r,$d,$data,$u)", ("$w", workspace), ("$k", kind), ("$i", id), ("$r", rev),
                ("$d", push.Deleted ? 1 : 0), ("$data", push.Deleted ? null : push.Data!.ToJsonString()), ("$u", user.Id));
            tx.Commit();
            return (rev, null);
        }
    }

    /// <summary>A consistent copy of the database while the server keeps running.</summary>
    public void Backup(string file)
    {
        lock (_gate)
        {
            // The backup of yesterday is only replaced when the new one is complete.
            string fresh = file + ".new";
            File.Delete(fresh);
            Run("VACUUM INTO $f", ("$f", fresh));
            // With an epoch of its own, the programs notice when this copy is used.
            Run("ATTACH $f AS copy", ("$f", fresh));
            try { Run("UPDATE copy.epoch SET id=$i", ("$i", NewId())); } finally { Run("DETACH copy"); }
            File.Move(fresh, file, true);
        }
    }

    // ---- SQL

    SqliteCommand Command(string sql, (string, object?)[] args)
    {
        var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (k, v) in args) cmd.Parameters.AddWithValue(k, v ?? DBNull.Value);
        return cmd;
    }

    void Run(string sql, params (string, object?)[] args) { using var cmd = Command(sql, args); cmd.ExecuteNonQuery(); }

    List<object?[]> Query(string sql, params (string, object?)[] args)
    {
        using var cmd = Command(sql, args);
        using var reader = cmd.ExecuteReader();
        var rows = new List<object?[]>();
        while (reader.Read()) rows.Add([.. Enumerable.Range(0, reader.FieldCount).Select(i => reader.IsDBNull(i) ? null : reader.GetValue(i))]);
        return rows;
    }

    public void Dispose() => _db.Dispose();
}
