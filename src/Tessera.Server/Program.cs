using System.Globalization;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.HttpOverrides;
using Tessera.Server;
using Tessera.Sync;

string Setting(string name, string fallback) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : fallback;
string data = Setting("TESSERA_DATA", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".tessera-server"));

switch (args)
{
    case ["reset-password", var email]:
        Console.Write("New password: ");
        using (var s = new Store(data))
        {
            try
            {
                bool found = s.ResetPassword(email, Console.ReadLine() ?? "");
                Console.WriteLine(found ? "Password changed. The account is signed out everywhere." : "There is no account with this email address.");
                return found ? 0 : 1;
            }
            catch (Refused e) { Console.Error.WriteLine(e.Message); return 1; }
        }
    case ["backup", var file]:
        using (var s = new Store(data)) s.Backup(file);
        Console.WriteLine($"Saved {file}. Attachments are in {Path.Combine(data, "files")}; copy that folder too.");
        return 0;
    case ["help" or "--help" or "-h"]:
        Console.WriteLine("""
            tessera-server                         start the server
            tessera-server reset-password EMAIL    set a new password for an account
            tessera-server backup FILE             save a copy of the database

            Settings (environment):
              TESSERA_DATA         folder for the database and attachments
              TESSERA_URL          address to listen on, default http://0.0.0.0:7420
              TESSERA_CERT, TESSERA_KEY   PEM files; use together with an https:// address
              TESSERA_MAX_FILE_MB  largest attachment, default 100
            """);
        return 0;
}

await App.Build(data, Setting("TESSERA_URL", "http://0.0.0.0:7420"), Setting("TESSERA_CERT", ""), Setting("TESSERA_KEY", ""),
    long.Parse(Setting("TESSERA_MAX_FILE_MB", "100"), CultureInfo.InvariantCulture) * 1024 * 1024).RunAsync();
return 0;

