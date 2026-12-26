using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Windows.Forms;

namespace DotFloatChat
{
    internal static class Program
    {
        private const string MutexName = "Local\\DotFloatChat_SingleInstance_v1";
        private const string WakeUpMessageName = "DotFloatChat_WakeUp_v1";

        [STAThread]
        private static void Main(string[] args)
        {
            NativeMethods.TryEnableDpiAwareness();

            // Must initialize embedded WebView2 loader BEFORE any method referencing
            // ChatForm / WebView2 is JIT-compiled.
            EmbeddedRuntimeLoader.Initialize();

            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate(object sender, ThreadExceptionEventArgs e)
            {
                LogCrash(e.Exception);
            };
            AppDomain.CurrentDomain.UnhandledException += delegate(object sender, UnhandledExceptionEventArgs e)
            {
                LogCrash(e.ExceptionObject as Exception);
            };

            RunApp(args);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RunApp(string[] args)
        {
            uint wakeUpMsg = NativeMethods.RegisterWindowMessage(WakeUpMessageName);

            bool createdNew;
            using (Mutex mutex = new Mutex(true, MutexName, out createdNew))
            {
                if (!createdNew)
                {
                    // Another instance is already running -> wake it up
                    if (wakeUpMsg != 0)
                    {
                        NativeMethods.PostMessage(NativeMethods.HWND_BROADCAST, wakeUpMsg, IntPtr.Zero, IntPtr.Zero);
                    }
                    return;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                AppConfig config = AppConfig.Load();

                // Only start collapsed when explicitly requested (e.g., Windows boot auto-start)
                // so manually double-clicking the exe always opens the visible chat window.
                config.StartCollapsed = false;
                if (args != null)
                {
                    for (int i = 0; i < args.Length; i++)
                    {
                        if (string.Equals(args[i], "--collapsed", StringComparison.OrdinalIgnoreCase))
                        {
                            config.StartCollapsed = true;
                        }
                    }
                }

                try
                {
                    using (ChatForm mainForm = new ChatForm(config, wakeUpMsg))
                    {
                        Application.Run(mainForm);
                    }
                }
                catch (Exception ex)
                {
                    LogCrash(ex);
                }
            }
        }

        private static void LogCrash(Exception ex)
        {
            if (ex == null) return;
            try
            {
                Directory.CreateDirectory(AppConfig.DataDir);
                string logPath = Path.Combine(AppConfig.DataDir, "crash.log");
                File.AppendAllText(logPath, DateTime.Now.ToString("s") + Environment.NewLine + ex.ToString() + Environment.NewLine + Environment.NewLine);
            }
            catch { }
        }
    }
}
