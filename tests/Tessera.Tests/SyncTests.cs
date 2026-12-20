extern alias server;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Tessera.Model;
using Tessera.Storage;
using Tessera.Sync;
using Xunit;

namespace Tessera.Tests;

public sealed class SyncTests : IAsyncLifetime
{
    readonly string _dir = Directory.CreateTempSubdirectory("tessera-sync-").FullName;
    readonly List<IDisposable> _open = [];
    WebApplication _app = null!;
    string _url = "", _setup = "";

    public async Task InitializeAsync()
    {
        _app = server::App.Build(Path.Combine(_dir, "server"), "http://127.0.0.1:0");
        _setup = ((server::Tessera.Server.Store)_app.Services.GetService(typeof(server::Tessera.Server.Store))!).SetupCode!;
        await _app.StartAsync();
        _url = _app.Urls.First();
    }

    public async Task DisposeAsync()
    {
        _open.ForEach(x => x.Dispose());
        await _app.DisposeAsync();
        Directory.Delete(_dir, true);
    }

    async Task<Server> Account(string name, string code)
    {
        using var anonymous = new Server(_url);
        var s = await anonymous.Register(new Register($"{name}@example.org", name, "long enough password", code));
        var signedIn = new Server(_url, s.Token);
        _open.Add(signedIn);
        return signedIn;
    }

    (Workspace, SyncClient) Open(string name, Server s, string id, string user)
    {
        var ws = new Workspace(Path.Combine(_dir, name));
        var sync = new SyncClient(ws, s, id, user);
        _open.Add(sync);
        _open.Add(ws);
        return (ws, sync);
    }

    async Task<(Workspace A, SyncClient Sa, Workspace B, SyncClient Sb, string Id, Server Anna, Server Ben)> Team(string role = Roles.Editor)
    {
        var anna = await Account("anna", _setup);
        var w = await anna.Create(new NewWorkspace(Ids.New(), "Team"));
        var ben = await Account("ben", (await anna.Invite(w.Id, role)).Code);
        var (a, sa) = Open("a", anna, w.Id, (await anna.Me()).User.Id);
        var (b, sb) = Open("b", ben, w.Id, (await ben.Me()).User.Id);
        return (a, sa, b, sb, w.Id, anna, ben);
    }

    static async Task Settle(params SyncClient[] clients)
    {
        for (int i = 0; i < 3; i++) foreach (var c in clients) { await c.Sync(); Assert.Equal("Up to date", c.Status); }
    }

    static string Show(Workspace ws, Page p) => Markdown.Write(ws.Content(p.Id));

    [Fact]
    public async Task Two_people_edit_the_same_page_and_nothing_is_lost()
    {
        var (a, sa, b, sb, _, _, _) = await Team();
        var page = a.Create(title: "Plan");
        a.SaveContent(page, [new Block(BlockType.Text, "The quick fox"), new Block(BlockType.Todo, "Buy milk"), new Block(BlockType.Text, "End")]);
        var file = Path.Combine(_dir, "photo.txt");
        File.WriteAllText(file, "picture");
        var attached = a.Attach(file);
        a.AddComment(page, "Looks good?");
        await Settle(sa, sb);

        var copy = b.Pages[page.Id];
        Assert.Equal("Plan", copy.Title);
        Assert.Equal("picture", File.ReadAllText(b.FilePath(attached)));
        Assert.Equal(("Looks good?", a.Me), (b.Comments(copy).Single().Text, b.Comments(copy).Single().Author));

        // Both change the page before either of them syncs.
        var mine = a.Content(page.Id);
        mine[0].Text = new RichText("The very quick fox");
        mine.Insert(1, new Block(BlockType.Text, "From Anna"));
        a.SaveContent(page, mine);
        page.Icon = "🚀";
        a.Save(page);
        var theirs = b.Content(page.Id);
        theirs[0].Text = new RichText("The quick fox jumps");
        theirs[1].Checked = true;
        theirs.RemoveAt(2);
        b.SaveContent(copy, theirs);
        copy.Title = "Our plan";
        b.Save(copy);
        await Settle(sa, sb);

        Assert.Equal("The very quick fox jumps\n\nFrom Anna\n\n- [x] Buy milk\n", Show(a, page));
        Assert.Equal(Show(a, page), Show(b, copy));
        Assert.Equal(("Our plan", "🚀"), (page.Title, page.Icon));
        Assert.Equal((page.Title, page.Icon), (copy.Title, copy.Icon));
        Assert.Empty(a.PendingChanges().Concat(b.PendingChanges()));
    }