public static class App
{
    public static WebApplication Build(string data, string url, string cert = "", string key = "", long maxFile = 100L * 1024 * 1024)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.WebHost.UseUrls(url).UseKestrelHttpsConfiguration().ConfigureKestrel(k =>
        {
            k.AddServerHeader = false;
            k.Limits.MaxRequestBodySize = 20 * 1024 * 1024;
            if (cert.Length > 0) k.ConfigureHttpsDefaults(h => h.ServerCertificate =
                // Windows cannot use a key that only lives in memory, so the certificate goes through PKCS#12 once.
                X509CertificateLoader.LoadPkcs12(X509Certificate2.CreateFromPemFile(cert, key).Export(X509ContentType.Pkcs12), null));
        });
        builder.Services.AddSingleton(_ => new Store(data)).AddSingleton<Hub>();
        // Behind a proxy on the same machine the real address comes from its header; other proxies are not trusted.
        builder.Services.Configure<ForwardedHeadersOptions>(o => o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto);
        builder.Services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = 429;
            o.AddPolicy("accounts", c => RateLimitPartition.GetFixedWindowLimiter(c.Connection.RemoteIpAddress?.ToString() ?? "",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 20, Window = TimeSpan.FromMinutes(1) }));
        });
        var app = builder.Build();
        app.UseForwardedHeaders();
        app.UseRateLimiter();
        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(30), KeepAliveTimeout = TimeSpan.FromSeconds(20) });
        app.Use(async (c, next) =>
        {
            try { await next(c); }
            catch (Refused e) when (!c.Response.HasStarted)
            {
                c.Response.StatusCode = e.Status;
                await c.Response.WriteAsJsonAsync(new Problem(e.Message));
            }
        });

        var store = app.Services.GetRequiredService<Store>();
        var hub = app.Services.GetRequiredService<Hub>();
        var stop = app.Lifetime.ApplicationStopping;

        static string Token(HttpContext c) => c.Request.Headers.Authorization.ToString() is var h && h.StartsWith("Bearer ", StringComparison.Ordinal) ? h[7..] : "";
        User Who(HttpContext c) => store.FromToken(Token(c)) ?? throw new Refused(401, "Please sign in again.");
        User Need(HttpContext c, string ws, params string[] roles)
        {
            var user = Who(c);
            var role = store.Role(ws, user.Id) ?? throw new Refused(403, "You are not a member of this workspace.");
            return roles.Length == 0 || roles.Contains(role) ? user : throw new Refused(403, "Your role does not allow this.");
        }
        string FileName(string ws, string name)
        {
            // Names become paths, so anything that is not a plain file name is refused.
            if (name.Length is 0 or > 255 || name.StartsWith('.') || name.IndexOfAny(['/', '\\', ':', '\0']) >= 0 || !Guid.TryParseExact(ws, "N", out _)) throw new Refused(400, "The file name is not allowed.");
            return Path.Combine(store.Files, ws, name);
        }

        app.MapGet("/api/hello", () => new { name = "Tessera Server", version = typeof(App).Assembly.GetName().Version?.ToString(3) });
        app.MapPost("/api/register", (Register r) => store.Register(r)).RequireRateLimiting("accounts");
        app.MapPost("/api/login", (Login l) => store.Login(l)).RequireRateLimiting("accounts");
        app.MapPost("/api/logout", (HttpContext c) => store.Logout(Token(c)));
        app.MapPost("/api/join", (HttpContext c, Join j) => store.Join(Who(c), j.Code)).RequireRateLimiting("accounts");
        app.MapGet("/api/me", (HttpContext c) => store.Me(Who(c)));
        app.MapPost("/api/workspaces", (HttpContext c, NewWorkspace w) => store.Create(Who(c), w));

        var w = app.MapGroup("/api/w/{ws}");
        w.MapPut("/name", (HttpContext c, string ws, Rename r) => { Need(c, ws, Roles.Owner); store.Rename(ws, r.Name); });
        w.MapPost("/invites", (HttpContext c, string ws, NewInvite i) => { Need(c, ws, Roles.Owner); return store.Invite(ws, i.Role); });
        w.MapPut("/members/{user}", (HttpContext c, string ws, string user, SetRole r) => { Need(c, ws, Roles.Owner); store.SetRole(ws, user, r.Role); });
        w.MapDelete("/members/{user}", (HttpContext c, string ws, string user) =>
        {
            if (Need(c, ws).Id != user) Need(c, ws, Roles.Owner);
            store.SetRole(ws, user, null);
            hub.Drop(ws, user);
        });
        w.MapGet("/changes", (HttpContext c, string ws, long since) => { Need(c, ws); return store.Changes(ws, since); });
        w.MapPut("/records/{kind}/{id}", async (HttpContext c, string ws, string kind, string id, Push push) =>
        {
            var user = Need(c, ws, Roles.Owner, Roles.Editor);
            var (rev, conflict) = store.Put(ws, user, kind, id, push);
            if (conflict is not null) return Results.Json(conflict, statusCode: 409);
            await hub.Changed(ws, rev);
            return Results.Ok(new Pushed(rev));
        });
        w.MapPut("/files/{name}", async (HttpContext c, string ws, string name) =>
        {
            var user = Need(c, ws, Roles.Owner, Roles.Editor);
            var path = FileName(ws, name);
            if (c.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = maxFile;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = Path.Combine(Path.GetDirectoryName(path)!, "." + Guid.NewGuid().ToString("N"));
            try
            {
                await using (var f = File.Create(temp)) await c.Request.Body.CopyToAsync(f, c.RequestAborted);
                if (!File.Exists(path)) File.Move(temp, path);
            }
            finally { File.Delete(temp); }
            var (rev, conflict) = store.Put(ws, user, "file", name, new Push(0, false, new JsonObject { ["size"] = new FileInfo(path).Length }));
            rev = conflict?.Rev ?? rev;
            await hub.Changed(ws, rev);
            return new Pushed(rev);
        });
        w.MapGet("/files/{name}", (HttpContext c, string ws, string name) =>
        {
            Need(c, ws);
            var path = FileName(ws, name);
            return File.Exists(path) ? Results.File(path, "application/octet-stream") : Results.NotFound();
        });
        w.MapGet("/live", async (HttpContext c, string ws) =>
        {
            var user = Need(c, ws);
            if (!c.WebSockets.IsWebSocketRequest) { c.Response.StatusCode = 400; return; }
            using var socket = await c.WebSockets.AcceptWebSocketAsync();
            await hub.Run(ws, user.Id, socket, stop);
        });

        if (store.PrepareSetup() is { } code)
            Console.WriteLine($"\nNo accounts yet. Create the first one in the Tessera app with this setup code: {code}\n");
        Console.WriteLine($"Tessera Server listens on {url}, data in {data}");
        return app;
    }
}
