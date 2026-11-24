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
            foreach (var name in TeamTemplates)
            {
                var path = Settings.TemplatesDir + "/" + name;
                var full = Full(path);
                if (!File.Exists(full) || VaultPaths.IsLfsPointer(full))
                    throw MissingTemplate(name);
                var pointer = await G(ct, "show", TemplateRef + ":" + path).ConfigureAwait(false);
                using (var file = File.OpenRead(full))
                using (var sha = SHA256.Create())
                {
                    var digest = BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "").ToLowerInvariant();
                    if (!pointer.Ok || !pointer.Out.Split('\n').Any(l => l.Trim() == "oid sha256:" + digest))
                        throw MissingTemplate(name);
                }
            }
            return Full(Settings.TemplatesDir + "/" + TeamTemplates.Single(n => n.EndsWith("." + extension, StringComparison.OrdinalIgnoreCase)));
        }

        private static PdmException MissingTemplate(string name) =>
            new PdmException("The approved " + name + " is missing or changed. Choose Get latest. If it still fails, ask an admin.");
    }
}
