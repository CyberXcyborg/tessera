using System.Text.Json.Nodes;

namespace Tessera.Sync;

// Messages between the program and the server. Both projects compile this file.

/// <summary>One synced item. Kind is "page", "comment" or "file". Rev counts up for every change in a workspace.</summary>
public sealed record Record(string Kind, string Id, long Rev, bool Deleted, JsonNode? Data, string? By);
/// <summary>BaseRev is the revision the change was made on; the server refuses the push when it has a newer one.</summary>
public sealed record Push(long BaseRev, bool Deleted, JsonNode? Data);
public sealed record Pushed(long Rev);
public sealed record Changes(List<Record> Records, long Cursor, bool More);

public sealed record User(string Id, string Name, string Email);
public sealed record Member(string Id, string Name, string Email, string Role);
/// <summary>Epoch changes when the server was set back to a backup; its revisions then mean something else than before.</summary>
public sealed record WorkspaceInfo(string Id, string Name, string Role, List<Member> Members, string? Epoch = null);
public sealed record Session(string Token, User User);
public sealed record Me(User User, List<WorkspaceInfo> Workspaces);

public sealed record Register(string Email, string Name, string Password, string Code);
public sealed record Login(string Email, string Password);
public sealed record NewWorkspace(string Id, string Name);
public sealed record Rename(string Name);
public sealed record NewInvite(string Role);
public sealed record Invite(string Code, DateTime Expires);
public sealed record Join(string Code);
public sealed record SetRole(string Role);
public sealed record Problem(string Error);

/// <summary>Live messages. To the server: the page being viewed. From the server: a new revision, or who is where.</summary>
public sealed record Live(string? Page = null, long? Rev = null, List<Presence>? Here = null);
public sealed record Presence(string User, string? Page);

public static class Roles
{
    public const string Owner = "owner", Editor = "editor", Viewer = "viewer";
    public static readonly string[] All = [Owner, Editor, Viewer];
}
