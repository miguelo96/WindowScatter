using System;
using System.IO;

namespace WindowScatter
{
    /// <summary>
    /// Tiny append-only log in %LOCALAPPDATA%\WindowScatter\log.txt. The app has
    /// no visible UI, so this is the only place errors can be diagnosed from.
    /// </summary>
    internal static class Log
    {
        private static readonly object gate = new object();
        private const long MaxBytes = 512 * 1024;

        public static string FilePath { get; } = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WindowScatter", "log.txt");

        public static void Info(string message) => Write("INFO", message);

        public static void Error(string context, Exception ex) => Write("ERROR", $"{context}: {ex}");

        private static void Write(string level, string message)
        {
            try
            {
                lock (gate)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                    var info = new FileInfo(FilePath);
                    if (info.Exists && info.Length > MaxBytes)
                    {
                        string old = FilePath + ".1";
                        File.Delete(old);
                        File.Move(FilePath, old);
                    }
                    File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}{Environment.NewLine}");
                }
            }
            catch { }
            System.Diagnostics.Debug.WriteLine($"[{level}] {message}");
        }
    }
}
