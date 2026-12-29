using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace DotFloatChat
{
    internal static class EmbeddedRuntimeLoader
    {
        private const string RuntimeVersionTag = "v1.0.2535-x64";

        private const string ResCoreDll = "Microsoft.Web.WebView2.Core.dll";
        private const string ResWinFormsDll = "Microsoft.Web.WebView2.WinForms.dll";
        private const string ResLoaderDll = "WebView2Loader.dll";

        private static string _runtimeDir;
        private static bool _initialized;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetDllDirectory(string lpPathName);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibrary(string lpFileName);

        public static void Initialize()
        {
            if (_initialized) return;
            _initialized = true;

            _runtimeDir = PrepareRuntimeDirectory();

            ExtractResourceIfNeeded(ResLoaderDll, Path.Combine(_runtimeDir, ResLoaderDll));
            ExtractResourceIfNeeded(ResCoreDll, Path.Combine(_runtimeDir, ResCoreDll));
            ExtractResourceIfNeeded(ResWinFormsDll, Path.Combine(_runtimeDir, ResWinFormsDll));

            try
            {
                SetDllDirectory(_runtimeDir);
            }
            catch { }

            try
            {
                string loaderPath = Path.Combine(_runtimeDir, ResLoaderDll);
                if (File.Exists(loaderPath))
                {
                    LoadLibrary(loaderPath);
                }
            }
            catch { }

            AppDomain.CurrentDomain.AssemblyResolve += OnAssemblyResolve;
        }

        private static string PrepareRuntimeDirectory()
        {
#if DOT_ISOLATED_TEST
            return CenterTests.Data;
#else
            string[] candidates = new string[]
            {
                Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "DotFloatChat",
                    "runtime",
                    RuntimeVersionTag),
                Path.Combine(
                    Path.GetTempPath(),
                    "DotFloatChat",
                    "runtime",
                    RuntimeVersionTag)
            };

            for (int i = 0; i < candidates.Length; i++)
            {
                try
                {
                    Directory.CreateDirectory(candidates[i]);
                    return candidates[i];
                }
                catch { }
            }

            return AppDomain.CurrentDomain.BaseDirectory;
#endif
        }

        private static void ExtractResourceIfNeeded(string resourceName, string targetPath)
        {
            Assembly self = Assembly.GetExecutingAssembly();
            using (Stream stream = self.GetManifestResourceStream(resourceName))
            {
                if (stream == null) return;

                try
                {
                    if (File.Exists(targetPath))
                    {
                        FileInfo fi = new FileInfo(targetPath);
                        if (fi.Length == stream.Length)
                        {
                            return;
                        }
                    }

                    string tempPath = targetPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    using (FileStream fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        stream.CopyTo(fs);
                    }

                    try
                    {
                        if (File.Exists(targetPath))
                        {
                            File.Delete(targetPath);
                        }
                        File.Move(tempPath, targetPath);
                    }
                    catch
                    {
                        // Another instance may already have loaded the exact DLL; clean temp file
                        try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                    }
                }
                catch
                {
                    // Fallback handled by AssemblyResolve memory load if needed
                }
            }
        }

        private static Assembly OnAssemblyResolve(object sender, ResolveEventArgs args)
        {
            string shortName = new AssemblyName(args.Name).Name;
            if (!string.Equals(shortName, "Microsoft.Web.WebView2.Core", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(shortName, "Microsoft.Web.WebView2.WinForms", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            string dllName = shortName + ".dll";

            // 1. Prefer loading from extracted runtime folder so Assembly.Location is valid
            if (!string.IsNullOrEmpty(_runtimeDir))
            {
                string diskPath = Path.Combine(_runtimeDir, dllName);
                if (File.Exists(diskPath))
                {
                    try
                    {
                        return Assembly.LoadFrom(diskPath);
                    }
                    catch { }
                }
            }

            // 2. Fallback: load directly from embedded resource bytes
            Assembly self = Assembly.GetExecutingAssembly();
            using (Stream stream = self.GetManifestResourceStream(dllName))
            {
                if (stream == null) return null;
                byte[] buffer = new byte[stream.Length];
                int offset = 0;
                while (offset < buffer.Length)
                {
                    int read = stream.Read(buffer, offset, buffer.Length - offset);
                    if (read <= 0) break;
                    offset += read;
                }
                return Assembly.Load(buffer);
            }
        }
    }
}