    [Fact]
    public async Task Deleting_moving_and_reconnecting()
    {
        var (a, sa, b, sb, id, anna, _) = await Team();
        var one = a.Create(title: "one");
        var two = a.Create(title: "two");
        await Settle(sa, sb);
        // Each side moves one page into the other.
        a.Move(one, two.Id);
        b.Move(b.Pages[two.Id], one.Id);
        await Settle(sa, sb);
        foreach (var ws in new[] { a, b }) Assert.All(ws.Pages.Values, p => Assert.Null(ws.Path_(p)[0].ParentId));
        Assert.Equal(a.Pages.Values.OrderBy(p => p.Id).Select(p => p.ParentId), b.Pages.Values.OrderBy(p => p.Id).Select(p => p.ParentId));

        // A page deleted on one side but edited on the other comes back.
        var three = a.Create(title: "three");
        var four = a.Create(title: "four");
        await Settle(sa, sb);
        a.DeleteForever(three);
        a.DeleteForever(four);
        b.SaveContent(b.Pages[three.Id], [new Block(BlockType.Text, "still needed")]);
        await Settle(sa, sb);
        Assert.Equal("still needed\n", Show(a, a.Pages[three.Id]));
        Assert.False(b.Pages.ContainsKey(four.Id));

        // A new computer receives everything.
        var (c, sc) = Open("c", new Server(_url, anna.Token), id, a.Me!);
        await Settle(sc);
        Assert.Equal(a.Pages.Keys.Order(), c.Pages.Keys.Order());
    }

    [Fact]
    public async Task An_older_backup_on_the_server_loses_nothing_that_the_programs_still_have()
    {
        var (a, sa, b, sb, _, _, _) = await Team();
        var page = a.Create(title: "Plan");
        a.SaveContent(page, [new Block(BlockType.Text, "old")]);
        await Settle(sa, sb);
        var backup = Path.Combine(_dir, "backup.db");
        File.WriteAllText(backup, "yesterday's backup"); // is replaced
        ((server::Tessera.Server.Store)_app.Services.GetService(typeof(server::Tessera.Server.Store))!).Backup(backup);

        a.SaveContent(page, [new Block(BlockType.Text, "new"), new Block(BlockType.Text, "more")]);
        await Settle(sa, sb);
        // Ben misses the last change; his older copy must not win later.
        a.SaveContent(page, [new Block(BlockType.Text, "newest")]);
        var late = a.Create(title: "After the backup");
        a.SaveContent(late, [new Block(BlockType.Text, "kept")]);
        a.AddComment(page, "kept too");
        var file = Path.Combine(_dir, "late.txt");
        File.WriteAllText(file, "late file");
        var attached = a.Attach(file);
        await Settle(sa);

        await _app.DisposeAsync();
        var db = Path.Combine(_dir, "server", "server.db");
        File.Delete(db + "-wal"); File.Delete(db + "-shm");
        File.Copy(backup, db, true);
        Directory.Delete(Path.Combine(_dir, "server", "files"), true);
        _app = server::App.Build(Path.Combine(_dir, "server"), _url);
        await _app.StartAsync();

        // Everybody connects again at the same moment.
        for (int i = 0; i < 5; i++) await Task.WhenAll(sa.Sync(), sb.Sync());
        await Settle(sb, sa, sb);
        foreach (var ws in new[] { a, b })
        {
            Assert.Equal("newest\n", Show(ws, ws.Pages[page.Id]));
            Assert.Equal("kept\n", Show(ws, ws.Pages[late.Id]));
            Assert.Equal("kept too", ws.Comments(ws.Pages[page.Id]).Single().Text);
            Assert.Equal("late file", File.ReadAllText(ws.FilePath(attached)));
            Assert.Empty(ws.PendingChanges());
        }
        // And it goes on as before.
        b.SaveContent(b.Pages[late.Id], [new Block(BlockType.Text, "going on")]);
        await Settle(sb, sa);
        Assert.Equal("going on\n", Show(a, late));
    }

