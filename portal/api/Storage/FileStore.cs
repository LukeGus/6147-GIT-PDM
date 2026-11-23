using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using Pdm.Portal.Numbers;

namespace Pdm.Portal.Storage;

// Previews and shop files on disk, keyed by the CAD file's LFS oid.
public sealed partial class FileStore(IOptions<PortalOptions> options)
{
    public static readonly IReadOnlyDictionary<string, string> PreviewTypes = new Dictionary<string, string>
    {
        ["preview.png"] = "image/png",
        ["preview.glb"] = "model/gltf-binary",
    };

    public static readonly IReadOnlyDictionary<string, string> ShopTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = "application/pdf",
        [".dxf"] = "image/vnd.dxf",
        [".dwg"] = "image/vnd.dwg",
        [".step"] = "model/step",
        [".stp"] = "model/step",
        [".stl"] = "model/stl",
        [".3mf"] = "model/3mf",
        [".zip"] = "application/zip",
    };

    private string Root => Path.Combine(options.Value.DataDir, "files");

    public static bool IsOid(string oid) => OidRe().IsMatch(oid);

    // Shop file names: letters, digits, space, dot, dash, underscore, and an allowed extension.
    public static bool IsShopName(string name) =>
        ShopNameRe().IsMatch(name) && ShopTypes.ContainsKey(Path.GetExtension(name));

    public string PreviewPath(string oid, string name) => Path.Combine(Root, oid[..2], oid, name);
    public string ShopPath(string oid, string name) => Path.Combine(Root, oid[..2], oid, "shop", name);

    // Streams the body to a temp file, then moves it in place. Returns (size, sha256).
    public async Task<(long Size, string Sha256)> Save(string dest, Stream body, long maxBytes, CancellationToken ct)
    {
        var tmpDir = Path.Combine(Root, "tmp");
        Directory.CreateDirectory(tmpDir);
        var tmp = Path.Combine(tmpDir, Guid.NewGuid().ToString("n"));
        long size = 0;
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        try
        {
            await using (var f = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
            {
                var buf = new byte[81920];
                int n;
                while ((n = await body.ReadAsync(buf, ct)) > 0)
                {
                    size += n;
                    if (size > maxBytes)
                        throw new PortalProblem(413, $"The file is too big. The limit is {maxBytes / 1024 / 1024} MB.");
                    sha.AppendData(buf, 0, n);
                    await f.WriteAsync(buf.AsMemory(0, n), ct);
                }
            }
            if (size == 0) throw new PortalProblem(400, "The file is empty.");
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Move(tmp, dest, true);
            return (size, Convert.ToHexStringLower(sha.GetHashAndReset()));
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    [GeneratedRegex("^[0-9a-f]{64}$")]
    private static partial Regex OidRe();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9 ._\-]{0,150}$")]
    private static partial Regex ShopNameRe();
}
