using System.IO.Compression;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Pdm.Portal.Data;
using Pdm.Portal.Gitea;
using Pdm.Portal.Indexing;
using Pdm.Portal.Numbers;

namespace Pdm.Portal.Web;

// Zips of vault files with their folders kept, so SOLIDWORKS finds every part of an assembly after unzipping.
public sealed class DownloadSet(PortalDb db, GiteaClient gitea, IOptions<PortalOptions> options)
{
    public const string ReadMeName = "How to open these files.txt";
    private const int MaxFiles = 2000;

    public static string ReadMe(string vaultPath) =>
        "These files keep the vault folders, so SOLIDWORKS can find every part.\r\n\r\n" +
        "1. Unzip everything into " + vaultPath + " if you can write there. Otherwise unzip into any folder, for example Documents.\r\n" +
        "2. Keep the folders as they are. Do not move files out of them.\r\n" +
        "3. Open the file in SOLIDWORKS.\r\n" +
        "4. When you are done, save in SOLIDWORKS with the same file name, then check it in on the website.\r\n";

    // The file plus everything it uses, as of the newest check in.
    public async Task<List<FileVersion>> WithReferences(long fileId, CancellationToken ct)
    {
        var f = await db.Files.AsNoTracking().FirstOrDefaultAsync(x => x.Id == fileId, ct) ?? throw new PortalProblem(404, "That file was not found.");
        if (f.Deleted || f.LatestVersionId == null) throw new PortalProblem(404, "That file has no current version.");
        var result = new Dictionary<string, FileVersion>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<long>([f.LatestVersionId.Value]);
        while (queue.Count > 0 && result.Count < MaxFiles)
        {
            var id = queue.Dequeue();
            var v = await db.Versions.AsNoTracking().Include(x => x.Commit).Include(x => x.References).FirstOrDefaultAsync(x => x.Id == id, ct);
            if (v == null || v.Change == "D" || !result.TryAdd(v.Path, v)) continue;
            var children = v.References.Select(r => r.ChildPath.ToLower()).Distinct().ToList();
            if (children.Count == 0) continue;
            var ids = await db.Files.AsNoTracking()
                .Where(x => x.Repo == f.Repo && !x.Deleted && x.LatestVersionId != null && children.Contains(x.Path.ToLower()))
                .Select(x => x.LatestVersionId!.Value).ToListAsync(ct);
            foreach (var c in ids) queue.Enqueue(c);
        }
        return result.Values.OrderBy(v => v.Path).ToList();
    }

    public async Task<List<FileVersion>> Folder(string? repo, string path, CancellationToken ct)
    {
        var r = options.Value.CanonicalRepo(repo);
        var prefix = path.Replace('\\', '/').Trim('/');
        if (prefix.Length == 0) throw new PortalProblem(400, "Pick a folder to download.");
        var lower = prefix.ToLower() + "/";
        var ids = await db.Files.AsNoTracking()
            .Where(x => x.Repo == r && !x.Deleted && x.LatestVersionId != null && x.Path.ToLower().StartsWith(lower))
            .OrderBy(x => x.Path).Select(x => x.LatestVersionId!.Value).Take(MaxFiles + 1).ToListAsync(ct);
        if (ids.Count == 0) throw new PortalProblem(404, "That folder has no files.");
        if (ids.Count > MaxFiles) throw new PortalProblem(413, $"That folder has more than {MaxFiles} files. Pick a smaller folder.");
        return await db.Versions.AsNoTracking().Include(x => x.Commit).Where(v => ids.Contains(v.Id)).OrderBy(v => v.Path).ToListAsync(ct);
    }

    public IResult Zip(HttpContext ctx, string name, List<FileVersion> files, string vaultPath, CancellationToken ct)
    {
        // The zip writer still makes a few small synchronous writes when an entry closes.
        var io = ctx.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpBodyControlFeature>();
        if (io != null) io.AllowSynchronousIO = true;
        return Results.Stream(async body =>
        {
            await using var zip = new ZipArchive(body, ZipArchiveMode.Create, leaveOpen: true);
            var readme = zip.CreateEntry(ReadMeName, CompressionLevel.Fastest);
            await using (var w = await readme.OpenAsync(ct)) await w.WriteAsync(Encoding.UTF8.GetBytes(ReadMe(vaultPath)), ct);
            foreach (var v in files)
            {
                using var res = await gitea.Media(v.Repo, v.Path, v.Commit.Sha, ct);
                var entry = zip.CreateEntry(v.Path, CompressionLevel.Fastest);
                entry.LastWriteTime = v.Commit.Date;
                await using var to = await entry.OpenAsync(ct);
                await res.Content.CopyToAsync(to, ct);
            }
        }, "application/zip", name);
    }
}
