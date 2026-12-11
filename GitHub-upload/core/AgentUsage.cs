using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace VietDang.VTool
{
    internal enum AgentKind { Claude, Antigravity, Codex }

    internal sealed class UsageLimit
    {
        internal string Name;
        internal bool FiveHour;
        internal double Remaining; // 0..1
        internal DateTime? Reset;  // local time
        internal string ResetText; // what the tool said, when it is not a time we can read
    }

    internal sealed class UsageGroup
    {
        internal string Name, Note;
        internal readonly List<UsageLimit> Limits = new List<UsageLimit>();

        // What the group can still do now: its 5-hour limit, or nothing once any longer limit is used up.
        // A plan without a 5-hour limit goes by the one it has.
        internal double Remaining
        {
            get
            {
                double? fiveHour = null;
                double least = 1;
                foreach (UsageLimit limit in Limits)
                {
                    if (limit.FiveHour) fiveHour = Math.Min(fiveHour ?? 1, limit.Remaining);
                    least = Math.Min(least, limit.Remaining);
                }
                return least <= 0 ? 0 : fiveHour ?? least;
            }
        }
    }

    internal sealed class UsageReport
    {
        internal string Account, Plan;
        internal readonly DateTime Time = DateTime.Now;
        internal readonly List<UsageGroup> Groups = new List<UsageGroup>();

        // The tray number: the group with the least left.
        internal double Remaining { get { double least = 1; foreach (UsageGroup group in Groups) least = Math.Min(least, group.Remaining); return least; } }
    }

    internal enum UsageProblem { NotInstalled, TooOld, SignedOut, Failed }

    internal sealed class UsageException : Exception
    {
        internal readonly UsageProblem Problem;
        internal UsageException(UsageProblem problem, string message) : base(message) { Problem = problem; }
    }

    // Reads plan limits by running each tool's own command line ("claude", "agy" and "codex"), which signs in by itself:
    // V-TOOL never sees a token. Neither command asks a model anything, so nothing is used up.
    internal static class AgentUsage
    {
        private static readonly Version AgyWithUsage = new Version(1, 5, 22); // first with "agy usage"

        // Takes a few seconds; call off the UI thread.
        internal static UsageReport Read(AgentKind kind) { return kind == AgentKind.Claude ? ReadClaude() : kind == AgentKind.Codex ? ReadCodex() : ReadAntigravity(); }

        internal static string FindTool(AgentKind kind)
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (kind == AgentKind.Antigravity)
            {
                string agy = Path.Combine(home, @".gemini\bin\agy.exe");
                return File.Exists(agy) ? agy : OnPath("agy.exe");
            }
            if (kind == AgentKind.Codex) return OnPath("codex.exe") ?? OnPath("codex.cmd") ?? DesktopCodex();
            string claude = Path.Combine(home, @".local\bin\claude.exe");
            return File.Exists(claude) ? claude : OnPath("claude.exe") ?? OnPath("claude.cmd") ?? DesktopClaude();
        }

        private static string OnPath(string name)
        {
            foreach (string folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
            {
                try { string file = Path.Combine(folder.Trim().Trim('"'), name); if (folder.Trim() != "" && File.Exists(file)) return file; }
                catch (ArgumentException) { } // a broken PATH entry
            }
            return null;
        }

        // The Claude desktop app downloads Claude Code to ...\claude-code\<version>\[<build>\]claude.exe; newest version wins.
        private static string DesktopClaude()
        {
            var roots = new List<string> { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Claude\claude-code") };
            string store = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Claude-Data");
            string best = null;
            var bestVersion = new Version(0, 0);
            try
            {
                if (Directory.Exists(store)) foreach (string app in Directory.GetDirectories(store)) roots.Add(Path.Combine(app, "claude-code"));
                foreach (string root in roots)
                {
                    if (!Directory.Exists(root)) continue;
                    foreach (string folder in Directory.GetDirectories(root))
                    {
                        Version version;
                        if (!Version.TryParse(Path.GetFileName(folder), out version) || version <= bestVersion) continue;
                        string[] found = Directory.GetFiles(folder, "claude.exe", SearchOption.AllDirectories);
                        if (found.Length > 0) { best = found[0]; bestVersion = version; }
                    }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return best;
        }

        // The Codex desktop app keeps its command line in ...\OpenAI\Codex\bin\<build>\codex.exe; the latest one wins.
        private static string DesktopCodex()
        {
            string best = null;
            try
            {
                string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"OpenAI\Codex\bin");
                if (Directory.Exists(root))
                    foreach (string file in Directory.GetFiles(root, "codex.exe", SearchOption.AllDirectories))
                        if (best == null || File.GetLastWriteTimeUtc(file) > File.GetLastWriteTimeUtc(best)) best = file;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return best;
        }

        private static UsageReport ReadClaude()
        {
            string tool = FindTool(AgentKind.Claude);
            if (tool == null) throw new UsageException(UsageProblem.NotInstalled, "Máy chưa có Claude Code.");
            var status = Json(Run(tool, "auth status", 30));
            object signedIn;
            if (status == null || !status.TryGetValue("loggedIn", out signedIn) || !true.Equals(signedIn))
                throw new UsageException(UsageProblem.SignedOut, "Chưa đăng nhập Claude trên máy này.");
            var answer = Json(Run(tool, "-p \"/usage\" --output-format json --no-session-persistence --strict-mcp-config", 60));
            UsageReport report = ParseClaude(answer == null ? null : Str(answer, "result"));
            report.Account = Str(status, "email");
            report.Plan = Str(status, "subscriptionType");
            return report;
        }

        // Lines such as "Current session: 25% used · resets Dec 11, 12:19am (Asia/Ho_Chi_Minh)".
        // shortcut: this text is not a documented format, read a structured one if Claude Code ever offers it.
        internal static UsageReport ParseClaude(string text)
        {
            var report = new UsageReport();
            var group = new UsageGroup();
            foreach (Match line in Regex.Matches(text ?? "", @"^Current (session|week)([^:\r\n]*): (\d+(?:\.\d+)?)% used(?:[^\r\n]*?resets ([^(\r\n]+))?", RegexOptions.Multiline))
            {
                bool session = line.Groups[1].Value == "session";
                string which = line.Groups[2].Value.Trim().Trim('(', ')');
                string reset = line.Groups[4].Success ? line.Groups[4].Value.Trim() : null;
                DateTime? time = reset == null ? null : ParseReset(reset, DateTime.Now);
                group.Limits.Add(new UsageLimit
                {
                    Name = session ? "Phiên 5 giờ" : which == "all models" ? "Tuần · mọi model" : which == "" ? "Tuần" : "Tuần · " + which,
                    FiveHour = session,
                    Remaining = Clamp(1 - double.Parse(line.Groups[3].Value, CultureInfo.InvariantCulture) / 100),
                    Reset = time,
                    ResetText = time == null ? reset : null
                });
            }
            if (group.Limits.Count == 0) throw new UsageException(UsageProblem.Failed, "Claude Code không trả về hạn mức. Tài khoản dùng API key hoặc gói không có hạn mức thì không xem được.");
            report.Groups.Add(group);
            return report;
        }

        // "Dec 11, 12:19am", "Dec 17, 9am", "12:19am": no year, so the first such time that is not past.
        internal static DateTime? ParseReset(string text, DateTime now)
        {
            DateTime time;
            var english = CultureInfo.GetCultureInfo("en-US");
            if (DateTime.TryParseExact(text, new[] { "h:mmtt", "htt" }, english, DateTimeStyles.None, out time))
            {
                time = now.Date + time.TimeOfDay;
                return time < now.AddMinutes(-5) ? time.AddDays(1) : time;
            }
            foreach (int year in new[] { now.Year, now.Year + 1 }) // with the year, so Feb 29 reads in a leap year
                if (DateTime.TryParseExact(year + " " + text, new[] { "yyyy MMM d, h:mmtt", "yyyy MMM d, htt", "yyyy MMM d" }, english, DateTimeStyles.None, out time) && time > now.AddDays(-2)) return time;
            return null;
        }

        private static UsageReport ReadAntigravity()
        {
            string tool = FindTool(AgentKind.Antigravity);
            if (tool == null) throw new UsageException(UsageProblem.NotInstalled, "Máy chưa có agy (Antigravity bản dòng lệnh).");
            Version version;
            string text = Run(tool, "--version", 20).Trim();
            if (!Version.TryParse(text, out version)) throw new UsageException(UsageProblem.Failed, "Không đọc được phiên bản agy.");
            // An older agy would take "usage" for something else, so it is never sent.
            if (version < AgyWithUsage) throw new UsageException(UsageProblem.TooOld, "agy đang là bản " + text + ", cần " + AgyWithUsage + " trở lên.");
            // The answer does not name the account, the tool's log does. A log file of our own also keeps its folder from
            // filling up with one more log every few minutes.
            string log = Path.Combine(Path.GetTempPath(), "vtool-agy-" + Guid.NewGuid().ToString("N") + ".log");
            try
            {
                UsageReport report = ParseAntigravity(Run(tool, "--log-file \"" + log + "\" usage --json", 60));
                try { if (File.Exists(log)) report.Account = AccountIn(File.ReadAllText(log)); } catch (IOException) { }
                return report;
            }
            finally { try { File.Delete(log); } catch (Exception) { } }
        }

        internal static string AccountIn(string log)
        {
            Match account = Regex.Match(log, @"authenticated successfully as (\S+@\S+)");
            return account.Success ? account.Groups[1].Value : null;
        }

        // Codex answers over its app-server protocol: JSON lines in and out, one reply per id.
        private static UsageReport ReadCodex()
        {
            string tool = FindTool(AgentKind.Codex);
            if (tool == null) throw new UsageException(UsageProblem.NotInstalled, "Máy chưa có Codex.");
            using (Process process = StartTool(tool, "app-server"))
            using (new System.Threading.Timer(_ => StopTool(process), null, 45000, System.Threading.Timeout.Infinite)) // a reply that never comes
            {
                process.StandardError.ReadToEndAsync();
                try
                {
                    Send(process, ""); // .NET may open the stream with a byte-order mark; it goes on a line of its own
                    Ask(process, 1, "initialize", "{\"clientInfo\":{\"name\":\"v-tool\",\"title\":\"V-TOOL\",\"version\":\"1\"}}");
                    Send(process, "{\"method\":\"initialized\"}");
                    return ParseCodex(Ask(process, 2, "account/read", "{}"), Ask(process, 3, "account/rateLimits/read", "null"));
                }
                catch (IOException) { throw new UsageException(UsageProblem.Failed, "Codex dừng giữa chừng."); }
                finally
                {
                    try { process.StandardInput.Close(); } catch (IOException) { } // it ends when its input does
                    if (!process.WaitForExit(3000)) StopTool(process);
                }
            }
        }

        private static void Send(Process process, string line)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(line + "\n");
            process.StandardInput.BaseStream.Write(bytes, 0, bytes.Length);
            process.StandardInput.BaseStream.Flush();
        }

        private static string Ask(Process process, int id, string method, string parameters)
        {
            Send(process, "{\"id\":" + id + ",\"method\":\"" + method + "\",\"params\":" + parameters + "}");
            string line;
            while ((line = process.StandardOutput.ReadLine()) != null) // notifications come in between
            {
                var reply = Json(line);
                if (reply != null && id.Equals(Get(reply, "id"))) return line;
            }
            throw new UsageException(UsageProblem.Failed, "Codex không trả lời.");
        }

        internal static UsageReport ParseCodex(string accountReply, string limitsReply)
        {
            var account = Child(Child(Json(accountReply), "result"), "account");
            if (account == null) throw new UsageException(UsageProblem.SignedOut, "Chưa đăng nhập Codex. Hãy mở app Codex và đăng nhập.");
            string email = Str(account, "email");
            var limits = Json(limitsReply);
            var error = Child(limits, "error");
            if (error != null)
            {
                string said = Str(error, "message") ?? "";
                throw new UsageException(UsageProblem.Failed, said.Contains("deactivated_workspace")
                    ? "Workspace " + Str(account, "workspaceName") + " của " + email + " đã bị ngừng hoạt động. Hãy đổi sang workspace hoặc tài khoản khác trong app Codex."
                    : "Codex không đọc được hạn mức: " + Short(said));
            }
            var report = new UsageReport { Account = email, Plan = Str(account, "planType") };
            var group = new UsageGroup();
            var snapshot = Child(Child(limits, "result"), "rateLimits");
            foreach (string key in new[] { "primary", "secondary" })
            {
                var window = Child(snapshot, key);
                if (window == null) continue;
                object minutes = Get(window, "windowDurationMins"), reset = Get(window, "resetsAt");
                long length = minutes == null ? 0 : Convert.ToInt64(minutes);
                group.Limits.Add(new UsageLimit
                {
                    Name = length == 300 ? "Hạn mức 5 giờ" : length == 10080 ? "Hạn mức tuần" : length == 0 ? "Hạn mức" : length % 1440 == 0 ? "Hạn mức " + length / 1440 + " ngày" : "Hạn mức " + length / 60 + " giờ",
                    FiveHour = length == 300,
                    Remaining = Clamp(1 - Convert.ToDouble(Get(window, "usedPercent"), CultureInfo.InvariantCulture) / 100),
                    Reset = reset == null ? (DateTime?)null : new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(Convert.ToInt64(reset)).ToLocalTime()
                });
            }
            if (group.Limits.Count == 0) throw new UsageException(UsageProblem.Failed, "Codex không trả về hạn mức cho tài khoản " + email + ".");
            report.Groups.Add(group);
            return report;
        }

        private static Dictionary<string, object> Child(Dictionary<string, object> from, string key) { return from == null ? null : Get(from, key) as Dictionary<string, object>; }

        internal static UsageReport ParseAntigravity(string json)
        {
            var report = new UsageReport();
            var answer = Json(json);
            var command = answer == null ? null : Get(answer, "command") as Dictionary<string, object>;
            var data = command == null ? null : Get(command, "data") as Dictionary<string, object>;
            foreach (Dictionary<string, object> g in Items(data, "groups"))
            {
                // Only Gemini: the other group (Claude and GPT through Antigravity) is not wanted here.
                if (!(Str(g, "name") ?? "").StartsWith("Gemini")) continue;
                var group = new UsageGroup
                {
                    Name = "Model Gemini",
                    Note = (Str(g, "description") ?? "").Replace("Models within this group: ", "")
                };
                foreach (Dictionary<string, object> b in Items(g, "buckets"))
                {
                    if (true.Equals(Get(b, "disabled")) || Get(b, "remaining_amount") != null) continue; // switched off, or a count with no total
                    string window = Str(b, "window");
                    object left = Get(b, "remaining_fraction"); // left out when it is 0
                    double remaining = Clamp(left == null ? 0 : Convert.ToDouble(left, CultureInfo.InvariantCulture));
                    DateTime reset;
                    bool known = DateTime.TryParse(Str(b, "reset_time"), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out reset);
                    group.Limits.Add(new UsageLimit
                    {
                        Name = window == "5h" ? "Hạn mức 5 giờ" : window == "weekly" ? "Hạn mức tuần" : Str(b, "name") ?? window,
                        FiveHour = window == "5h",
                        Remaining = remaining,
                        Reset = known && remaining < 1 ? reset.ToLocalTime() : (DateTime?)null // untouched, its reset just moves along with the clock
                    });
                }
                group.Limits.Sort((x, y) => y.FiveHour.CompareTo(x.FiveHour)); // 5-hour first
                if (group.Limits.Count > 0) report.Groups.Add(group);
            }
            if (report.Groups.Count == 0)
            {
                string said = answer == null ? (json ?? "").Trim() : Str(answer, "error") ?? Str(answer, "response") ?? "";
                throw new UsageException(UsageProblem.Failed, "agy không trả về hạn mức. Hãy mở Antigravity xem đã đăng nhập chưa." + (said == "" ? "" : "\n" + Short(said)));
            }
            return report;
        }

        private static double Clamp(double value) { return Math.Max(0, Math.Min(1, value)); }
        private static string Short(string text) { return text.Length > 200 ? text.Substring(0, 200) + "…" : text; }

        private static Dictionary<string, object> Json(string text)
        {
            try { return new JavaScriptSerializer().DeserializeObject((text ?? "").Trim()) as Dictionary<string, object>; }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
        }

        private static object Get(Dictionary<string, object> from, string key) { object value; return from.TryGetValue(key, out value) ? value : null; }
        private static string Str(Dictionary<string, object> from, string key) { return Get(from, key) as string; }

        private static IEnumerable<Dictionary<string, object>> Items(Dictionary<string, object> from, string key)
        {
            var list = from == null ? null : Get(from, key) as IEnumerable;
            if (list != null) foreach (object item in list) { var entry = item as Dictionary<string, object>; if (entry != null) yield return entry; }
        }

        // Runs a tool out of sight, its input and output connected to V-TOOL.
        internal static Process StartTool(string tool, string arguments)
        {
            var start = new ProcessStartInfo(tool, arguments)
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetTempPath(),
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8
            };
            // An API key or a parent Claude session in the environment would answer for another account than the signed-in one.
            foreach (string name in new ArrayList(start.EnvironmentVariables.Keys))
                if ((name.StartsWith("claude", StringComparison.OrdinalIgnoreCase) || name.StartsWith("anthropic", StringComparison.OrdinalIgnoreCase))
                    && !name.Equals("CLAUDE_CONFIG_DIR", StringComparison.OrdinalIgnoreCase)) start.EnvironmentVariables.Remove(name);
            // agy updates itself in a background process that opens a console window, flashing on screen every so often.
            start.EnvironmentVariables["AGY_CLI_DISABLE_AUTO_UPDATE"] = "true"; // "1" is ignored
            try { return Process.Start(start); }
            catch (System.ComponentModel.Win32Exception ex) { throw new UsageException(UsageProblem.Failed, "Không chạy được " + tool + ": " + ex.Message); }
        }

        // With everything it started: an npm install is a .cmd, and Process.Kill would end only that, not the tool inside.
        internal static void StopTool(Process process)
        {
            try
            {
                if (!process.HasExited)
                    Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "taskkill.exe"), "/PID " + process.Id + " /T /F") { UseShellExecute = false, CreateNoWindow = true }).Dispose();
            }
            catch (Exception) { } // it ended by itself meanwhile
        }

        // The tool's output. Its exit code is not checked: "signed out" also ends in an error, with the answer in the output.
        private static string Run(string tool, string arguments, int seconds)
        {
            using (Process process = StartTool(tool, arguments))
            {
                process.StandardInput.Close(); // it must never wait for an answer
                Task<string> output = process.StandardOutput.ReadToEndAsync();
                process.StandardError.ReadToEndAsync(); // drained, or a full pipe would block the tool
                if (!process.WaitForExit(seconds * 1000))
                {
                    StopTool(process);
                    throw new UsageException(UsageProblem.Failed, Path.GetFileNameWithoutExtension(tool) + " không trả lời sau " + seconds + " giây.");
                }
                return output.Wait(5000) ? output.Result : "";
            }
        }
    }
}
