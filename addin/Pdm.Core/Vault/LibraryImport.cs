using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Frc6147.Pdm.Core.Vault
{
    // What a student fills in to add a vendor part to the library.
    public sealed class LibraryImportRequest
    {
        public string Vendor { get; set; } = "";
        public string VendorPn { get; set; } = "";
        public string Name { get; set; } = "";
        public string Category { get; set; } = "";
        public string Material { get; set; } = "";
        public string SourcePage { get; set; } = "";
        // A STEP or ZIP on this PC, or an HTTPS link to one.
        public string File { get; set; } = "";
        public string Url { get; set; } = "";
        public string ZipEntry { get; set; } = "";
    }

    public static class LibraryImport
    {
        // Folders under the library folder. The first part is the group shown in the pane and on the website.
        public static readonly string[] Categories =
        {
            "Electronics/Motors", "Electronics/Motor controllers", "Electronics/Sensors", "Electronics/Power and control",
            "Motion/Gearboxes", "Motion/Swerve", "Motion/Wheels", "Motion/Sprockets and chain", "Motion/Pulleys and belts",
            "Motion/Gears", "Motion/Bearings", "Motion/Shafts and hubs",
            "Structure/Tube and channel", "Structure/Brackets and gussets",
            "Hardware/Screws", "Hardware/Nuts and washers", "Hardware/Rivets", "Hardware/Standoffs and spacers",
            "Hardware/Shaft collars", "Hardware/Bearings", "Other",
        };

        public static readonly string[] Vendors =
        {
            "REV Robotics", "CTRE", "WCP", "AndyMark", "The Thrifty Bot", "Swerve Drive Specialties", "Redux Robotics",
            "Limelight", "VEX Robotics", "Studica", "Swyft Robotics", "McMaster-Carr", "Other",
        };

        private static readonly Regex Pn = new Regex(@"^[A-Za-z0-9][A-Za-z0-9.-]{0,39}$");
        private static readonly Regex Words = new Regex(@"^[A-Za-z0-9][A-Za-z0-9 .#-]{0,59}$");

        public static List<string> Problems(LibraryImportRequest r)
        {
            var p = new List<string>();
            if (!Words.IsMatch(r.Vendor?.Trim() ?? "")) p.Add("Pick or type the vendor, like REV Robotics.");
            if (!Pn.IsMatch(r.VendorPn?.Trim() ?? "")) p.Add("Type the vendor part number using letters, numbers, dots and dashes, like REV-21-1650.");
            if (!Words.IsMatch(r.Name?.Trim() ?? "")) p.Add("Type a short name using letters, numbers, spaces, dots, # and dashes, like NEO Vortex.");
            if (!Categories.Contains(r.Category ?? "")) p.Add("Pick a category.");
            if (!string.IsNullOrWhiteSpace(r.SourcePage) && !IsHttps(r.SourcePage)) p.Add("The product page must be an https:// link.");
            var hasFile = !string.IsNullOrWhiteSpace(r.File);
            var hasUrl = !string.IsNullOrWhiteSpace(r.Url);
            if (hasFile == hasUrl) p.Add("Pick a STEP or ZIP file, or paste a download link.");
            else if (hasUrl && !IsHttps(r.Url)) p.Add("The download link must start with https://.");
            else if (hasFile && !IsStepOrZip(r.File)) p.Add("Pick a .step, .stp or .zip file.");
            return p;
        }

        public static bool IsHttps(string url) =>
            Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps && string.IsNullOrEmpty(u.UserInfo);

        public static bool IsStepName(string name) =>
            name.EndsWith(".step", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".stp", StringComparison.OrdinalIgnoreCase);

        public static bool IsStepOrZip(string name) => IsStepName(name) || name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

        public static bool IsStepFile(string path)
        {
            using (var reader = new StreamReader(path))
                return (reader.ReadLine() ?? "").Trim() == "ISO-10303-21;";
        }

        public static bool IsZip(string path)
        {
            using (var f = System.IO.File.OpenRead(path))
                return f.Length > 4 && f.ReadByte() == 'P' && f.ReadByte() == 'K';
        }

        // STEP files in a ZIP, smallest path first.
        public static List<string> StepEntries(string zip)
        {
            using (var archive = ZipFile.OpenRead(zip))
                return archive.Entries.Where(e => e.Length > 0 && IsStepName(e.FullName))
                    .Select(e => e.FullName).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        }

        public static void ExtractEntry(string zip, string entry, string destination, long maxBytes)
        {
            using (var archive = ZipFile.OpenRead(zip))
            {
                var found = archive.Entries.Where(e => e.FullName == entry).ToList();
                if (found.Count != 1) throw new PdmException("That file is not in the ZIP.");
                if (found[0].Length > maxBytes) throw new PdmException("The STEP file in the ZIP is too big.");
                found[0].ExtractToFile(destination, true);
            }
        }

        public static async Task DownloadAsync(HttpClient http, string url, string destination, long maxBytes, CancellationToken ct)
        {
            if (!IsHttps(url)) throw new PdmException("The download link must start with https://.");
            using (var res = await http.GetAsync(url.Trim(), HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                if (!res.IsSuccessStatusCode) throw new PdmException("The vendor site said " + (int)res.StatusCode + ". Download the file in your browser and pick it instead.");
                if (res.Content.Headers.ContentLength > maxBytes) throw new PdmException("The download is too big for the library.");
                using (var input = await res.Content.ReadAsStreamAsync().ConfigureAwait(false))
                using (var output = System.IO.File.Create(destination))
                {
                    var buffer = new byte[81920];
                    long total = 0;
                    int n;
                    while ((n = await input.ReadAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false)) > 0)
                    {
                        total += n;
                        if (total > maxBytes) throw new PdmException("The download is too big for the library.");
                        await output.WriteAsync(buffer, 0, n, ct).ConfigureAwait(false);
                    }
                }
            }
        }

        public static string Sha256(string path)
        {
            using (var sha = SHA256.Create())
            using (var f = System.IO.File.OpenRead(path))
                return BitConverter.ToString(sha.ComputeHash(f)).Replace("-", "");
        }

        public static string FileName(string number, LibraryImportRequest r) =>
            number + " " + r.Vendor.Trim() + " " + r.VendorPn.Trim() + " " + r.Name.Trim() + ".SLDPRT";

        public static string TargetFolder(string libraryDir, string category) => libraryDir.TrimEnd('/') + "/" + category;

        public static string Notes(LibraryImportRequest r, string sha) =>
            (IsHttps(r.SourcePage) ? "Source: " + r.SourcePage.Trim() + ". " : "") +
            "CAD from " + r.Vendor.Trim() + " for team use only, do not share outside the team. " +
            "Converted to a standalone SOLIDWORKS part. STEP SHA256: " + sha + ".";

        public static Dictionary<string, string> Card(string number, LibraryImportRequest r, string sha) =>
            new Dictionary<string, string>
            {
                ["Number"] = number,
                ["Name"] = r.Name.Trim(),
                ["Vendor"] = r.Vendor.Trim(),
                ["Vendor PN"] = r.VendorPn.Trim(),
                ["Process"] = "COTS",
                ["Material"] = string.IsNullOrWhiteSpace(r.Material) ? "Mixed" : r.Material.Trim(),
                ["Source"] = IsHttps(r.SourcePage) ? r.SourcePage.Trim() : "",
                ["Notes"] = Notes(r, sha),
            };
    }
}
