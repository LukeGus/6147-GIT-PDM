using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Frc6147.Pdm.Core;
using Frc6147.Pdm.Core.Portal;
using Frc6147.Pdm.Core.Vault;

namespace Frc6147.Pdm.AddIn.Ui
{
    internal sealed partial class PdmPane
    {
        internal async Task Revise(Node node, long id)
        {
            try
            {
                var form = new InputForm("Revise " + VaultPaths.FileName(node.Path));
                var reason = form.Text("Why does it need a change?");
                if (!form.Show("Revise")) return;
                if (string.IsNullOrWhiteSpace(reason.Text)) throw new PdmException("Enter a reason to revise.");
                var vault = _app.Vault;
                var releases = await vault.Portal.GetAsync<List<ReleaseInfo>>("/files/" + id + "/releases", default);
                var current = releases?.FirstOrDefault();
                var paths = (current?.DrawingPaths ?? new List<string>()).Append(current?.Path ?? node.Path).Distinct().ToList();
                await RequireCheckout(vault, paths);
                await vault.Portal.PostAsync<FileSummary>("/files/" + id + "/revise", new { reason = reason.Text.Trim() }, default);
                try
                {
                    foreach (var path in paths)
                        _app.Host.WriteProperties(vault.CheckedCadPath(path), new Dictionary<string, string> { ["State"] = "Work in progress" });
                }
                finally { _app.Host.Finish(); }
                _app.Show(MessageKind.Info, "Make your changes, then check in.");
                _app.SoonRefresh(true);
            }
            catch (Exception ex) { _app.Show(MessageKind.Error, ex.Message); }
        }

        private static async Task RequireCheckout(Vault vault, IList<string> paths)
        {
            var result = await vault.CheckOutAsync(paths, null, default);
            if (!result.Ok) throw new PdmException(string.Join("\n", result.Problems.Concat(result.OutOfDate.Select(p => "Get latest for " + p + "."))));
        }

    }
}
