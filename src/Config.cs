using System;
using System.IO;
using System.Web.Script.Serialization;
using Microsoft.Win32;
using System.Windows.Forms;

namespace DotFloatChat
{
    internal sealed class AppConfig
    {
        public string HomeUrl { get; set; }
        public string LastUrl { get; set; }
        public bool RememberLastUrl { get; set; }
        public bool AlwaysOnTop { get; set; }
        public double Opacity { get; set; }
        public double ZoomFactor { get; set; }
        public bool CompactCss { get; set; }
        public bool EdgeSnap { get; set; }
        public bool AutoEdgeHide { get; set; }
        public bool AutoHideHeader { get; set; }
        public bool DimWhenUnfocused { get; set; }
        public bool HideInFullscreen { get; set; }
        public bool UnreadPulse { get; set; }
        public bool FastTrackOnPushed { get; set; }
        public bool AutoContinueUntilPushed { get; set; }
        public bool StrictCompletionGate { get; set; }
        public int MaxAutoContinuePerTask { get; set; }
        public int ProgressHeartbeatSeconds { get; set; }
        public bool AutoPauseOnBlocked { get; set; }
        public bool AutoWrapUpOnContinueCap { get; set; }
        public bool PreventSleepWhileQueued { get; set; }
        public bool MirrorChatLog { get; set; }
        public string WorkflowProfile { get; set; } // "general" or "git"
        public string ProjectWorkDir { get; set; }
        public string ProjectBranch { get; set; }
        public string ProjectNotesPath { get; set; }
        public string ProjectOpenIssuesDir { get; set; }
        public string CustomTemplate { get; set; }
        public bool ShownFirstRunTip { get; set; }
        public bool OrbSmartPeek { get; set; }
        public string OrbStyle { get; set; } // "notch", "pill", or "orb"
        public bool StartCollapsed { get; set; }
        public int WindowX { get; set; }
        public int WindowY { get; set; }
        public int WindowW { get; set; }
        public int WindowH { get; set; }
        public int DotX { get; set; }
        public int DotY { get; set; }

        // Customizable global hotkeys
        public uint ToggleHotkeyMod { get; set; }
        public uint ToggleHotkeyKey { get; set; }
        public uint QuickSendHotkeyMod { get; set; }
        public uint QuickSendHotkeyKey { get; set; }

        public AppConfig()
        {
            HomeUrl = "https://chatgpt.com/dots";
            LastUrl = "";
            RememberLastUrl = true;
            AlwaysOnTop = true;
            Opacity = 0.94;
            ZoomFactor = 0.90;
            CompactCss = true;
            EdgeSnap = true;
            AutoEdgeHide = true;
            AutoHideHeader = true;
            DimWhenUnfocused = true;
            HideInFullscreen = true;
            UnreadPulse = true;
            FastTrackOnPushed = true;
            AutoContinueUntilPushed = true;
            StrictCompletionGate = true;
            MaxAutoContinuePerTask = 6;
            ProgressHeartbeatSeconds = 600;
            AutoPauseOnBlocked = true;
            AutoWrapUpOnContinueCap = true;
            PreventSleepWhileQueued = true;
            MirrorChatLog = true;
            WorkflowProfile = "general";
            ProjectWorkDir = "";
            ProjectBranch = "";
            ProjectNotesPath = "";
            ProjectOpenIssuesDir = "docs/open-issues";
            CustomTemplate = "";
            ShownFirstRunTip = false;
            OrbSmartPeek = true;
            OrbStyle = "notch";
            StartCollapsed = false;
            WindowX = -1;
            WindowY = -1;
            WindowW = 440;
            WindowH = 680;
            DotX = -1;
            DotY = -1;

            ToggleHotkeyMod = NativeMethods.MOD_ALT | NativeMethods.MOD_SHIFT;
            ToggleHotkeyKey = (uint)Keys.D;
            QuickSendHotkeyMod = NativeMethods.MOD_ALT | NativeMethods.MOD_SHIFT;
            QuickSendHotkeyKey = (uint)Keys.Q;
        }

