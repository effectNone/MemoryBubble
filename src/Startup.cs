using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Windows.Forms;
using System.Xml;
using Microsoft.Win32;

namespace MemoryBubble
{
    // One approval is passed from the limited UI process to a short-lived elevated copy.
    // The token only names a result file inside the current user's LocalAppData folder.
    internal sealed class StartupChange
    {
        public bool Enable;
        public string Token;
        public string ResultPath;
    }

    // Per-user logon integration using Windows Task Scheduler:
    //  - Task "\MemoryBubble" runs Application.ExecutablePath at logon of the current SID only.
    //  - Principal: InteractiveToken + HighestAvailable (no stored password, no UAC at logon).
    //  - Registering/deleting the task needs administrator rights. The resident UI launches a
    //    hidden internal copy of itself with Verb=runas solely for that write, then exits it.
    //  - The old HKCU Run entry is recognized only for migration and removed after a successful write.
    internal static class StartupManager
    {
        public const string DefaultTaskName = "MemoryBubble";
        private static string taskName = DefaultTaskName;
        private static string legacyName = DefaultTaskName;
        private const string TaskNamespace = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ApprovedKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        private const string InternalActionArg = "-InternalStartupAction";
        private const string InternalTokenArg = "-InternalStartupToken";

        private static string TaskFullName { get { return @"\" + taskName; } }
        private static string TaskUri { get { return @"\" + taskName; } }
        private static string LegacyValueName { get { return legacyName; } }

        // Automation may isolate the task and HKCU value under MemoryBubbleVerify_* names so
        // tests never touch a real user's MemoryBubble logon task or Run entry.
        public static bool Configure(string taskNameOverride, string legacyNameOverride)
        {
            string task = string.IsNullOrEmpty(taskNameOverride) ? DefaultTaskName : taskNameOverride;
            string legacy = string.IsNullOrEmpty(legacyNameOverride) ? DefaultTaskName : legacyNameOverride;
            string pattern = "^MemoryBubble(Verify)?_[A-Za-z0-9_]{1,48}$";
            if (task != DefaultTaskName || legacy != DefaultTaskName)
            {
                if (!System.Text.RegularExpressions.Regex.IsMatch(task, pattern, System.Text.RegularExpressions.RegexOptions.CultureInvariant)) return false;
                if (!System.Text.RegularExpressions.Regex.IsMatch(legacy, pattern, System.Text.RegularExpressions.RegexOptions.CultureInvariant)) return false;
            }
            taskName = task;
            legacyName = legacy;
            return true;
        }

        public static string GetTaskName() { return taskName; }
        public static string GetLegacyName() { return legacyName; }

        // ---- process / identity helpers -------------------------------------------------

        public static bool IsProcessElevated()
        {
            try
            {
                using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                {
                    return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
                }
            }
            catch { return false; }
        }

        private static string CurrentSid()
        {
            using (WindowsIdentity id = WindowsIdentity.GetCurrent())
            {
                if (id.User == null) throw new InvalidOperationException("无法确定当前用户 SID");
                return id.User.Value;
            }
        }

        // Task Scheduler stores the principal with its SID, but exports a LogonTrigger's UserId
        // as the account name (DOMAIN\User). Both identify the same current, non-group user.
        private static bool IsCurrentUserIdentity(string value)
        {
            string id = (value ?? "").Trim();
            if (id.Length == 0 || id.StartsWith("@", StringComparison.Ordinal)) return false;
            if (string.Equals(id, CurrentSid(), StringComparison.OrdinalIgnoreCase)) return true;
            using (WindowsIdentity current = WindowsIdentity.GetCurrent())
            {
                string name = current.Name ?? "";
                if (name.Length == 0) return false;
                return string.Equals(id, name, StringComparison.OrdinalIgnoreCase);
            }
        }

        private static string QuotePath(string path)
        {
            return "\"" + path + "\"";
        }

        // ---- public state used by the menu ----------------------------------------------

        // On means either our fully validated highest-privilege task is active, or the old
        // -NoElevate per-user Run entry still exists (so the existing choice is not lost on upgrade).
        public static bool IsEnabled()
        {
            try
            {
                if (IsTaskActive()) return true;
            }
            catch { }
            try { return IsLegacyActive(); }
            catch { return false; }
        }

        public static bool IsTaskActive()
        {
            try
            {
                string xml;
                bool enabled;
                if (!TryReadTask(out xml, out enabled) || !enabled) return false;
                string reason;
                return ValidateTaskXml(xml, out reason);
            }
            catch { return false; }
        }

        // ---- legacy HKCU Run entry (read / cleanup only) --------------------------------

        private static string LegacyExpectedCommand
        {
            get { return QuotePath(Path.GetFullPath(Application.ExecutablePath)) + " -NoElevate"; }
        }

        private static bool IsLegacyActive()
        {
            string value;
            if (!TryReadLegacyRun(out value)) return false;
            if (!string.Equals((value ?? "").Trim(), LegacyExpectedCommand, StringComparison.OrdinalIgnoreCase)) return false;
            return !IsLegacyDisabledByWindows();
        }

        private static bool TryReadLegacyRun(out string value)
        {
            value = null;
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false))
                {
                    if (key == null) return false;
                    object raw = key.GetValue(LegacyValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                    if (raw == null) return false;
                    value = raw as string;
                    return value != null;
                }
            }
            catch { return false; }
        }

        private static bool IsLegacyDisabledByWindows()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(ApprovedKeyPath, false))
                {
                    if (key == null) return false;
                    byte[] data = key.GetValue(LegacyValueName) as byte[];
                    return data != null && data.Length > 0 && (data[0] & 1) != 0;
                }
            }
            catch { return false; }
        }

