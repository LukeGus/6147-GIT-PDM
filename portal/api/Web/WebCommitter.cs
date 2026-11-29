using System.Collections.Concurrent;
using System.Text;
using Microsoft.Extensions.Options;
using Pdm.Portal.Indexing;
using Pdm.Portal.Numbers;

namespace Pdm.Portal.Web;

// One path in a website check in. Content null means remove the path.
public sealed record TreeChange(string Path, byte[]? Content);

// Makes check ins for the website. Builds the commit in the portal's own bare clone with git plumbing, then pushes it
// as the person, so the server hook checks it like any check in from the add-in.
public sealed class WebCommitter(IOptions<PortalOptions> options, ILogger<WebCommitter> log)
{
    private readonly PortalOptions _o = options.Value;
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates = new(StringComparer.OrdinalIgnoreCase);
    public const string SourceTrailer = "Pdm-Source: web";

    public string Dir(string repo) => Path.Combine(_o.DataDir, "web", repo.ToLowerInvariant() + ".git");
    private string HooksDir => Path.Combine(_o.DataDir, "web", "no-hooks");
    private string RemoteUrl(string repo) => $"{_o.GiteaLocalUrl.TrimEnd('/')}/{_o.Org}/{repo}.git";

    private Git ServiceGit(string repo)
    {
        var g = new Git(_o.GitPath, Dir(repo));
        g.UseHeader("Authorization: Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{_o.ServiceUser}:{_o.ServiceToken}")));
        return g;
    }

    private Git UserGit(string repo, UserGitea.Who who)
    {
        var g = new Git(_o.GitPath, Dir(repo));
        g.UseHeader("Authorization: Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{who.Login}:{who.Token}")));
        return g;
    }

    private async Task<string> Fetch(string repo, CancellationToken ct)
    {
        var git = ServiceGit(repo);
        if (!Directory.Exists(Path.Combine(Dir(repo), "objects")))
        {
            Directory.CreateDirectory(Dir(repo));
            await git.Run(ct, "init", "--bare", "-q");
        }
        await git.Run(ct, "config", "remote.origin.url", RemoteUrl(repo));
        await git.Run(ct, "fetch", "--force", "--no-tags", "-q", "origin", $"+refs/heads/{_o.Branch}:refs/heads/{_o.Branch}");
        return await git.ResolveRef($"refs/heads/{_o.Branch}", ct)
            ?? throw new PortalProblem(503, "The vault has no files yet.");
    }

    // A text file at the newest check in, or null.
    public async Task<string?> ReadText(string repo, string path, CancellationToken ct)
    {
        var gate = Gates.GetOrAdd(repo, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            var head = await Fetch(repo, ct);
            var (code, text, _) = await ServiceGit(repo).RunRaw(ct, "cat-file", "blob", $"{head}:{path}");
            return code == 0 ? text : null;
        }
        finally { gate.Release(); }
    }

    // Makes one commit with these changes on the newest main and pushes it as the person. Returns the commit sha.
    public async Task<string> Commit(string repo, UserGitea.Who who, string message, IReadOnlyList<TreeChange> changes,
        IEnumerable<string> pushOptions, CancellationToken ct)
    {
        if (changes.Count == 0) throw new PortalProblem(400, "There is nothing to check in.");
        var gate = Gates.GetOrAdd(repo, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        var temp = Path.Combine(_o.DataDir, "web", "tmp", Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(temp);
        Directory.CreateDirectory(HooksDir);
        try
        {
            var options = new List<string> { "pdm-client=" + _o.WebClient };
            options.AddRange(pushOptions);
            for (var attempt = 1; ; attempt++)
            {
                var head = await Fetch(repo, ct);
                var sha = await Build(repo, who, message, changes, head, temp, ct);
                var push = new List<string> { "-c", "core.hooksPath=" + HooksDir, "push", "--porcelain" };
                foreach (var opt in options) { push.Add("-o"); push.Add(opt); }
                push.AddRange(["origin", $"{sha}:refs/heads/{_o.Branch}"]);
                var (code, stdout, stderr) = await UserGit(repo, who).RunRaw(ct, push.ToArray());
                if (code == 0)
                {
                    await ServiceGit(repo).RunRaw(ct, "update-ref", $"refs/heads/{_o.Branch}", sha);
                    return sha;
                }
                var all = stdout + "\n" + stderr;
                if (HookMessage(all) is { } refused) throw new PortalProblem(409, refused);
                if (all.Contains("Authentication failed", StringComparison.OrdinalIgnoreCase) || all.Contains(" 401", StringComparison.Ordinal) ||
                    all.Contains(" 403", StringComparison.Ordinal))
                    throw new PortalProblem(401, UserGitea.SignInAgain);
                var moved = all.Contains("non-fast-forward", StringComparison.OrdinalIgnoreCase) ||
                    all.Contains("fetch first", StringComparison.OrdinalIgnoreCase) ||
                    all.Contains("stale info", StringComparison.OrdinalIgnoreCase) ||
                    all.Contains("cannot lock ref", StringComparison.OrdinalIgnoreCase);
                if (moved && attempt < 3) continue;
                log.LogWarning("Web check in push failed for {Repo}: {Error}", repo, stderr.Trim());
                throw new PortalProblem(502, moved
                    ? "The vault changed while sending your files. Try again."
                    : "The server did not take the check in. Try again in a minute. If it keeps happening, tell an admin.");
            }
        }
        finally
        {
            gate.Release();
            try { Directory.Delete(temp, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private async Task<string> Build(string repo, UserGitea.Who who, string message, IReadOnlyList<TreeChange> changes, string head,
        string temp, CancellationToken ct)
    {
        var git = ServiceGit(repo);
        var index = Path.Combine(temp, "index");
        if (File.Exists(index)) File.Delete(index);
        git.Env["GIT_INDEX_FILE"] = index;
        // update-index --force-remove wants a work tree. An empty one is enough, nothing is read from it.
        var work = Path.Combine(temp, "work");
        Directory.CreateDirectory(work);
        git.Env["GIT_WORK_TREE"] = work;
        await git.Run(ct, "read-tree", head);

        var writes = changes.Where(c => c.Content != null).ToList();
        if (writes.Count > 0)
        {
            var files = new List<string>();
            for (var i = 0; i < writes.Count; i++)
            {
                var f = Path.Combine(temp, $"blob{i}");
                await File.WriteAllBytesAsync(f, writes[i].Content!, ct);
                files.Add(f);
            }
            var shas = (await git.Run(ct, ["hash-object", "-w", "--no-filters", "--", .. files]))
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (shas.Length != writes.Count) throw new InvalidOperationException("git hash-object gave the wrong number of ids");
            var add = new List<string> { "update-index", "--add" };
            for (var i = 0; i < writes.Count; i++) { add.Add("--cacheinfo"); add.Add($"100644,{shas[i]},{writes[i].Path}"); }
            await git.Run(ct, add.ToArray());
        }
        var removes = changes.Where(c => c.Content == null).Select(c => c.Path).ToList();
        if (removes.Count > 0) await git.Run(ct, ["update-index", "--force-remove", "--", .. removes]);

        var tree = (await git.Run(ct, "write-tree")).Trim();
        var old = (await git.Run(ct, "rev-parse", head + "^{tree}")).Trim();
        if (tree == old) throw new PortalProblem(409, "Nothing changed. The server already has these files.");

        var msgFile = Path.Combine(temp, "message");
        await File.WriteAllTextAsync(msgFile, message.TrimEnd() + "\n\n" + SourceTrailer + "\n", new UTF8Encoding(false), ct);
        var email = $"{who.Login}@{_o.UserEmailDomain}";
        git.Env["GIT_AUTHOR_NAME"] = who.FullName;
        git.Env["GIT_AUTHOR_EMAIL"] = email;
        git.Env["GIT_COMMITTER_NAME"] = who.FullName;
        git.Env["GIT_COMMITTER_EMAIL"] = email;
        return (await git.Run(ct, "commit-tree", tree, "-p", head, "-F", msgFile)).Trim();
    }

    // The plain words the server hook printed, without the git noise around them.
    public static string? HookMessage(string output)
    {
        if (!output.Contains("pre-receive hook declined", StringComparison.OrdinalIgnoreCase) &&
            !output.Contains("Your check-in was stopped", StringComparison.Ordinal)) return null;
        var lines = output.Split('\n')
            .Select(l => l.TrimEnd('\r'))
            .Where(l => l.StartsWith("remote:", StringComparison.Ordinal))
            .Select(l => l["remote:".Length..].Trim())
            .Where(l => l.Length > 0 && !l.StartsWith("error:", StringComparison.OrdinalIgnoreCase) &&
                        !l.Contains("Your changes are still on your computer", StringComparison.Ordinal) &&
                        !l.Contains("Gitea:", StringComparison.Ordinal))
            .ToList();
        return lines.Count == 0 ? "The server stopped the check in. Ask an admin." : string.Join("\n", lines);
    }
}