        public static string DataDir
        {
            get
            {
#if DOT_ISOLATED_TEST
                return CenterTests.Data;
#else
                string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                return Path.Combine(appData, "DotFloatChat");
#endif
            }
        }

        public static string ConfigPath
        {
            get { return Path.Combine(DataDir, "config.json"); }
        }

        public static string WebViewDataDir
        {
            get { return Path.Combine(DataDir, "WebView2Data"); }
        }

        public static AppConfig Load()
        {
            AppConfig cfg = new AppConfig();
            try
            {
                if (File.Exists(ConfigPath))
                {
                    string json = File.ReadAllText(ConfigPath);
                    JavaScriptSerializer ser = new JavaScriptSerializer();
                    AppConfig loaded = ser.Deserialize<AppConfig>(json);
                    if (loaded != null)
                    {
                        cfg = loaded;
                    }
                }
            }
            catch
            {
                cfg = new AppConfig();
            }

            cfg.Sanitize();
            return cfg;
        }

        public void Sanitize()
        {
            if (string.IsNullOrWhiteSpace(HomeUrl))
            {
                HomeUrl = "https://chatgpt.com/dots";
            }
            if (Opacity < 0.35) Opacity = 0.35;
            if (Opacity > 1.0) Opacity = 1.0;
            if (ZoomFactor < 0.60) ZoomFactor = 0.60;
            if (ZoomFactor > 1.50) ZoomFactor = 1.50;
            if (WindowW < 280) WindowW = 440;
            if (WindowH < 320) WindowH = 680;
            if (MaxAutoContinuePerTask < 1) MaxAutoContinuePerTask = 6;
            if (MaxAutoContinuePerTask > 20) MaxAutoContinuePerTask = 20;
            if (ProgressHeartbeatSeconds <= 0) ProgressHeartbeatSeconds = 600;
            if (ProgressHeartbeatSeconds < 120) ProgressHeartbeatSeconds = 120;
            if (ProgressHeartbeatSeconds > 3600) ProgressHeartbeatSeconds = 3600;
            if (!string.Equals(WorkflowProfile, "git", StringComparison.OrdinalIgnoreCase))
            {
                WorkflowProfile = "general";
            }
            if (ProjectWorkDir == null) ProjectWorkDir = "";
            if (ProjectBranch == null) ProjectBranch = "";
            if (ProjectNotesPath == null) ProjectNotesPath = "";
            if (string.IsNullOrWhiteSpace(ProjectOpenIssuesDir)) ProjectOpenIssuesDir = "docs/open-issues";
            if (CustomTemplate == null) CustomTemplate = "";
            if (!string.Equals(OrbStyle, "orb", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(OrbStyle, "pill", StringComparison.OrdinalIgnoreCase))
            {
                OrbStyle = "notch";
            }
            if (ToggleHotkeyKey == 0)
            {
                ToggleHotkeyMod = NativeMethods.MOD_ALT | NativeMethods.MOD_SHIFT;
                ToggleHotkeyKey = (uint)Keys.D;
            }
            if (QuickSendHotkeyKey == 0)
            {
                QuickSendHotkeyMod = NativeMethods.MOD_ALT | NativeMethods.MOD_SHIFT;
                QuickSendHotkeyKey = (uint)Keys.Q;
            }
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(DataDir);
                JavaScriptSerializer ser = new JavaScriptSerializer();
                string json = ser.Serialize(this);
                File.WriteAllText(ConfigPath, json);
            }
            catch
            {
                // Ignore transient I/O errors during shutdown
            }
        }
    }

    internal static class StartupHelper
    {
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "DotFloatChat";

        public static bool IsEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false))
                {
                    if (key == null) return false;
                    object val = key.GetValue(ValueName);
                    return val != null && !string.IsNullOrWhiteSpace(val.ToString());
                }
            }
            catch
            {
                return false;
            }
        }

        public static void SetEnabled(bool enabled)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
                {
                    if (key == null) return;
                    if (enabled)
                    {
                        string exe = Application.ExecutablePath;
                        key.SetValue(ValueName, "\"" + exe + "\" --collapsed");
                    }
                    else
                    {
                        key.DeleteValue(ValueName, false);
                    }
                }
            }
            catch { }
        }
    }
}
