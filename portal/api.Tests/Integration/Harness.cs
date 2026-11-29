using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Pdm.Portal.Data;
using Pdm.Portal.Indexing;

namespace Pdm.Portal.Tests.Integration;

// Values come from portal/api.Tests/run-tests.sh. Without them the integration tests are skipped.
public static class TestEnv
{
    public static string? Get(string name) => Environment.GetEnvironmentVariable("PDM_TEST_" + name);
    public static string Need(string name) => Get(name) ?? throw new InvalidOperationException("PDM_TEST_" + name + " is not set");
    public static bool Available => !string.IsNullOrEmpty(Get("DB"));
    public const string SkipReason = "Integration tests need portal/api.Tests/run-tests.sh (Gitea and PostgreSQL in the CT)";
}

public sealed class PortalFixture : IAsyncLifetime
{
    public WebApplication App { get; private set; } = null!;
    public string Repo => TestEnv.Need("REPO");
    public string UserA => TestEnv.Need("USER_A");
    public string UserB => TestEnv.Need("USER_B");
    public string DataDir { get; } = Path.Combine(Path.GetTempPath(), "pdm-portal-test-" + Guid.NewGuid().ToString("n")[..8]);
    public HttpClient Anon { get; private set; } = null!;
    public HttpClient A { get; private set; } = null!;
    public HttpClient B { get; private set; } = null!;
    public HttpClient Outsider { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        if (!TestEnv.Available) return;
        var settings = new Dictionary<string, string?>
        {
            ["Pdm:Db"] = TestEnv.Need("DB") + ";Command Timeout=120",
            ["Pdm:PortalUrl"] = "http://portal.test/",
            ["Pdm:GiteaPublicUrl"] = TestEnv.Need("GITEA_URL"),
            ["Pdm:GiteaLocalUrl"] = TestEnv.Need("GITEA_URL"),
            ["Pdm:Org"] = TestEnv.Need("ORG"),
            ["Pdm:VaultRepo"] = Repo,
            ["Pdm:Branch"] = TestEnv.Need("BRANCH"),
            ["Pdm:TeamName"] = TestEnv.Need("TEAM"),
            ["Pdm:AdminsTeamName"] = TestEnv.Need("ADMINS"),
            ["Pdm:ServiceUser"] = TestEnv.Need("SERVICE_USER"),
            ["Pdm:ServiceToken"] = TestEnv.Need("SERVICE_TOKEN"),
            ["Pdm:OAuthClientId"] = "test",
            ["Pdm:OAuthClientSecret"] = "test",
            ["Pdm:AddinClientId"] = "test-addin",
            ["Pdm:WebhookSecret"] = "webhook-secret",
            ["Pdm:HookSecret"] = "hook-secret",
            ["Pdm:DataDir"] = DataDir,
            ["Pdm:MaxPreviewMb"] = "1",
            ["Pdm:MaxShopFileMb"] = "2",
            ["Pdm:BackgroundJobs"] = "false",
            ["Pdm:VaultPath"] = "C:/6147 Vault",
        };
        App = PortalApp.Build([], b =>
        {
            b.Configuration.AddInMemoryCollection(settings);
            b.WebHost.UseTestServer();
        });

        // Fresh tables every run.
        await using (var scope = App.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PortalDb>();
            await db.Database.ExecuteSqlRawAsync("DROP SCHEMA public CASCADE; CREATE SCHEMA public;");
            await db.Database.MigrateAsync();
        }
        await App.StartAsync();
        Anon = App.GetTestClient();
        A = Client(TestEnv.Need("TOKEN_A"));
        B = Client(TestEnv.Need("TOKEN_B"));
        Outsider = Client(TestEnv.Need("TOKEN_OUTSIDER"));
        var r = await Index();
        if (r.Error != null) throw new InvalidOperationException("First index failed: " + r.Error);
    }

    private HttpClient Client(string token)
    {
        var c = App.GetTestClient();
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return c;
    }

    public Task<IndexResult> Index() => App.Services.GetRequiredService<Indexer>().Run(Repo, false, CancellationToken.None);
    public Task<IndexResult> Reindex() => App.Services.GetRequiredService<Indexer>().Run(Repo, true, CancellationToken.None);

    public async Task<T> Db<T>(Func<PortalDb, Task<T>> f)
    {
        await using var scope = App.Services.CreateAsyncScope();
        return await f(scope.ServiceProvider.GetRequiredService<PortalDb>());
    }

    // Git makes its object files read-only, so clear that first.
    public static void DeleteTree(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) return;
            foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(dir, true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public async ValueTask DisposeAsync()
    {
        if (App != null) await App.DisposeAsync();
        DeleteTree(DataDir);
    }
}

[CollectionDefinition("portal")]
public sealed class PortalCollection : ICollectionFixture<PortalFixture>;

// A clone of the test repo on this PC, used as one test user.
public sealed class Clone : IDisposable
{
    public string Dir { get; }
    private readonly string _user;
    private readonly string _pass;