    [Fact]
    public async Task Rights_are_enforced_by_the_server()
    {
        var (a, sa, b, sb, id, anna, ben) = await Team(Roles.Viewer);
        var page = a.Create(title: "secret plan");
        await Settle(sa, sb);
        Assert.True(b.ReadOnly);
        async Task Refused(HttpStatusCode code, Func<Task> call) => Assert.Equal(code, (await Assert.ThrowsAsync<ServerException>(call)).Status);
        await Refused(HttpStatusCode.Forbidden, () => ben.Put(id, "page", page.Id, new Push(1, true, null)));
        await Refused(HttpStatusCode.Forbidden, () => ben.Invite(id, Roles.Owner));
        await Refused(HttpStatusCode.Forbidden, () => ben.SetRole(id, b.Me!, Roles.Owner));
        await Refused(HttpStatusCode.Forbidden, () => ben.SendFile(id, Environment.ProcessPath!));
        await Refused(HttpStatusCode.Conflict, () => anna.Remove(id, a.Me!)); // the last owner
        await Refused(HttpStatusCode.Unauthorized, () => new Server(_url).Changes(id, 0));
        await Refused(HttpStatusCode.Unauthorized, () => new Server(_url, "guess").Me());
        await Refused(HttpStatusCode.Unauthorized, () => new Server(_url).Login(new Login("anna@example.org", "wrong password")));
        await Refused(HttpStatusCode.Forbidden, () => Account("eve", _setup)); // the setup code works once
        var invite = (await anna.Invite(id, Roles.Editor)).Code;
        var carl = await Account("carl", invite);
        await Refused(HttpStatusCode.Forbidden, () => Account("eve", invite)); // so does an invitation

        await anna.SetRole(id, (await carl.Me()).User.Id, Roles.Editor);
        await carl.Put(id, "comment", "c1", new Push(0, false, new JsonObject { ["page"] = page.Id, ["author"] = a.Me, ["text"] = "fake", ["created"] = "2026-01-01T00:00:00Z" }));
        await Settle(sa);
        Assert.Equal((await carl.Me()).User.Id, a.Comments(page).Single().Author);

        await anna.Remove(id, b.Me!);
        await sb.Sync();
        Assert.False(sb.Online);
        Assert.Contains("no longer a member", sb.Status);
    }

    [Theory]
    [InlineData("192.168.1.20:7420", "http")]
    [InlineData("100.80.1.2:7420", "http")]
    [InlineData("100.128.1.2:7420", "https")]
    [InlineData("notes.example.org", "https")]
    public void Plain_http_only_in_the_own_network(string typed, string scheme) => Assert.Equal($"{scheme}://{typed}", Server.Normalize(typed));

    [Theory]
    [InlineData("..%2F..%2Fserver.db")]
    [InlineData("..%5Cserver.db")]
    [InlineData(".hidden")]
    public async Task File_names_cannot_leave_the_folder(string name)
    {
        var anna = await Account("anna", _setup);
        var w = await anna.Create(new NewWorkspace(Ids.New(), "Team"));
        using var http = new HttpClient();
        http.DefaultRequestHeaders.Authorization = new("Bearer", anna.Token);
        var response = await http.PutAsync($"{_url}/api/w/{w.Id}/files/{name}", new StringContent("x"));
        Assert.Contains(response.StatusCode, new[] { HttpStatusCode.BadRequest, HttpStatusCode.NotFound });
    }

    [Fact]
    public void Merged_blocks_keep_moves_edits_and_order()
    {
        static JsonArray J(List<Block> b) => (JsonArray)JsonNode.Parse(Json.Write(b))!;
        var blocks = Markdown.Parse("- a\n- b\n- c\n- d\n");
        List<Block> Copy() => Json.Read<List<Block>>(Json.Write(blocks));
        var (mine, theirs) = (Copy(), Copy());
        var c = mine[2]; mine.Remove(c); mine[0].Children.Add(c); // moved below a
        theirs[2].Text.Insert(1, "!");                           // and edited elsewhere
        theirs.Reverse();
        var merged = Json.Read<List<Block>>(Merge.Blocks(J(blocks), J(mine), J(theirs)).ToJsonString());
        Assert.Equal("- d\n- b\n- a\n    - c!\n", Markdown.Write(merged));

        // Each side puts one block into the other: no block may disappear.
        (mine, theirs) = (Copy(), Copy());
        var b1 = mine[1]; mine.Remove(b1); mine[0].Children.Add(b1);
        var a2 = theirs[0]; theirs.Remove(a2); theirs[0].Children.Add(a2);
        merged = Json.Read<List<Block>>(Merge.Blocks(J(blocks), J(mine), J(theirs)).ToJsonString());
        Assert.Equal(4, Block.Walk(merged).Count());
    }

    [Theory]
    [InlineData("one two three", "one 2 three", "one two 3", "one 2 3")]
    [InlineData("abc", "Xabc", "abcY", "XabcY")]
    [InlineData("word", "my", "your", "myyour")]
    public void Merged_text(string b, string l, string r, string expected) =>
        Assert.Equal(expected, Merge.Text(new(b), new(l), new(r)).Text);
}