        private static bool LegacyValuesExist()
        {
            string value;
            if (TryReadLegacyRun(out value)) return true;
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(ApprovedKeyPath, false))
                {
                    if (key == null) return false;
                    foreach (string name in key.GetValueNames())
                    {
                        if (string.Equals(name, LegacyValueName, StringComparison.OrdinalIgnoreCase)) return true;
                    }
                    return false;
                }
            }
            catch { return true; }
        }

        private static bool RemoveLegacyEntries(out string error)
        {
            error = null;
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
                {
                    if (key != null) key.DeleteValue(LegacyValueName, false);
                }
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(ApprovedKeyPath, true))
                {
                    if (key != null) key.DeleteValue(LegacyValueName, false);
                }
            }
            catch (Exception ex)
            {
                error = "无法清理旧的 HKCU Run 自启项：" + ex.Message;
                return false;
            }
            if (LegacyValuesExist())
            {
                error = "旧的 HKCU Run 自启项未能彻底清理";
                return false;
            }
            return true;
        }

        // ---- task read / XML validation ------------------------------------------------

        // Schedule.Service is readable by a standard user. Missing tasks surface as
        // FileNotFoundException from GetTask; all other failures are returned as errors.
        private static bool TryReadTask(out string xml, out bool enabled)
        {
            xml = null;
            enabled = false;
            object svc = null, folder = null, task = null;
            try
            {
                Type t = Type.GetTypeFromProgID("Schedule.Service");
                if (t == null) throw new InvalidOperationException("任务计划程序 COM 服务不可用");
                svc = Activator.CreateInstance(t);
                dynamic service = svc;
                service.Connect();
                folder = service.GetFolder("\\");
                dynamic root = folder;
                try { task = root.GetTask(TaskFullName); }
                catch (FileNotFoundException) { return false; }
                dynamic td = task;
                xml = (string)td.Xml;
                enabled = (bool)td.Enabled;
                return true;
            }
            catch (Exception ex)
            {
                // A missing task can also arrive wrapped in a TargetInvocationException by a custom COM proxy.
                Exception inner = ex;
                while (inner is System.Reflection.TargetInvocationException && inner.InnerException != null) inner = inner.InnerException;
                if (inner is FileNotFoundException) return false;
                throw;
            }
            finally
            {
                ReleaseCom(task);
                ReleaseCom(folder);
                ReleaseCom(svc);
            }
        }

        private static void ReleaseCom(object o)
        {
            try { if (o != null && Marshal.IsComObject(o)) Marshal.FinalReleaseComObject(o); } catch { }
        }

        private static string ChildText(XmlElement parent, string localName)
        {
            foreach (XmlNode n in parent.ChildNodes)
            {
                if (n.NodeType == XmlNodeType.Element && n.LocalName == localName) return n.InnerText ?? "";
            }
            return "";
        }

        private static bool IsTrueOrAbsent(string text, out bool value)
        {
            string s = (text ?? "").Trim();
            value = true;
            if (s.Length == 0) return true;
            if (string.Equals(s, "true", StringComparison.OrdinalIgnoreCase) || s == "1") { value = true; return true; }
            if (string.Equals(s, "false", StringComparison.OrdinalIgnoreCase) || s == "0") { value = false; return true; }
            return false;
        }

        // Validate the effective definition, not just the task name: a disabled, limited-token,
        // old-path, or -NoElevate task must never be presented as the new admin logon feature.
        private static bool ValidateTaskXml(string xml, out string reason)
        {
            reason = null;
            try
            {
                if (string.IsNullOrEmpty(xml)) { reason = "任务定义 XML 为空"; return false; }
                XmlDocument doc = new XmlDocument();
                doc.XmlResolver = null;
                doc.LoadXml(xml);
                XmlElement task = doc.DocumentElement;
                if (task == null || task.LocalName != "Task" || task.NamespaceURI != TaskNamespace)
                { reason = "任务定义根节点不正确"; return false; }
                foreach (XmlNode n in task.ChildNodes)
                {
                    if (n.NodeType == XmlNodeType.EntityReference) { reason = "任务定义不允许实体引用"; return false; }
                }
                XmlNamespaceManager ns = new XmlNamespaceManager(doc.NameTable);
                ns.AddNamespace("t", TaskNamespace);

                string expectedSid = CurrentSid();
                string expectedExe = Path.GetFullPath(Application.ExecutablePath);
                string expectedDir = Path.GetDirectoryName(expectedExe);

                XmlNodeList principals = doc.SelectNodes("/t:Task/t:Principals/t:Principal", ns);
                if (principals == null || principals.Count != 1) { reason = "需要且只需要一个运行主体"; return false; }
                XmlElement principal = (XmlElement)principals[0];
                string principalId = principal.GetAttribute("id");
                if (string.IsNullOrEmpty(principalId)) { reason = "缺少运行主体 id"; return false; }
                if (!string.Equals(ChildText(principal, "UserId").Trim(), expectedSid, StringComparison.OrdinalIgnoreCase))
                { reason = "运行主体不是当前用户"; return false; }
                if (!string.Equals(ChildText(principal, "LogonType").Trim(), "InteractiveToken", StringComparison.OrdinalIgnoreCase))
                { reason = "运行主体必须使用当前用户的交互令牌（不存密码）"; return false; }
                if (!string.Equals(ChildText(principal, "RunLevel").Trim(), "HighestAvailable", StringComparison.OrdinalIgnoreCase))
                { reason = "运行主体未设置为最高权限"; return false; }
                if (!string.IsNullOrEmpty(ChildText(principal, "GroupId").Trim()))
                { reason = "运行主体不能是组"; return false; }

                XmlNodeList triggers = doc.SelectNodes("/t:Task/t:Triggers/*", ns);
                if (triggers == null || triggers.Count != 1 || triggers[0].LocalName != "LogonTrigger")
                { reason = "需要且只需要一个登录触发器"; return false; }
                XmlElement trigger = (XmlElement)triggers[0];
                bool trigOn;
                if (!IsTrueOrAbsent(ChildText(trigger, "Enabled"), out trigOn) || !trigOn)
                { reason = "登录触发器未启用"; return false; }
                if (!string.IsNullOrEmpty(ChildText(trigger, "GroupId").Trim()))
                { reason = "登录触发器不能是用户组"; return false; }
                if (!IsCurrentUserIdentity(ChildText(trigger, "UserId")))
                { reason = "登录触发器不属于当前用户"; return false; }

                XmlNodeList actionsParents = doc.SelectNodes("/t:Task/t:Actions", ns);
                if (actionsParents == null || actionsParents.Count != 1) { reason = "缺少任务操作"; return false; }
                XmlElement actionsElement = (XmlElement)actionsParents[0];
                if (!string.Equals(actionsElement.GetAttribute("Context"), principalId, StringComparison.OrdinalIgnoreCase))
                { reason = "任务操作主体与登录主体不一致"; return false; }
                XmlNodeList actions = actionsElement.SelectNodes("t:Exec", ns);
                if (actions == null || actions.Count != 1 || actionsElement.ChildNodes.Count != 1)
                { reason = "需要且只需要一个可执行操作"; return false; }
                XmlElement exec = (XmlElement)actions[0];
                string command = ChildText(exec, "Command").Trim();
                if (command.Length >= 2 && command[0] == '"' && command[command.Length - 1] == '"')
                    command = command.Substring(1, command.Length - 2);
                if (!string.Equals(command.Trim(), expectedExe, StringComparison.OrdinalIgnoreCase))
                { reason = "任务指向的程序不是当前 exe"; return false; }
                string args = ChildText(exec, "Arguments").Trim();
                if (args.Length != 0)
                { reason = "任务带有启动参数（例如 -NoElevate）；应为空以便直接以管理员启动"; return false; }
                string workDir = ChildText(exec, "WorkingDirectory").Trim().Trim('"');
                try { workDir = Path.GetFullPath(workDir); } catch { reason = "任务工作目录无效"; return false; }
                if (!string.Equals(workDir.TrimEnd('\\'), expectedDir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                { reason = "任务工作目录与 exe 所在目录不一致"; return false; }

                XmlElement settings = doc.SelectSingleNode("/t:Task/t:Settings", ns) as XmlElement;
                if (settings != null)
                {
                    bool settingsOn;
                    if (!IsTrueOrAbsent(ChildText(settings, "Enabled"), out settingsOn) || !settingsOn)
                    { reason = "任务设置已禁用"; return false; }
                }
                return true;
            }
            catch (Exception ex)
            {
                reason = "任务定义无法解析：" + ex.Message;
                return false;
            }
        }

        private static string BuildTaskXml()
        {
            string sid = CurrentSid();
            string exe = Path.GetFullPath(Application.ExecutablePath);
            string dir = Path.GetDirectoryName(exe);
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-16\"?>");
            sb.AppendLine("<Task version=\"1.3\" xmlns=\"" + TaskNamespace + "\">");
            sb.AppendLine("  <RegistrationInfo>");
            sb.AppendLine("    <Description>Memory Bubble: start at logon for the current user with highest available privileges (no stored password).</Description>");
            sb.AppendLine("    <URI>" + TaskUri + "</URI>");
            sb.AppendLine("  </RegistrationInfo>");
            sb.AppendLine("  <Principals>");
            sb.AppendLine("    <Principal id=\"Author\">");
            sb.AppendLine("      <UserId>" + EscapeXml(sid) + "</UserId>");
            sb.AppendLine("      <LogonType>InteractiveToken</LogonType>");
            sb.AppendLine("      <RunLevel>HighestAvailable</RunLevel>");
            sb.AppendLine("    </Principal>");
            sb.AppendLine("  </Principals>");
            sb.AppendLine("  <Settings>");
            sb.AppendLine("    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>");
            sb.AppendLine("    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>");
            sb.AppendLine("    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>");
            sb.AppendLine("    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>");
            sb.AppendLine("    <IdleSettings>");
            sb.AppendLine("      <Duration>PT10M</Duration>");
            sb.AppendLine("      <WaitTimeout>PT1H</WaitTimeout>");
            sb.AppendLine("      <StopOnIdleEnd>true</StopOnIdleEnd>");
            sb.AppendLine("      <RestartOnIdle>false</RestartOnIdle>");
            sb.AppendLine("    </IdleSettings>");
            sb.AppendLine("    <UseUnifiedSchedulingEngine>true</UseUnifiedSchedulingEngine>");
            sb.AppendLine("  </Settings>");
            sb.AppendLine("  <Triggers>");
            sb.AppendLine("    <LogonTrigger>");
            sb.AppendLine("      <Enabled>true</Enabled>");
            sb.AppendLine("      <UserId>" + EscapeXml(sid) + "</UserId>");
            sb.AppendLine("    </LogonTrigger>");
            sb.AppendLine("  </Triggers>");
            sb.AppendLine("  <Actions Context=\"Author\">");
            sb.AppendLine("    <Exec>");
            sb.AppendLine("      <Command>" + EscapeXml(exe) + "</Command>");
            sb.AppendLine("      <WorkingDirectory>" + EscapeXml(dir) + "</WorkingDirectory>");
            sb.AppendLine("    </Exec>");
            sb.AppendLine("  </Actions>");
            sb.AppendLine("</Task>");
            return sb.ToString();
        }

        private static string EscapeXml(string s)
        {
            if (s == null) return "";
            return s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
        }

        // ---- elevation write operations ------------------------------------------------

        private static string SchtasksPath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "schtasks.exe"); }
        }

        private static int RunHiddenTool(string exe, string arguments, out string output)
        {
            output = "";
            ProcessStartInfo psi = new ProcessStartInfo(exe, arguments);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.WindowStyle = ProcessWindowStyle.Hidden;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            using (Process p = Process.Start(psi))
            {
                System.Threading.Tasks.Task<string> stdoutTask = p.StandardOutput.ReadToEndAsync();
                System.Threading.Tasks.Task<string> stderrTask = p.StandardError.ReadToEndAsync();
                p.WaitForExit(30000);
                if (!p.HasExited) { try { p.Kill(); } catch { } output = "timeout"; return -1; }
                string stdout = stdoutTask.Result;
                string stderr = stderrTask.Result;
                output = (stdout + " " + stderr).Trim();
                return p.ExitCode;
            }
        }

        private static bool DeleteTaskOnly(out string error)
        {
            error = null;
            string xml;
            bool enabled;
            try
            {
                if (!TryReadTask(out xml, out enabled)) return true;
            }
            catch (Exception ex)
            {
                error = "无法读取现有计划任务：" + ex.Message;
                return false;
            }
            string output;
            int code;
            try { code = RunHiddenTool(SchtasksPath, "/Delete /TN " + QuotePath(TaskFullName) + " /F", out output); }
            catch (Exception ex) { error = "无法调用任务计划程序：" + ex.Message; return false; }
            if (code != 0) { error = "删除计划任务失败（schtasks 退出码 " + code + "）"; return false; }
            try
            {
                if (TryReadTask(out xml, out enabled)) { error = "计划任务删除后仍可读取"; return false; }
            }
            catch (Exception ex) { error = "无法确认计划任务已删除：" + ex.Message; return false; }
            return true;
        }

        private static bool EnableTask(out string error)
        {
            error = null;
            // An explicit enable replaces a disabled or damaged definition with this validated one.
            // Until then such a task is reported as off by IsTaskActive (IsEnabled never calls this).
            string xmlPath = Path.Combine(Path.GetTempPath(), "MemoryBubble-task-" + Guid.NewGuid().ToString("N") + ".xml");
            string output;
            int code;
            try
            {
                File.WriteAllText(xmlPath, BuildTaskXml(), Encoding.Unicode);
                code = RunHiddenTool(SchtasksPath, "/Create /TN " + QuotePath(TaskFullName) + " /XML " + QuotePath(xmlPath) + " /F", out output);
            }
            catch (Exception ex) { error = "无法登记计划任务：" + ex.Message; return false; }
            finally { try { if (File.Exists(xmlPath)) File.Delete(xmlPath); } catch { } }
            if (code != 0) { error = "登记计划任务失败（schtasks 退出码 " + code + "）"; return false; }

            string xml, reason;
            bool enabled;
            try
            {
                if (!TryReadTask(out xml, out enabled)) { error = "任务登记后未能读回"; TryDeleteTaskOnlyQuiet(); return false; }
            }
            catch (Exception ex)
            {
                error = "任务登记后无法读取验证：" + ex.Message;
                TryDeleteTaskOnlyQuiet();
                return false;
            }
            if (!enabled)
            {
                error = "任务登记后处于禁用状态";
                TryDeleteTaskOnlyQuiet();
                return false;
            }
            if (!ValidateTaskXml(xml, out reason))
            {
                error = "任务登记后校验失败：" + (reason ?? "未知原因");
                TryDeleteTaskOnlyQuiet();
                return false;
            }

            // Both launchers must never survive together; otherwise the limited Run copy could
            // win the single-instance mutex and make the highest-privilege task exit early.
            string cleanupErr;
            if (!RemoveLegacyEntries(out cleanupErr))
            {
                TryDeleteTaskOnlyQuiet();
                error = cleanupErr;
                return false;
            }
            return true;
        }

        private static void TryDeleteTaskOnlyQuiet()
        {
            string ignored;
            try { DeleteTaskOnly(out ignored); } catch { }
        }

        // Called only by an already elevated UI copy or by the hidden elevated helper.
        public static bool ApplyDirect(bool enable, out string error)
        {
            error = null;
            if (!IsProcessElevated()) { error = "登记或删除计划任务需要管理员权限"; return false; }
            try
            {
                if (enable) return EnableTask(out error);
                if (!DeleteTaskOnly(out error)) return false;
                // The task is already gone. A legacy cleanup problem must not be reported as
                // a failed disable; the menu truthfully reads the remaining legacy entry as on.
                string cleanupErr;
                if (!RemoveLegacyEntries(out cleanupErr)) error = cleanupErr;
                return error == null;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        // ---- hidden elevated helper + result handoff ------------------------------------

        public static bool IsValidToken(string token)
        {
            if (string.IsNullOrEmpty(token) || token.Length != 32) return false;
            for (int i = 0; i < token.Length; i++)
            {
                char c = token[i];
                bool hex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f');
                if (!hex) return false;
            }
            return true;
        }

        private static string ResultPathFor(string token)
        {
            if (!IsValidToken(token)) return null;
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MemoryBubble");
            return Path.Combine(dir, "startup-" + token + ".result");
        }

        public static bool TryCreateChange(bool enable, out StartupChange change, out string error)
        {
            change = null;
            error = null;
            try
            {
                string token = Guid.NewGuid().ToString("N");
                string path = ResultPathFor(token);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                if (File.Exists(path)) File.Delete(path);
                StartupChange c = new StartupChange();
                c.Enable = enable;
                c.Token = token;
                c.ResultPath = path;
                change = c;
                return true;
            }
            catch (Exception ex)
            {
                error = "无法准备管理员操作：" + ex.Message;
                return false;
            }
        }

        public static bool LaunchElevation(StartupChange change, out Process helper, out bool canceled, out string error)
        {
            helper = null;
            canceled = false;
            error = null;
            if (change == null || !IsValidToken(change.Token)) { error = "内部授权请求无效"; return false; }
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = Path.GetFullPath(Application.ExecutablePath);
                psi.Arguments = InternalActionArg + " " + (change.Enable ? "enable" : "disable") + " " + InternalTokenArg + " " + change.Token;
                if (taskName != DefaultTaskName || legacyName != DefaultTaskName) psi.Arguments += " -StartupTaskName " + taskName + " -StartupLegacyName " + legacyName;
                psi.WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory;
                psi.UseShellExecute = true;
                psi.Verb = "runas";
                psi.WindowStyle = ProcessWindowStyle.Hidden;
                Process p = Process.Start(psi);
                if (p == null) { error = "未能启动管理员授权进程"; return false; }
                helper = p;
                return true;
            }
            catch (Win32Exception ex)
            {
                if (helper != null) { try { helper.Dispose(); } catch { } helper = null; }
                canceled = ex.NativeErrorCode == 1223;
                error = canceled ? "已取消管理员确认" : ("无法请求管理员权限：" + ex.Message);
                return false;
            }
            catch (Exception ex)
            {
                if (helper != null) { try { helper.Dispose(); } catch { } helper = null; }
                error = "无法请求管理员权限：" + ex.Message;
                return false;
            }
        }

        private static void WriteResult(StartupChange change, bool ok, bool enabled, string error)
        {
            if (change == null) return;
            string dir = Path.GetDirectoryName(change.ResultPath);
            Directory.CreateDirectory(dir);
            string tmp = change.ResultPath + ".tmp";
            string text = "ok=" + (ok ? "1" : "0") + "\n" +
                          "state=" + (enabled ? "on" : "off") + "\n" +
                          "err64=" + Convert.ToBase64String(Encoding.UTF8.GetBytes(error ?? "")) + "\n";
            File.WriteAllText(tmp, text, new UTF8Encoding(false));
            if (File.Exists(change.ResultPath)) File.Delete(change.ResultPath);
            File.Move(tmp, change.ResultPath);
        }

        // Returns true once a complete result is available. The result file is then removed.
        public static bool TryReadResult(StartupChange change, out bool ok, out bool enabled, out string error)
        {
            ok = false; enabled = false; error = null;
            if (change == null || !File.Exists(change.ResultPath)) return false;
            try
            {
                string[] lines = File.ReadAllLines(change.ResultPath, Encoding.UTF8);
                string err64 = "";
                bool sawOk = false, sawState = false;
                foreach (string line in lines)
                {
                    if (line.StartsWith("ok=")) { ok = line.Substring(3) == "1"; sawOk = true; }
                    else if (line.StartsWith("state=")) { enabled = line.Substring(6) == "on"; sawState = true; }
                    else if (line.StartsWith("err64=")) err64 = line.Substring(6);
                }
                if (!sawOk || !sawState) { error = "管理员操作返回的结果不完整"; }
                else if (err64.Length > 0) error = Encoding.UTF8.GetString(Convert.FromBase64String(err64));
                try { File.Delete(change.ResultPath); } catch { }
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            catch (Exception ex)
            {
                error = "无法读取管理员操作结果：" + ex.Message;
                try { File.Delete(change.ResultPath); } catch { }
                return true;
            }
        }

        public static void DiscardChange(StartupChange change)
        {
            if (change == null) return;
            try { if (File.Exists(change.ResultPath)) File.Delete(change.ResultPath); } catch { }
            try { if (File.Exists(change.ResultPath + ".tmp")) File.Delete(change.ResultPath + ".tmp"); } catch { }
        }

        // Entry point for the hidden elevated copy. It never creates a window or a second resident bubble.
        public static int RunInternalAction(string action, string token)
        {
            if (!IsValidToken(token)) return 2;
            bool enable;
            if (string.Equals(action, "enable", StringComparison.OrdinalIgnoreCase)) enable = true;
            else if (string.Equals(action, "disable", StringComparison.OrdinalIgnoreCase)) enable = false;
            else return 2;

            StartupChange change = new StartupChange();
            change.Enable = enable;
            change.Token = token;
            change.ResultPath = ResultPathFor(token);
            bool ok = false;
            string error = "";
            try
            {
                ok = ApplyDirect(enable, out error);
            }
            catch (Exception ex)
            {
                ok = false;
                error = ex.Message;
            }
            bool state = false;
            try { state = IsEnabled(); } catch { }
            bool resultWritten = false;
            for (int attempt = 0; attempt < 5 && !resultWritten; attempt++)
            {
                try { WriteResult(change, ok, state, error); resultWritten = true; }
                catch (IOException) { if (attempt < 4) System.Threading.Thread.Sleep(60); }
                catch (UnauthorizedAccessException) { if (attempt < 4) System.Threading.Thread.Sleep(60); }
                catch { break; }
            }
            return ok ? 0 : 1;
        }
    }
}
