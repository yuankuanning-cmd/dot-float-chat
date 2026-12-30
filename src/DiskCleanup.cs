using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace DotFloatChat
{
    /// <summary>
    /// Periodic, non-blocking background cleanup for stale build/test leftovers.
    /// Reads optional machine-local rules from %APPDATA%\DotFloatChat\cleanup_paths.txt
    /// so no local paths or project names are hardcoded in source.
    /// Rule format (one per line, # comments ignored):
    ///   glob|&lt;directory&gt;|&lt;namePrefix&gt;|&lt;maxAgeHours&gt;
    ///   target|&lt;directory&gt;|&lt;namePrefix&gt;|&lt;maxAgeHours&gt;   (skipped if cargo/rustc is running)
    /// </summary>
    internal static class DiskCleanup
    {
        private static readonly TimeSpan InitialDelay = TimeSpan.FromSeconds(90);
        private static readonly TimeSpan RepeatInterval = TimeSpan.FromHours(4);
        private const long MaxLogBytes = 256 * 1024;

        private static System.Threading.Timer _timer;
        private static int _running;

        public static void Start()
        {
            if (_timer != null) return;
            _timer = new System.Threading.Timer(OnTick, null, InitialDelay, RepeatInterval);
        }

        public static void Stop()
        {
            System.Threading.Timer t = Interlocked.Exchange(ref _timer, null);
            if (t != null) t.Dispose();
        }

        private static void OnTick(object state)
        {
            if (Interlocked.CompareExchange(ref _running, 1, 0) != 0) return;
            try
            {
                RunOnce();
            }
            catch
            {
                // Never crash host app due to cleanup I/O issues.
            }
            finally
            {
                Interlocked.Exchange(ref _running, 0);
            }
        }

        public static void RunOnce()
        {
            string appDataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "DotFloatChat");
            Directory.CreateDirectory(appDataDir);

            DateTime nowUtc = DateTime.UtcNow;
            int removedCount = 0;
            int errorCount = 0;
            long freedBytes = 0;
            bool cargoActive = IsBuildProcessRunning();

            // 1. Always clean stale generic temp leftovers (>24h)
            string tempDir = Path.GetTempPath();
            string[] tempPrefixes = { ".tmp", "rustc", "cargo-install" };
            foreach (string prefix in tempPrefixes)
            {
                CleanByPrefix(tempDir, prefix, 24.0, nowUtc, ref removedCount, ref errorCount, ref freedBytes);
            }

            // 2. Apply optional machine-local rules from cleanup_paths.txt
            string rulesPath = Path.Combine(appDataDir, "cleanup_paths.txt");
            if (File.Exists(rulesPath))
            {
                string[] lines;
                try { lines = File.ReadAllLines(rulesPath, Encoding.UTF8); }
                catch { lines = new string[0]; }

                foreach (string raw in lines)
                {
                    string line = raw == null ? "" : raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#")) continue;

                    string[] parts = line.Split('|');
                    if (parts.Length < 4) continue;

                    string kind = parts[0].Trim().ToLowerInvariant();
                    string dir = parts[1].Trim();
                    string prefix = parts[2].Trim();
                    double maxAgeHours;
                    if (!double.TryParse(parts[3].Trim(), out maxAgeHours) || maxAgeHours < 1.0) continue;

                    if (kind == "target" && cargoActive) continue;
                    if (kind == "glob" || kind == "target")
                    {
                        CleanByPrefix(dir, prefix, maxAgeHours, nowUtc, ref removedCount, ref errorCount, ref freedBytes);
                    }
                }
            }

            // 3. Log compact summary
            string freeSummary = GetDriveFreeSummary();
            string logLine = string.Format(
                "[{0:yyyy-MM-dd HH:mm:ss}] removed={1} errors={2} freedMB={3:F1} cargoActive={4} {5}{6}",
                DateTime.Now,
                removedCount,
                errorCount,
                freedBytes / (1024.0 * 1024.0),
                cargoActive ? "1" : "0",
                freeSummary,
                Environment.NewLine);

            AppendLog(Path.Combine(appDataDir, "cleanup.log"), logLine);
        }

        private static bool IsBuildProcessRunning()
        {
            try
            {
                if (Process.GetProcessesByName("cargo").Length > 0) return true;
                if (Process.GetProcessesByName("rustc").Length > 0) return true;
            }
            catch { }
            return false;
        }

        private static void CleanByPrefix(
            string baseDir,
            string prefix,
            double maxAgeHours,
            DateTime nowUtc,
            ref int removedCount,
            ref int errorCount,
            ref long freedBytes)
        {
            if (string.IsNullOrEmpty(baseDir) || string.IsNullOrEmpty(prefix)) return;
            if (!Directory.Exists(baseDir)) return;

            string[] entries;
            try
            {
                entries = Directory.GetFileSystemEntries(baseDir);
            }
            catch
            {
                return;
            }

            foreach (string entry in entries)
            {
                string name = Path.GetFileName(entry);
                if (string.IsNullOrEmpty(name)) continue;
                if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;

                try
                {
                    DateTime mtime = Directory.Exists(entry)
                        ? Directory.GetLastWriteTimeUtc(entry)
                        : File.GetLastWriteTimeUtc(entry);
                    if ((nowUtc - mtime).TotalHours < maxAgeHours) continue;

                    long sz = MeasureSizeSafe(entry);
                    if (Directory.Exists(entry))
                    {
                        Directory.Delete(entry, true);
                    }
                    else if (File.Exists(entry))
                    {
                        File.Delete(entry);
                    }
                    removedCount++;
                    freedBytes += sz;
                }
                catch
                {
                    errorCount++;
                }
            }
        }

        private static long MeasureSizeSafe(string path)
        {
            try
            {
                if (File.Exists(path)) return new FileInfo(path).Length;
                if (!Directory.Exists(path)) return 0;

                long total = 0;
                Stack<string> stack = new Stack<string>();
                stack.Push(path);
                int seen = 0;
                while (stack.Count > 0 && seen < 20000)
                {
                    string cur = stack.Pop();
                    string[] files;
                    try { files = Directory.GetFiles(cur); }
                    catch { continue; }
                    foreach (string f in files)
                    {
                        seen++;
                        try { total += new FileInfo(f).Length; }
                        catch { }
                    }
                    string[] dirs;
                    try { dirs = Directory.GetDirectories(cur); }
                    catch { continue; }
                    foreach (string d in dirs) stack.Push(d);
                }
                return total;
            }
            catch
            {
                return 0;
            }
        }

        private static string GetDriveFreeSummary()
        {
            StringBuilder sb = new StringBuilder();
            try
            {
                foreach (DriveInfo d in DriveInfo.GetDrives())
                {
                    if (!d.IsReady || d.DriveType != DriveType.Fixed) continue;
                    double freeGiB = d.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0);
                    if (sb.Length > 0) sb.Append(" ");
                    sb.AppendFormat("{0}={1:F1}GiB", d.Name.TrimEnd('\\'), freeGiB);
                }
            }
            catch { }
            return sb.ToString();
        }

        private static void AppendLog(string logPath, string line)
        {
            try
            {
                FileInfo fi = new FileInfo(logPath);
                if (fi.Exists && fi.Length > MaxLogBytes)
                {
                    string[] all = File.ReadAllLines(logPath, Encoding.UTF8);
                    int keep = Math.Min(all.Length, 200);
                    string[] tail = new string[keep];
                    Array.Copy(all, all.Length - keep, tail, 0, keep);
                    File.WriteAllLines(logPath, tail, new UTF8Encoding(false));
                }
                File.AppendAllText(logPath, line, new UTF8Encoding(false));
            }
            catch { }
        }
    }
}