    private Clone(string dir, string user, string pass) { Dir = dir; _user = user; _pass = pass; }

    public static async Task<Clone> Make(string user, string pass)
    {
        var dir = Path.Combine(Path.GetTempPath(), "pdm-clone-" + Guid.NewGuid().ToString("n")[..8]);
        var c = new Clone(dir, user, pass);
        var url = $"{TestEnv.Need("GITEA_URL")}{TestEnv.Need("ORG")}/{TestEnv.Need("REPO")}.git";
        await c.Git(Path.GetTempPath(), "clone", "-q", url, dir);
        await c.Run("lfs", "install", "--local");
        return c;
    }

    public Task<string> Run(params string[] args) => Git(Dir, args);

    private async Task<string> Git(string cwd, params string[] args)
    {
        var psi = new ProcessStartInfo("git")
        {
            WorkingDirectory = cwd, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
        };
        foreach (var a in new[] { "-c", "credential.helper=",
                     "-c", "credential.helper=!f() { test \"$1\" = get || exit 0; echo username=$PDM_GIT_USER; echo password=$PDM_GIT_PASS; }; f",
                     "-c", "core.autocrlf=false", "-c", $"user.name={_user}", "-c", $"user.email={_user}@pdm.invalid" })
            psi.ArgumentList.Add(a);
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["PDM_GIT_USER"] = _user;
        psi.Environment["PDM_GIT_PASS"] = _pass;
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        using var p = Process.Start(psi)!;
        var o = p.StandardOutput.ReadToEndAsync();
        var e = p.StandardError.ReadToEndAsync();
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        try
        {
            await p.WaitForExitAsync(limit.Token);
        }
        catch (OperationCanceledException) when (limit.IsCancellationRequested)
        {
            if (!p.HasExited) p.Kill(entireProcessTree: true);
            await p.WaitForExitAsync();
            throw new TimeoutException($"git {args[0]} did not finish within two minutes.");
        }
        if (p.ExitCode != 0) throw new InvalidOperationException($"git {string.Join(' ', args)} failed: {await e}");
        return await o;
    }

    public string Write(string path, byte[] data)
    {
        var full = Path.Combine(Dir, path.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        if (File.Exists(full)) File.SetAttributes(full, FileAttributes.Normal);
        File.WriteAllBytes(full, data);
        return full;
    }

    // Writes a CAD file with random content and its meta file.
    public void Cad(string path, string? number, object? props = null, object[]? refs = null, string? material = null,
        string revision = "A", object[]? configurations = null)
    {
        Write(path, Random.Shared.GetItems<byte>(Enumerable.Range(0, 256).Select(i => (byte)i).ToArray(), 4096));
        var kind = VaultPaths.KindFromPath(path);
        var meta = new Dictionary<string, object?>
        {
            ["schemaVersion"] = 1,
            ["path"] = path,
            ["number"] = number,
            ["kind"] = kind,
            ["swVersion"] = 2026,
            ["properties"] = props ?? new { Number = number ?? "", Description = Path.GetFileNameWithoutExtension(path),
                Designer = _user, Subsystem = "IN", Revision = revision },
            ["configurations"] = configurations ?? (kind == "drawing" ? Array.Empty<object>()
                : new object[] { new { name = "Default", properties = new { Material = material ?? "6061-T6", Process = "CNC router" } } }),
            ["references"] = refs ?? Array.Empty<object>(),
        };
        Write(VaultPaths.CadToMeta(path), Encoding.UTF8.GetBytes(JsonSerializer.Serialize(meta, new JsonSerializerOptions { WriteIndented = true })));
    }

    public async Task<string> CommitPush(string message, params string[] pushOptions)
    {
        await Run("add", "-A");
        await Run("commit", "-q", "-m", message);
        await Run("pull", "-q", "--rebase", "origin", TestEnv.Need("BRANCH"));
        var args = new List<string> { "push", "-q" };
        foreach (var o in pushOptions) { args.Add("-o"); args.Add(o); }
        args.AddRange(["origin", "HEAD:" + TestEnv.Need("BRANCH")]);
        await Run(args.ToArray());
        return (await Run("rev-parse", "HEAD")).Trim();
    }

    public void Dispose() => PortalFixture.DeleteTree(Dir);
}

public static class Json
{
    public static async Task<JsonElement> Read(HttpResponseMessage r)
    {
        var text = await r.Content.ReadAsStringAsync();
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    public static StringContent Body(object o) => new(JsonSerializer.Serialize(o), Encoding.UTF8, "application/json");
}
