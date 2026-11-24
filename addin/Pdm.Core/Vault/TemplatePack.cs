using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Frc6147.Pdm.Core.Git;

namespace Frc6147.Pdm.Core.Vault
{
    public sealed partial class Vault
    {
        public const string TeamMaterials = "6147 Materials.sldmat";
        private static readonly string[] TeamTemplates =
        {
            "6147 Part.prtdot", "6147 Assembly.asmdot", "6147 Drawing.drwdot",
            "6147 ANSI A.slddrt", "6147 BOM.sldbomtbt", TeamMaterials
        };

        private string TemplateRef => "refs/tags/" + Settings.TemplatesRelease;

        internal async Task UpdateTemplatesAsync(CancellationToken ct)
        {
            if (string.IsNullOrEmpty(Settings.TemplatesRelease)) return;
            await G(ct, "fetch", "origin", TemplateRef + ":" + TemplateRef).ConfigureAwait(false);
            if (!File.Exists(Full(Settings.TemplatesDir + "/" + TeamTemplates[0]))) return;
            var pull = await G(ct, "lfs", "pull", "--include", Settings.TemplatesDir + "/**", "--exclude", "")
                .ConfigureAwait(false);
            if (!pull.Ok) throw new GitException(new[] { "lfs", "pull" }, pull);
        }

        public async Task<string> ApprovedTemplateAsync(string extension, CancellationToken ct)
        {
            if (string.IsNullOrEmpty(Settings.TemplatesRelease)) return null;
            var name = TeamTemplates.Single(n => n.EndsWith("." + extension, StringComparison.OrdinalIgnoreCase));
            var required = extension == "drwdot" ? new[] { name, "6147 ANSI A.slddrt" } : new[] { name };
            async Task<string> Missing()
            {
                foreach (var file in required)
                {
                    var path = Settings.TemplatesDir + "/" + file;
                    var full = Full(path);
                    if (!File.Exists(full) || VaultPaths.IsLfsPointer(full)) return file;
                    var pointer = await G(ct, "show", TemplateRef + ":" + path).ConfigureAwait(false);
                    using (var input = File.OpenRead(full))
                    using (var sha = SHA256.Create())
                    {
                        var digest = BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "").ToLowerInvariant();
                        if (!pointer.Ok || !pointer.Out.Split('\n').Any(l => l.Trim() == "oid sha256:" + digest)) return file;
                    }
                }
                return null;
            }
            var missing = await Missing().ConfigureAwait(false);
            if (missing != null)
            {
                await Exclusive(async () => { await UpdateTemplatesAsync(ct).ConfigureAwait(false); return true; }, ct).ConfigureAwait(false);
                missing = await Missing().ConfigureAwait(false);
                if (missing != null) throw MissingTemplate(missing);
            }
            return Full(Settings.TemplatesDir + "/" + name);
        }

        private static PdmException MissingTemplate(string name) =>
            new PdmException("The approved " + name + " is missing or changed. Choose Get latest. If it still fails, ask an admin.");
    }
}
