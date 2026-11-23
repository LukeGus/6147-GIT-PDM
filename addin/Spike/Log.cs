using System;
using System.IO;

namespace Frc6147.PdmSpike
{
    // Writes to %TEMP%\6147Spike\spike.log and to the task pane.
    internal static class Log
    {
        public static readonly string Folder = Path.Combine(Path.GetTempPath(), "6147Spike");
        public static readonly string FilePath = Path.Combine(Folder, "spike.log");
        public static event Action<string> Line;

        public static void Write(string message)
        {
            var line = DateTime.Now.ToString("HH:mm:ss.fff") + "  " + message;
            try
            {
                Directory.CreateDirectory(Folder);
                File.AppendAllText(FilePath, line + Environment.NewLine);
            }
            catch
            {
                // Logging must never break SOLIDWORKS
            }
            try { Line?.Invoke(line); } catch { }
        }

        public static void Error(string where, Exception ex) => Write("ERROR in " + where + ": " + ex);
    }
}
