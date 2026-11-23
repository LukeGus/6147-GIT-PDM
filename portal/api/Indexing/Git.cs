using System.Diagnostics;
using System.Text;

namespace Pdm.Portal.Indexing;

public sealed record CommitInfo(string Sha, string[] Parents, string Author, string Email, DateTimeOffset Date, string Message);
public sealed record Change(char Status, string Path, string? OldPath);

// Runs git on the portal's mirror clones. Tokens go in through environment variables, never the command line.
public sealed class Git(string gitPath, string repoDir)
{
    public string RepoDir => repoDir;
    public Dictionary<string, string> Env { get; } = new();

    public async Task<string> Run(CancellationToken ct, params string[] args)
    {
        var (code, stdout, stderr) = await RunRaw(ct, args);
        if (code != 0) throw new InvalidOperationException($"git {args.FirstOrDefault()} failed ({code}): {stderr.Trim()}");
        return stdout;
    }

    public async Task<(int Code, string Out, string Err)> RunRaw(CancellationToken ct, params string[] args)
    {
        var psi = Start(args);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Could not start git");
        var outTask = p.StandardOutput.ReadToEndAsync(ct);
        var errTask = p.StandardError.ReadToEndAsync(ct);
        await p.WaitForExitAsync(ct);
        return (p.ExitCode, await outTask, await errTask);
    }

    private ProcessStartInfo Start(IEnumerable<string> args)
    {
        var psi = new ProcessStartInfo(gitPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
        };
        if (Directory.Exists(repoDir)) psi.WorkingDirectory = repoDir;
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add("core.quotepath=false");
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        psi.Environment["GIT_LFS_SKIP_SMUDGE"] = "1";
        foreach (var (k, v) in Env) psi.Environment[k] = v;
        return psi;
    }

    // Sends an Authorization header with every request, through GIT_CONFIG_* variables.
    public void UseHeader(string header)
    {
        Env["GIT_CONFIG_COUNT"] = "1";
        Env["GIT_CONFIG_KEY_0"] = "http.extraHeader";
        Env["GIT_CONFIG_VALUE_0"] = header;
    }

    public async Task<string?> ResolveRef(string rev, CancellationToken ct)
    {
        var (code, o, _) = await RunRaw(ct, "rev-parse", "--verify", "--quiet", rev + "^{commit}");
        return code == 0 ? o.Trim() : null;
    }

    public async Task<bool> IsAncestor(string a, string b, CancellationToken ct)
    {
        var (code, _, _) = await RunRaw(ct, "merge-base", "--is-ancestor", a, b);
        return code == 0;
    }

    // Commits after "from" up to "to", oldest first.
    public async Task<List<CommitInfo>> Commits(string? from, string to, CancellationToken ct)
    {
        var range = from == null ? to : $"{from}..{to}";
        var o = await Run(ct, "log", "--reverse", "--topo-order", "--format=%H%x1f%P%x1f%an%x1f%ae%x1f%aI%x1f%B%x1e", range);
        var list = new List<CommitInfo>();
        foreach (var rec in o.Split('\x1e'))
        {
            var r = rec.TrimStart('\n');
            if (r.Length == 0) continue;
            var f = r.Split('\x1f');
            if (f.Length < 6) continue;
            list.Add(new CommitInfo(f[0], f[1].Split(' ', StringSplitOptions.RemoveEmptyEntries), f[2], f[3],
                DateTimeOffset.Parse(f[4]).ToUniversalTime(), f[5].Trim()));
        }
        return list;
    }

    // Paths changed by a commit compared with its first parent, with renames found.
    public async Task<List<Change>> Changes(CommitInfo c, CancellationToken ct)
    {
        var args = new List<string> { "diff-tree", "-r", "-M", "--no-commit-id", "--name-status", "-z" };
        if (c.Parents.Length == 0) args.Add("--root");
        else args.Add(c.Parents[0]);
        args.Add(c.Sha);
        var o = await Run(ct, args.ToArray());
        return ParseChanges(o);
    }

    public static List<Change> ParseChanges(string z)
    {
        var parts = z.Split('\0');
        var list = new List<Change>();
        for (var i = 0; i < parts.Length; i++)
        {
            var s = parts[i];
            if (s.Length == 0) continue;
            var status = s[0];
            if (status is 'R' or 'C')
            {
                if (i + 2 >= parts.Length) break;
                list.Add(new Change(status, parts[i + 2], parts[i + 1]));
                i += 2;
            }
            else
            {
                if (i + 1 >= parts.Length) break;
                list.Add(new Change(status, parts[i + 1], null));
                i += 1;
            }
        }
        return list;
    }

    // Reads blobs by "commit:path". Missing ones come back as null.
    public async Task<Dictionary<string, (string Oid, byte[] Data)?>> ReadBlobs(IEnumerable<string> specs, CancellationToken ct)
    {
        var result = new Dictionary<string, (string, byte[])?>();
        var list = specs.Distinct().ToList();
        if (list.Count == 0) return result;
        var psi = Start(new[] { "cat-file", "--batch" });
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Could not start git");
        var errTask = p.StandardError.ReadToEndAsync(ct);
        var writer = Task.Run(async () =>
        {
            var stdin = p.StandardInput;
            stdin.NewLine = "\n";
            foreach (var s in list) await stdin.WriteLineAsync(s);
            stdin.Close();
        }, ct);
        var stream = p.StandardOutput.BaseStream;
        foreach (var spec in list)
        {
            var header = await ReadLine(stream, ct);
            if (header == null) break;
            if (header.EndsWith(" missing") || header.EndsWith(" ambiguous"))
            {
                result[spec] = null;
                continue;
            }
            var h = header.Split(' ');
            var size = long.Parse(h[2]);
            var data = new byte[size];
            await stream.ReadExactlyAsync(data, ct);
            stream.ReadByte();
            result[spec] = h[1] == "blob" ? (h[0], data) : null;
        }
        await writer;
        await p.WaitForExitAsync(ct);
        await errTask;
        return result;
    }

    private static async Task<string?> ReadLine(Stream s, CancellationToken ct)
    {
        var buf = new List<byte>();
        var one = new byte[1];
        while (true)
        {
            var n = await s.ReadAsync(one, ct);
            if (n == 0) return buf.Count == 0 ? null : Encoding.UTF8.GetString(buf.ToArray());
            if (one[0] == '\n') return Encoding.UTF8.GetString(buf.ToArray());
            buf.Add(one[0]);
        }
    }
}

public static class LfsPointer
{
    // Returns (oid, size) if the blob is a Git LFS pointer file.
    public static (string Oid, long Size)? Parse(byte[] data)
    {
        if (data.Length > 1024) return null;
        var text = Encoding.UTF8.GetString(data);
        if (!text.StartsWith("version https://git-lfs.github.com/spec/v1")) return null;
        string? oid = null;
        long? size = null;
        foreach (var line in text.Split('\n'))
        {
            if (line.StartsWith("oid sha256:")) oid = line["oid sha256:".Length..].Trim();
            else if (line.StartsWith("size ") && long.TryParse(line[5..].Trim(), out var s)) size = s;
        }
        return oid != null && size != null && oid.Length == 64 ? (oid, size.Value) : null;
    }
}
