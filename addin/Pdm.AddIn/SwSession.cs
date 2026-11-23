using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Threading;
using Frc6147.Pdm.Core;
using SolidWorks.Interop.sldworks;

namespace Frc6147.Pdm.AddIn
{
    internal static class SwSession
    {
        [DllImport("ole32.dll", PreserveSig = false)]
        private static extern void CreateBindCtx(uint reserved, out IBindCtx context);

        public static SldWorks Start(string exe)
        {
            using (var process = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false }))
            {
                var timer = Stopwatch.StartNew();
                while (!process.HasExited && timer.Elapsed < TimeSpan.FromMinutes(2))
                {
                    var sw = Find(process.Id);
                    if (sw != null) return sw;
                    Thread.Sleep(250);
                }
                throw new PdmException("Could not open a separate SOLIDWORKS session.");
            }
        }

        private static SldWorks Find(int pid)
        {
            CreateBindCtx(0, out var context);
            context.GetRunningObjectTable(out var table);
            table.EnumRunning(out var items);
            try
            {
                var monikers = new IMoniker[1];
                while (items.Next(1, monikers, IntPtr.Zero) == 0)
                {
                    var key = monikers[0];
                    try
                    {
                        key.GetDisplayName(context, null, out var name);
                        if (!name.TrimStart('!').Equals("SolidWorks_PID_" + pid, StringComparison.OrdinalIgnoreCase)) continue;
                        table.GetObject(key, out var obj);
                        if (obj is SldWorks sw && sw.GetProcessID() == pid) return sw;
                    }
                    catch (COMException) { }
                    finally { Marshal.ReleaseComObject(key); }
                }
                return null;
            }
            finally
            {
                Marshal.ReleaseComObject(items);
                Marshal.ReleaseComObject(table);
                Marshal.ReleaseComObject(context);
            }
        }
    }
}
