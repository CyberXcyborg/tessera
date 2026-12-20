using System.Runtime.CompilerServices;
using Tessera.Storage;
using Xunit;

namespace Tessera.Tests;

// The place for the key is shared, so nothing else may sign in meanwhile.
[CollectionDefinition("Vault", DisableParallelization = true)] public sealed class VaultCollection;

[Collection("Vault")]
public sealed class VaultTests : IDisposable
{
    static string? _ring;

    /// <summary>All tests use a keyring in memory.</summary>
    [ModuleInitializer] internal static void Fake() => Vault.Keyring = (() => _ring, k => _ring = k);

    readonly string _dir = Directory.CreateTempSubdirectory("tessera-vault-").FullName;
    readonly string? _before = Environment.GetEnvironmentVariable("TESSERA_DATA");
    public VaultTests() { Environment.SetEnvironmentVariable("TESSERA_DATA", _dir); Vault.Forget(); }
    public void Dispose() { Environment.SetEnvironmentVariable("TESSERA_DATA", _before); Fake(); Vault.Forget(); Directory.Delete(_dir, true); }

    string Saved(string token)
    {
        var c = new Config { Places = [new Place { Folder = "a", Token = token }] };
        c.Save();
        return File.ReadAllText(Path.Combine(_dir, "app.json"));
    }

    [Fact]
    public void The_sign_in_is_encrypted_in_the_file()
    {
        Assert.DoesNotContain("my-token", Saved("my-token"));
        Vault.Forget(); // the next start of the program
        Assert.Equal("my-token", Config.Load().Places[0].Token);

        if (OperatingSystem.IsWindows()) return;
        // The same file on another computer.
        _ring = Convert.ToBase64String(new byte[32]);
        Vault.Forget();
        Assert.Null(Config.Load().Places[0].Token);
    }

    [Fact]
    public void Without_a_keyring_the_sign_in_is_not_written_at_all()
    {
        if (OperatingSystem.IsWindows()) return;
        bool written = false;
        Vault.Keyring = (() => throw new DllNotFoundException("no keyring"), _ => written = true);
        var place = new Place { Token = "my-token" };
        Assert.Equal("my-token", place.Token); // until the program ends
        var file = Saved("my-token");
        Assert.DoesNotContain("my-token", file);
        Assert.DoesNotContain("Sealed", file);
        Assert.False(written); // a locked keyring keeps its key
    }
}
