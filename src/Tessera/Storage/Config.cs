using Tessera.Model;
using Tessera.Sync;

namespace Tessera.Storage;

/// <summary>A workspace on this computer; Server is set when it is shared.</summary>
public sealed class Place
{
    public string Folder { get; set; } = "";
    public string Name { get; set; } = "My workspace";
    public string? Server { get; set; }
    public string? RemoteId { get; set; }
    public string? UserId { get; set; }
    public string? Email { get; set; }
    /// <summary>The sign-in as it is in the file: encrypted, or missing when this system cannot protect it.</summary>
    public string? Sealed { get; set; }
    string? _token;
    [System.Text.Json.Serialization.JsonIgnore]
    public string? Token
    {
        get => _token ??= Vault.Open(Sealed);
        set => (_token, Sealed) = (value, value is null ? null : Vault.Seal(value));
    }
}

/// <summary>Settings of the program itself, kept next to the workspaces.</summary>
public sealed class Config
{
    public string Theme { get; set; } = "system";
    public double Zoom { get; set; } = 1;
    public double SidebarWidth { get; set; } = 248;
    public bool SidebarHidden { get; set; }
    public double Width { get; set; } = 1280;
    public double Height { get; set; } = 820;
    public string? Last { get; set; }
    public List<Place> Places { get; set; } = [];

    static string Path => System.IO.Path.Combine(Workspace.DefaultDir, "app.json");

    public static Config Load()
    {
        Config c;
        try { c = File.Exists(Path) ? Json.Read<Config>(File.ReadAllText(Path)) : new Config(); }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidDataException) { File.Move(Path, Path + ".broken", true); c = new Config(); }
        // Workspaces that are on the disk but not in the list must stay reachable.
        if (Directory.Exists(Workspace.DefaultDir))
            foreach (var dir in Directory.GetDirectories(Workspace.DefaultDir).Where(d => File.Exists(System.IO.Path.Combine(d, "workspace.db"))).Select(System.IO.Path.GetFileName))
                if (c.Places.All(p => p.Folder != dir)) c.Places.Add(new Place { Folder = dir!, Name = "Recovered workspace" });
        if (c.Places.Count == 0) c.Places.Add(new Place { Folder = "local" });
        return c;
    }

    public void Save()
    {
        Directory.CreateDirectory(Workspace.DefaultDir);
        var temp = Path + ".new";
        using (var f = new FileStream(temp, OperatingSystem.IsWindows() ? new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write }
            : new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite }))
            f.Write(System.Text.Encoding.UTF8.GetBytes(Json.Write(this)));
        File.Move(temp, Path, true);
    }

    public static string Dir(Place p) => System.IO.Path.Combine(Workspace.DefaultDir, p.Folder);
}
