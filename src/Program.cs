using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("Memory Bubble")]
[assembly: System.Reflection.AssemblyDescription("Desktop RAM bubble (native C# / .NET Framework 4.8)")]
[assembly: System.Reflection.AssemblyProduct("Memory Bubble")]
[assembly: System.Reflection.AssemblyVersion("1.0.0.0")]
[assembly: System.Reflection.AssemblyFileVersion("1.0.0.0")]

namespace MemoryBubble
{
    internal sealed class Options
    {
        public int IntervalSec = 1;
        public int Size = 78;
        public int IdleMs = 2600;
        public bool Trace = false;
        public bool NoElevate = false;
        public bool SelfTest = false;
        public bool FxOff = false;
        // True only when the matching switch was passed on the command line, so saved
        // settings stay effective for normal launches but automation can still override them.
        public bool IntervalSecSpecified = false;
        public bool FxOffSpecified = false;
        // Optional test/automation helpers. Defaults preserve the original behavior.
        public string MutexName = "Local\\MemBubbleNativeV5";
        public string LogDir = null;
        public string SettingsPath = null;
        public int StartY = 96;

        public static Options Parse(string[] args)
        {
            Options o = new Options();
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (string.Equals(a, "-IntervalSec", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    int v; if (int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) { o.IntervalSec = v; o.IntervalSecSpecified = true; }
                }
                else if (string.Equals(a, "-Size", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    int v; if (int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) o.Size = v;
                }
                else if (string.Equals(a, "-IdleMs", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    int v; if (int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) o.IdleMs = v;
                }
                else if (string.Equals(a, "-Trace", StringComparison.OrdinalIgnoreCase)) o.Trace = true;
                else if (string.Equals(a, "-NoElevate", StringComparison.OrdinalIgnoreCase)) o.NoElevate = true;
                else if (string.Equals(a, "-SelfTest", StringComparison.OrdinalIgnoreCase)) o.SelfTest = true;
                else if (string.Equals(a, "-FxOff", StringComparison.OrdinalIgnoreCase)) { o.FxOff = true; o.FxOffSpecified = true; }
                else if (string.Equals(a, "-MutexName", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) o.MutexName = args[++i];
                else if (string.Equals(a, "-LogDir", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) o.LogDir = args[++i];
                else if (string.Equals(a, "-SettingsPath", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) o.SettingsPath = args[++i];
                else if (string.Equals(a, "-StartY", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    int v; if (int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) o.StartY = v;
                }
            }
            if (o.IntervalSec < 1) o.IntervalSec = 1;
            if (o.Size < 20) o.Size = 20;
            if (o.IdleMs < 200) o.IdleMs = 200;
            return o;
        }
    }

    internal sealed class TraceLog
    {
        private readonly bool enabled;
        private readonly string path;
        private readonly object gate = new object();
        private readonly UTF8Encoding utf8NoBom = new UTF8Encoding(false);

        public TraceLog(Options opt)
        {
            this.enabled = opt.Trace;
            string dir = opt.LogDir;
            if (string.IsNullOrEmpty(dir)) dir = AppDomain.CurrentDomain.BaseDirectory;
            try { if (!Directory.Exists(dir)) Directory.CreateDirectory(dir); } catch { }
            this.path = Path.Combine(dir, "mem_bubble.log");
        }

        public string PathUsed { get { return path; } }

        public void Write(string message, bool force)
        {
            if (!enabled && !force) return;
            try
            {
                lock (gate)
                {
                    File.AppendAllText(path, DateTime.Now.ToString("HH:mm:ss") + " " + message + Environment.NewLine, utf8NoBom);
                }
            }
            catch { }
        }

        public void Write(string message) { Write(message, false); }
    }

    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            // Hidden elevated helper: handle exactly one task registration/deletion, write the
            // result file for the original resident bubble, then exit before auto-elevation,
            // mutex acquisition or any UI is created.
            string internalAction = null, internalToken = null;
            string taskOverride = null, legacyOverride = null;
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "-InternalStartupAction", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) internalAction = args[++i];
                else if (string.Equals(args[i], "-InternalStartupToken", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) internalToken = args[++i];
                else if (string.Equals(args[i], "-StartupTaskName", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) taskOverride = args[++i];
                else if (string.Equals(args[i], "-StartupLegacyName", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) legacyOverride = args[++i];
            }
            if (!StartupManager.Configure(taskOverride, legacyOverride)) return 2;
            if (internalAction != null || internalToken != null)
            {
                if (internalAction == null || internalToken == null) return 2;
                return StartupManager.RunInternalAction(internalAction, internalToken);
            }

            Options opt = Options.Parse(args);
            bool admin = IsElevated();
            if (!opt.NoElevate && !admin)
            {
                try
                {
                    string[] raw = Environment.GetCommandLineArgs();
                    List<string> forwarded = new List<string>();
                    for (int i = 1; i < raw.Length; i++) forwarded.Add(QuoteArg(raw[i]));
                    ProcessStartInfo psi = new ProcessStartInfo();
                    psi.FileName = Application.ExecutablePath;
                    psi.Arguments = string.Join(" ", forwarded.ToArray());
                    psi.WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory;
                    psi.UseShellExecute = true;
                    psi.Verb = "runas";
                    Process.Start(psi);
                    return 0;
                }
                catch
                {
                    // UAC declined or unavailable: continue as a limited (safe-only) instance, like the original script.
                    admin = false;
                }
            }

            TraceLog log = new TraceLog(opt);
            Mutex mutex = null;
            bool owned = false;
            try
            {
                try
                {
                    mutex = new Mutex(false, opt.MutexName);
                    try { owned = mutex.WaitOne(0, false); }
                    catch (AbandonedMutexException) { owned = true; }
                }
                catch (Exception ex)
                {
                    log.Write("ERROR mutex " + ex.Message, true);
                    owned = true; // do not refuse to start because of a naming problem
                }
                if (!owned) return 0;

                HudNative.Skin.DpiAware();
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e)
                {
                    log.Write("ERROR UI " + e.Exception.ToString(), true);
                };
                AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
                {
                    log.Write("ERROR domain " + Convert.ToString(e.ExceptionObject, CultureInfo.InvariantCulture), true);
                };

                Application.Run(new BubbleForm(opt, log, admin));
                return 0;
            }
            catch (Exception ex)
            {
                log.Write("ERROR " + ex.Message + " @ " + ex.StackTrace, true);
                return 1;
            }
            finally
            {
                if (mutex != null)
                {
                    if (owned) { try { mutex.ReleaseMutex(); } catch { } }
                    try { mutex.Dispose(); } catch { }
                }
            }
        }

        private static bool IsElevated()
        {
            try
            {
                using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                {
                    WindowsPrincipal p = new WindowsPrincipal(id);
                    return p.IsInRole(WindowsBuiltInRole.Administrator);
                }
            }
            catch { return false; }
        }

        private static string QuoteArg(string a)
        {
            if (a == null) a = "";
            if (a.Length > 0)
            {
                bool need = false;
                for (int i = 0; i < a.Length; i++)
                {
                    char c = a[i];
                    if (c == ' ' || c == '\t' || c == '"' || c == '\n' || c == '\v') { need = true; break; }
                }
                if (!need) return a;
            }
            StringBuilder sb = new StringBuilder();
            sb.Append('"');
            int bs = 0;
            for (int i = 0; i < a.Length; i++)
            {
                char c = a[i];
                if (c == '\\') bs++;
                else if (c == '"')
                {
                    sb.Append('\\', bs * 2 + 1);
                    sb.Append('"');
                    bs = 0;
                }
                else
                {
                    if (bs > 0) { sb.Append('\\', bs); bs = 0; }
                    sb.Append(c);
                }
            }
            if (bs > 0) sb.Append('\\', bs * 2);
            sb.Append('"');
            return sb.ToString();
        }
    }
}
