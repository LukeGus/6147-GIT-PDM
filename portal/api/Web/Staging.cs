using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Pdm.Portal.Numbers;

namespace Pdm.Portal.Web;

public sealed record StagedFile(string Name, long Size, string Sha256, string? FromZip);
public sealed record StagedUpload(string Id, string Owner, DateTimeOffset Created, List<StagedFile> Files);

// Holds uploaded files between "check these files" and "check in". Zips (from Pack and Go) are unpacked here.
// Each upload belongs to the person who sent it and is removed after a day.
public sealed class Staging(IOptions<PortalOptions> options)
{
    private readonly PortalOptions _o = options.Value;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private string Root => Path.Combine(_o.DataDir, "staging");

    public static bool IsId(string id) => id.Length == 32 && id.All(Uri.IsHexDigit);

    public string FilePath(StagedUpload u, string name) => Path.Combine(Root, u.Id, "files", name);

    public async Task<StagedUpload> Save(string owner, IReadOnlyList<IFormFile> uploads, CancellationToken ct)
    {
        Clean();
        if (uploads.Count == 0) throw new PortalProblem(400, "Pick the files you saved in SOLIDWORKS.");
        var total = uploads.Sum(f => f.Length);
        if (total > _o.MaxCheckInBytes) throw new PortalProblem(413, $"That is too much at once. The limit is {_o.MaxCheckInMb} MB.");
        var id = Guid.NewGuid().ToString("n");
        var dir = Path.Combine(Root, id, "files");
        Directory.CreateDirectory(dir);
        var files = new List<StagedFile>();
        try
        {
            foreach (var f in uploads)
            {
                var name = WithoutCopyNumber(CleanName(f.FileName));
                if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    await using var zs = f.OpenReadStream();
                    using var zip = new ZipArchive(zs, ZipArchiveMode.Read);
                    long unpacked = 0;
                    foreach (var entry in zip.Entries.Where(e => e.Name.Length > 0))
                    {
                        unpacked += entry.Length;
                        if (unpacked > _o.MaxCheckInBytes)
                            throw new PortalProblem(413, $"The zip is too big when unpacked. The limit is {_o.MaxCheckInMb} MB.");
                        var inner = WithoutCopyNumber(CleanName(entry.Name));
                        if (inner.StartsWith("~$", StringComparison.Ordinal) || !UploadChecks.IsCad(inner)) continue;
                        await using var es = entry.Open();
                        files.Add(await Store(dir, inner, es, name, files, ct));
                    }
                    continue;
                }
                await using var s = f.OpenReadStream();
                files.Add(await Store(dir, name, s, null, files, ct));
            }
        }
        catch
        {
            Delete(id);
            throw;
        }
        if (files.Count == 0)
        {
            Delete(id);
            throw new PortalProblem(400, "There were no SOLIDWORKS files in the upload.");
        }
        var u = new StagedUpload(id, owner, DateTimeOffset.UtcNow, files);
        await File.WriteAllTextAsync(Path.Combine(Root, id, "upload.json"), JsonSerializer.Serialize(u, Json), ct);
        return u;
    }

    private static async Task<StagedFile> Store(string dir, string name, Stream from, string? zip, List<StagedFile> seen, CancellationToken ct)
    {
        if (seen.Any(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            throw new PortalProblem(400, $"{name} is in the upload twice. Send each file once.");
        var path = Path.Combine(dir, name);
        long size;
        string sha;
        await using (var to = File.Create(path))
        using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
        {
            var buf = new byte[81920];
            int n;
            while ((n = await from.ReadAsync(buf, ct)) > 0)
            {
                hash.AppendData(buf, 0, n);
                await to.WriteAsync(buf.AsMemory(0, n), ct);
            }
            size = to.Length;
            sha = Convert.ToHexStringLower(hash.GetHashAndReset());
        }
        return new StagedFile(name, size, sha, zip);
    }

    public async Task<StagedUpload> Load(string owner, string id, CancellationToken ct)
    {
        var file = Path.Combine(Root, IsId(id) ? id : "missing", "upload.json");
        if (!File.Exists(file)) throw new PortalProblem(404, "That upload is gone. Pick your files again.");
        var u = JsonSerializer.Deserialize<StagedUpload>(await File.ReadAllTextAsync(file, ct), Json)
            ?? throw new PortalProblem(404, "That upload is gone. Pick your files again.");
        if (!u.Owner.Equals(owner, StringComparison.OrdinalIgnoreCase)) throw new PortalProblem(403, "That upload belongs to someone else.");
        return u;
    }

    public void Delete(string id)
    {
        if (!IsId(id)) return;
        try { Directory.Delete(Path.Combine(Root, id), true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private void Clean()
    {
        if (!Directory.Exists(Root)) return;
        foreach (var d in Directory.EnumerateDirectories(Root))
            if (Directory.GetCreationTimeUtc(d) < DateTime.UtcNow.AddDays(-1)) Delete(Path.GetFileName(d));
    }

    // A browser saves a second download of the same file as "Name (1).SLDPRT". Vault files never end like that,
    // so the copy number is dropped and the file matches its vault name again.
    public static string WithoutCopyNumber(string name)
    {
        if (!UploadChecks.IsCad(name)) return name;
        var m = CopyNumber.Match(name);
        return m.Success ? m.Groups[1].Value + m.Groups[2].Value : name;
    }

    private static readonly System.Text.RegularExpressions.Regex CopyNumber =
        new(@"^(.*\S)\s*\(\d{1,3}\)(\.[A-Za-z]+)$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    // Only the file name, never a folder. Browsers send just the name, zips may hold folders.
    public static string CleanName(string name)
    {
        var n = name.Replace('\\', '/');
        n = n[(n.LastIndexOf('/') + 1)..].Trim();
        // Windows rules, since every vault copy is on Windows.
        if (n.Length == 0 || n is "." or ".." || n.IndexOfAny(['<', '>', ':', '"', '|', '?', '*']) >= 0 || n.Any(char.IsControl) ||
            n.EndsWith('.') || n.EndsWith(' '))
            throw new PortalProblem(400, $"The file name {name} cannot be used.");
        return n;
    }
}
