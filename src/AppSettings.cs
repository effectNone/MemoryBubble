using System;
using System.IO;
using System.Text;

namespace MemoryBubble
{
    // User-facing options that must survive a restart. The defaults below are also the
    // safety fallback whenever the file is missing, unreadable or holds an invalid value.
    // In particular, protection of foreground programs and games defaults to ON.
    internal sealed class UserSettings
    {
        public bool ProtectForegroundGames = true;
        public bool Aggressive = false;
        public int DisplayMode = 0;
        public bool ReleaseEffect = true;
        public bool TopMost = true;
        public bool AutoHide = true;
        public int RefreshIntervalSec = 1;
    }

    internal static class SettingsStore
    {
        public const string FileName = "settings.ini";
        private const string Header = "# Memory Bubble user settings. Delete this file to restore defaults.";

        public static string DefaultPath
        {
            get
            {
                string baseDir = null;
                try { baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData); }
                catch { }
                if (string.IsNullOrEmpty(baseDir))
                {
                    try { baseDir = Path.GetTempPath(); } catch { baseDir = "."; }
                }
                return Path.Combine(baseDir, "MemoryBubble", FileName);
            }
        }

        // Load a copy of the defaults and only replace values that parse cleanly. A read
        // failure returns a brand-new defaults object (protection on) rather than partial data.
        public static UserSettings Load(string path, TraceLog log)
        {
            UserSettings s = new UserSettings();
            if (string.IsNullOrEmpty(path)) return s;
            try
            {
                if (!File.Exists(path)) return s;
                string[] lines = File.ReadAllLines(path, Encoding.UTF8);
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = (lines[i] ?? "").Trim();
                    if (line.Length == 0 || line[0] == '#' || line[0] == ';') continue;
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = line.Substring(0, eq).Trim().ToLowerInvariant();
                    string val = line.Substring(eq + 1).Trim();
                    bool b;
                    int n;
                    switch (key)
                    {
                        case "protectforegroundgames":
                            if (TryBool(val, out b)) s.ProtectForegroundGames = b;
                            else WarnInvalid(log, key);
                            break;
                        case "aggressive":
                            if (TryBool(val, out b)) s.Aggressive = b;
                            else WarnInvalid(log, key);
                            break;
                        case "displaymode":
                            if (int.TryParse(val, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out n) && n >= 0 && n <= 2) s.DisplayMode = n;
                            else WarnInvalid(log, key);
                            break;
                        case "releaseeffect":
                            if (TryBool(val, out b)) s.ReleaseEffect = b;
                            else WarnInvalid(log, key);
                            break;
                        case "topmost":
                            if (TryBool(val, out b)) s.TopMost = b;
                            else WarnInvalid(log, key);
                            break;
                        case "autohide":
                            if (TryBool(val, out b)) s.AutoHide = b;
                            else WarnInvalid(log, key);
                            break;
                        case "refreshintervalsec":
                            if (int.TryParse(val, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out n) && (n == 1 || n == 2 || n == 5)) s.RefreshIntervalSec = n;
                            else WarnInvalid(log, key);
                            break;
                        default:
                            break; // unknown keys are ignored for forward compatibility
                    }
                }
                return s;
            }
            catch (Exception ex)
            {
                if (log != null) log.Write("settings load failed; using defaults: " + ex.Message, true);
                return new UserSettings();
            }
        }

        // Write to a sibling temp file first so a crash or full disk cannot truncate the
        // previous good settings. Returns false and logs on any failure.
        public static bool Save(string path, UserSettings s, TraceLog log)
        {
            string tmp = null;
            try
            {
                if (string.IsNullOrEmpty(path)) throw new InvalidOperationException("settings path is empty");
                if (s == null) s = new UserSettings();
                if (s.DisplayMode < 0 || s.DisplayMode > 2) s.DisplayMode = 0;
                if (!(s.RefreshIntervalSec == 1 || s.RefreshIntervalSec == 2 || s.RefreshIntervalSec == 5)) s.RefreshIntervalSec = 1;

                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                StringBuilder sb = new StringBuilder();
                sb.AppendLine(Header);
                sb.AppendLine("protectForegroundGames=" + (s.ProtectForegroundGames ? "1" : "0"));
                sb.AppendLine("aggressive=" + (s.Aggressive ? "1" : "0"));
                sb.AppendLine("displayMode=" + s.DisplayMode.ToString(System.Globalization.CultureInfo.InvariantCulture));
                sb.AppendLine("releaseEffect=" + (s.ReleaseEffect ? "1" : "0"));
                sb.AppendLine("topMost=" + (s.TopMost ? "1" : "0"));
                sb.AppendLine("autoHide=" + (s.AutoHide ? "1" : "0"));
                sb.AppendLine("refreshIntervalSec=" + s.RefreshIntervalSec.ToString(System.Globalization.CultureInfo.InvariantCulture));

                tmp = path + ".tmp";
                File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));

                if (File.Exists(path))
                {
                    bool replaced = false;
                    try { File.Replace(tmp, path, null); replaced = true; }
                    catch (IOException) { }
                    catch (PlatformNotSupportedException) { }
                    if (!replaced)
                    {
                        // Last resort for filesystems without ReplaceFile support.
                        File.Copy(tmp, path, true);
                        File.Delete(tmp);
                    }
                    tmp = null;
                }
                else
                {
                    File.Move(tmp, path);
                    tmp = null;
                }
                return true;
            }
            catch (Exception ex)
            {
                if (log != null) log.Write("settings save failed: " + ex.Message, true);
                try { if (tmp != null && File.Exists(tmp)) File.Delete(tmp); } catch { }
                return false;
            }
        }

        private static bool TryBool(string text, out bool value)
        {
            string s = (text ?? "").Trim();
            if (s == "1" || string.Equals(s, "true", StringComparison.OrdinalIgnoreCase) || string.Equals(s, "yes", StringComparison.OrdinalIgnoreCase) || string.Equals(s, "on", StringComparison.OrdinalIgnoreCase))
            { value = true; return true; }
            if (s == "0" || string.Equals(s, "false", StringComparison.OrdinalIgnoreCase) || string.Equals(s, "no", StringComparison.OrdinalIgnoreCase) || string.Equals(s, "off", StringComparison.OrdinalIgnoreCase))
            { value = false; return true; }
            value = false;
            return false;
        }

        private static void WarnInvalid(TraceLog log, string key)
        {
            if (log != null) log.Write("settings invalid value for " + key + "; using default", false);
        }
    }
}
