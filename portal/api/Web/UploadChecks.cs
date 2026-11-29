using System.Text;

namespace Pdm.Portal.Web;

public sealed record CheckLine(bool Ok, string Text);

// Plain checks on files people upload from the website, each with what to do when it fails.
public static class UploadChecks
{
    public static readonly string[] CadExtensions = [".sldprt", ".sldasm", ".slddrw"];

    public static bool IsCad(string name) => CadExtensions.Contains(Path.GetExtension(name).ToLowerInvariant());

    // A real SOLIDWORKS file is never this small.
    public const long MinCadBytes = 1024;

    public static List<CheckLine> Cad(string uploaded, long size, string sha256, string expectedName, string? currentOid)
    {
        var lines = new List<CheckLine>();
        var sameName = uploaded.Equals(expectedName, StringComparison.OrdinalIgnoreCase);
        lines.Add(sameName
            ? new CheckLine(true, "The name matches " + expectedName + ".")
            : new CheckLine(false, $"You uploaded {uploaded}. Save it with the same name, {expectedName}."));
        var ext = Path.GetExtension(expectedName);
        if (!Path.GetExtension(uploaded).Equals(ext, StringComparison.OrdinalIgnoreCase))
            lines.Add(new CheckLine(false, $"This must be a {ext.TrimStart('.').ToUpperInvariant()} file."));
        lines.Add(size >= MinCadBytes
            ? new CheckLine(true, "The file has content.")
            : new CheckLine(false, "The file is empty or broken. Save it again in SOLIDWORKS."));
        if (currentOid != null)
            lines.Add(sha256 != currentOid
                ? new CheckLine(true, "It has your changes.")
                : new CheckLine(false, "This is the same file you downloaded. Did you press Save in SOLIDWORKS?"));
        return lines;
    }

    // Exports for the shop. Returns null when the file looks right.
    public static string? Export(string name, byte[] head, long size)
    {
        var ext = Path.GetExtension(name).ToLowerInvariant();
        var text = Encoding.ASCII.GetString(head, 0, Math.Min(head.Length, 512));
        switch (ext)
        {
            case ".pdf":
                return text.StartsWith("%PDF-", StringComparison.Ordinal) ? null : "This is not a PDF. In SOLIDWORKS use File, Save As, and pick Adobe Portable Document Format (*.pdf).";
            case ".step":
            case ".stp":
                return text.TrimStart('﻿').StartsWith("ISO-10303-21", StringComparison.Ordinal) ? null : "This is not a STEP file. Use File, Save As, and pick STEP AP214 (*.step).";
            case ".stl":
                var binary = size >= 84 && head.Length >= 84 && 84 + 50L * BitConverter.ToUInt32(head, 80) == size;
                return binary || text.TrimStart().StartsWith("solid", StringComparison.OrdinalIgnoreCase) ? null : "This is not an STL file. Use File, Save As, and pick STL (*.stl).";
            case ".dxf":
                return text.Contains("SECTION", StringComparison.Ordinal) ? null : "This is not a DXF file. Use File, Save As, and pick DXF (*.dxf).";
            case ".glb":
                return text.StartsWith("glTF", StringComparison.Ordinal) ? null : "This is not a GLB file. Use File, Save As, and pick glTF Binary (*.glb).";
            case ".dwg":
            case ".3mf":
            case ".zip":
                return size > 0 ? null : "The file is empty.";
            default:
                return "This kind of file is not used here.";
        }
    }

    public static async Task<byte[]> Head(string file, CancellationToken ct)
    {
        await using var s = File.OpenRead(file);
        var buf = new byte[512];
        var n = await s.ReadAtLeastAsync(buf, buf.Length, false, ct);
        return buf[..n];
    }
}
