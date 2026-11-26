using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Frc6147.Pdm.Core;
using Frc6147.Pdm.Core.Vault;

namespace Frc6147.Pdm.AddIn.Ui
{
    internal sealed partial class PdmPane
    {
        private static async Task RequireCheckout(Vault vault, IList<string> paths)
        {
            var result = await vault.CheckOutAsync(paths, null, default);
            if (!result.Ok) throw new PdmException(string.Join("\n", result.Problems.Concat(result.OutOfDate.Select(p => "Get latest for " + p + "."))));
        }
    }
}
