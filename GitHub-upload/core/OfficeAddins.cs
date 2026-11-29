using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

// "Add-in Office" tab: installs the V-TOOL add-ins for Word and Excel straight from their GitHub releases.
// The steps are the same as the setup.cmd files shipped in dotm.zip and xlam.zip, done by V-TOOL itself so nothing waits
// for a key press in a hidden console window. The add-ins keep themselves up to date once installed, so V-TOOL only
// installs and removes them.
namespace VietDang.VTool
{
    internal enum AddinState { Missing, Installed, Disabled }

    // Where Office keeps its settings and files. The real one is the current user; the integration checks use a
    // throw-away registry key and folder so the user's own Office is never touched.
    internal sealed class OfficeEnvironment
    {
        internal readonly RegistryKey User;     // stands for HKEY_CURRENT_USER; null = no registry at all
        internal readonly RegistryKey Machine;  // stands for HKEY_LOCAL_MACHINE (read only); may be null
        internal readonly string AppData;       // %APPDATA%
        internal OfficeEnvironment(RegistryKey user, RegistryKey machine, string appData) { User = user; Machine = machine; AppData = appData; }
        internal static OfficeEnvironment Current
        {
            get { return new OfficeEnvironment(Registry.CurrentUser, Registry.LocalMachine, Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)); }
        }
    }

    internal abstract class OfficeAddin
    {
        internal abstract string App { get; }            // "Word" / "Excel"
        internal abstract string ProcessName { get; }    // WINWORD / EXCEL
        internal abstract string ZipUrl { get; }
        internal abstract string MainFile { get; }
        // What versions before 1.0.6 installed; they kept no list, so these are removed too when uninstalling.
        internal abstract string[] KnownFiles { get; }
        internal abstract string InstallFolder(OfficeEnvironment env);
        internal abstract AddinState State(OfficeEnvironment env);
        internal abstract void InstallFrom(OfficeEnvironment env, string source);
        internal abstract void Uninstall(OfficeEnvironment env);

        internal static readonly OfficeAddin Word = new WordAddin();
        internal static readonly OfficeAddin Excel = new ExcelAddin();

        internal bool IsRunning
        {
            get
            {
                Process[] running = Process.GetProcessesByName(ProcessName);
                foreach (Process process in running) process.Dispose();
                return running.Length > 0;
            }
        }
        internal string RunningMessage
        {
            get { return App + " đang mở. Hãy lưu tài liệu, đóng hết cửa sổ " + App + " rồi bấm lại."; }
        }

        // Downloads the zip from GitHub, takes the add-in files out of it and installs them.
        internal void DownloadAndInstall(OfficeEnvironment env, Action<string> progress)
        {
            string work = Path.Combine(Path.GetTempPath(), "V-TOOL.Addin." + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            try
            {
                progress("Đang tải " + Path.GetFileName(ZipUrl) + " từ GitHub…");
                string zip = Path.Combine(work, "addin.zip");
                using (WebResponse response = Updates.Request(ZipUrl, "application/octet-stream").GetResponse())
                using (Stream input = response.GetResponseStream())
                using (FileStream output = File.Create(zip))
                    input.CopyTo(output);
                progress("Đang giải nén…");
                string files = Path.Combine(work, "files");
                Extract(zip, MainFile, files);
                if (IsRunning) throw new IOException(RunningMessage);
                progress("Đang cài đặt…");
                InstallFrom(env, files);
            }
            finally { try { Directory.Delete(work, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        }

        // Every file in the zip is taken out (setup.cmd included), wherever it sits inside it, so a file added to the add-in
        // later is installed without a new V-TOOL. The main add-in file must be there.
        internal static List<string> Extract(string zip, string mainFile, string folder)
        {
            Directory.CreateDirectory(folder);
            List<string> taken = new List<string>();
            try
            {
                using (FileStream stream = File.OpenRead(zip))
                using (ZipArchive archive = new ZipArchive(stream, ZipArchiveMode.Read))
                {
                    foreach (ZipArchiveEntry entry in archive.Entries)
                    {
                        // Only the file name is kept, so nothing can be written outside the folder.
                        string name = Path.GetFileName(entry.FullName.Replace('/', '\\'));
                        // An empty name is a folder entry.
                        if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) continue;
                        if (taken.Exists(delegate(string file) { return string.Equals(file, name, StringComparison.OrdinalIgnoreCase); })) continue;
                        using (Stream input = entry.Open())
                        using (FileStream output = File.Create(Path.Combine(folder, name)))
                            input.CopyTo(output);
                        taken.Add(name);
                    }
                }
            }
            catch (InvalidDataException) { throw new InvalidDataException("File tải về không phải file zip hợp lệ."); }
            if (!taken.Exists(delegate(string file) { return string.Equals(file, mainFile, StringComparison.OrdinalIgnoreCase); }))
                throw new InvalidDataException("File zip trên GitHub thiếu " + mainFile + ".");
            return taken;
        }

        // The files of the last install, kept per app under V-TOOL's settings, so an uninstall removes exactly them.
        private const string ListKey = @"Software\VietDang\V-TOOL\Addins";
        internal List<string> InstalledFiles(OfficeEnvironment env)
        {
            List<string> files = new List<string>();
            using (RegistryKey key = Open(env.User, ListKey))
            {
                string[] saved = key == null ? null : key.GetValue(App) as string[];
                if (saved != null) files.AddRange(saved);
            }
            return files;
        }
        private void SaveInstalledFiles(OfficeEnvironment env, List<string> files)
        {
            if (env.User == null) return;
            using (RegistryKey key = env.User.CreateSubKey(ListKey))
            {
                if (files == null) key.DeleteValue(App, false);
                else key.SetValue(App, files.ToArray(), RegistryValueKind.MultiString);
            }
        }
        // Copies every file of the unpacked add-in, then removes files an earlier install put there that are no longer
        // part of the add-in, and remembers the new list.
        protected void InstallFiles(OfficeEnvironment env, string source, string folder)
        {
            List<string> files = new List<string>();
            foreach (string path in Directory.GetFiles(source)) files.Add(Path.GetFileName(path));
            List<string> old = InstalledFiles(env);
            CopyAll(files, source, folder, App);
            old.RemoveAll(delegate(string file) { return files.Exists(delegate(string current) { return string.Equals(current, file, StringComparison.OrdinalIgnoreCase); }); });
            DeleteAll(old, folder, App);
            SaveInstalledFiles(env, files);
        }
        protected void UninstallFiles(OfficeEnvironment env, string folder)
        {
            List<string> files = InstalledFiles(env);
            foreach (string known in KnownFiles)
                if (!files.Exists(delegate(string file) { return string.Equals(file, known, StringComparison.OrdinalIgnoreCase); })) files.Add(known);
            DeleteAll(files, folder, App);
            SaveInstalledFiles(env, null);
        }

        protected static void CopyAll(List<string> files, string source, string folder, string app)
        {
            Directory.CreateDirectory(folder);
            foreach (string file in files)
            {
                string target = Path.Combine(folder, file);
                try { File.Copy(Path.Combine(source, file), target, true); }
                catch (IOException) { throw new IOException("Không chép được " + file + " vào " + folder + ". Hãy đóng hẳn " + app + " rồi thử lại."); }
                catch (UnauthorizedAccessException) { throw new IOException("Không có quyền ghi " + file + " vào " + folder + "."); }
                Unblock(target);
            }
        }
        protected static void DeleteAll(List<string> files, string folder, string app)
        {
            foreach (string file in files)
            {
                // A saved name never points outside the add-in folder.
                if (file.Length == 0 || file.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) continue;
                string path = Path.Combine(folder, file);
                try { if (File.Exists(path)) File.Delete(path); }
                catch (IOException) { throw new IOException("Không xóa được " + file + ". Hãy đóng hẳn " + app + " rồi thử lại."); }
                catch (UnauthorizedAccessException) { throw new IOException("Không có quyền xóa " + path + "."); }
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool DeleteFile(string path);
        // Removes the "downloaded from the Internet" mark, so Office and Windows do not block the macros or the DLL.
        internal static void Unblock(string path) { DeleteFile(path + ":Zone.Identifier"); }

        internal static RegistryKey Open(RegistryKey root, string path)
        {
            if (root == null) return null;
            try { return root.OpenSubKey(path); }
            catch (System.Security.SecurityException) { return null; }
        }
    }

    // Word: vtool.dotm and Vietnamese.dic go into Word's Startup folder, which Word loads and trusts by itself.
    internal sealed class WordAddin : OfficeAddin
    {
        private static readonly string[] Versions = { "16.0", "15.0", "14.0", "12.0", "11.0", "10.0", "9.0" };
        internal override string App { get { return "Word"; } }
        internal override string ProcessName { get { return "WINWORD"; } }
        internal override string ZipUrl { get { return "https://github.com/vietdang170/Addin-word/releases/latest/download/dotm.zip"; } }
        internal override string MainFile { get { return "vtool.dotm"; } }
        internal override string[] KnownFiles { get { return new string[] { "vtool.dotm", "Vietnamese.dic" }; } }

        // The Startup folder set in Word (Options > Advanced > File Locations), else Word's default one.
        internal override string InstallFolder(OfficeEnvironment env)
        {
            foreach (RegistryKey root in new RegistryKey[] { env.User, env.Machine })
            {
                foreach (string version in Versions)
                {
                    using (RegistryKey options = Open(root, @"Software\Microsoft\Office\" + version + @"\Word\Options"))
                    {
                        string value = options == null ? null : Convert.ToString(options.GetValue("STARTUP-PATH"));
                        if (string.IsNullOrEmpty(value)) continue;
                        value = Environment.ExpandEnvironmentVariables(value.Replace("\"", "")).Trim();
                        if (value.Length > 0) return value.TrimEnd('\\');
                    }
                }
            }
            return Path.Combine(env.AppData, @"Microsoft\Word\STARTUP");
        }
        internal override AddinState State(OfficeEnvironment env)
        {
            return File.Exists(Path.Combine(InstallFolder(env), MainFile)) ? AddinState.Installed : AddinState.Missing;
        }
        internal override void InstallFrom(OfficeEnvironment env, string source) { InstallFiles(env, source, InstallFolder(env)); }
        // Word lists the add-ins of its Startup folder by itself, so removing the files also removes it from Templates and Add-ins.
        internal override void Uninstall(OfficeEnvironment env) { UninstallFiles(env, InstallFolder(env)); }
    }

    // Excel: the add-in files go into %APPDATA%\Microsoft\AddIns\vtool; an OPEN entry switches the add-in on and a
    // Trusted Location lets its macros run without a prompt.
    internal sealed class ExcelAddin : OfficeAddin
    {
        private static readonly string[] Versions = { "16.0", "15.0", "14.0" };
        private const string TrustName = "LocationVTool";
        private static readonly Regex OpenName = new Regex("^OPEN([0-9]*)$", RegexOptions.IgnoreCase);
        internal override string App { get { return "Excel"; } }
        internal override string ProcessName { get { return "EXCEL"; } }
        internal override string ZipUrl { get { return "https://github.com/vietdang170/Addin-excel/releases/latest/download/xlam.zip"; } }
        internal override string MainFile { get { return "vtool.xlam"; } }
        internal override string[] KnownFiles { get { return new string[] { "vtool.xlam", "VNFastSearch.dll", "Vietnamese.dic" }; } }
        internal override string InstallFolder(OfficeEnvironment env) { return Path.Combine(env.AppData, @"Microsoft\AddIns\vtool"); }

        private static string Base(string version) { return @"Software\Microsoft\Office\" + version + @"\Excel"; }
        // Every Excel version that has been run on this computer; 16.0 (2016 to 365) when Excel has never been opened.
        private static List<string> InstalledVersions(OfficeEnvironment env)
        {
            List<string> found = new List<string>();
            foreach (string version in Versions)
                using (RegistryKey key = Open(env.User, Base(version))) if (key != null) found.Add(version);
            return found;
        }

        // An OPEN value is a path in quotes, optionally after switches such as /R (read-only).
        internal static string PathOf(string value)
        {
            string text = (value ?? "").Trim();
            while (text.StartsWith("/") && text.Length > 2)
            {
                int space = text.IndexOf(' ');
                if (space < 0) break;
                text = text.Substring(space + 1).TrimStart();
            }
            return text.Trim('"').Trim();
        }
        private bool IsOurs(string path)
        {
            string name;
            try { name = Path.GetFileName(path); }
            catch (ArgumentException) { return false; }
            return string.Equals(name, MainFile, StringComparison.OrdinalIgnoreCase);
        }

        // OPEN, OPEN1, OPEN2… in Excel's order. Excel stops reading at the first missing number, so they are always rewritten without gaps.
        internal static List<string> ReadOpen(RegistryKey options)
        {
            SortedDictionary<int, string> found = new SortedDictionary<int, string>();
            foreach (string name in options.GetValueNames())
            {
                Match match = OpenName.Match(name);
                int index;
                if (!match.Success) continue;
                if (match.Groups[1].Value.Length == 0) index = 0;
                else if (!int.TryParse(match.Groups[1].Value, out index)) continue;
                found[index] = Convert.ToString(options.GetValue(name));
            }
            return new List<string>(found.Values);
        }
        private static void WriteOpen(RegistryKey options, List<string> values)
        {
            foreach (string name in options.GetValueNames())
                if (OpenName.IsMatch(name)) options.DeleteValue(name, false);
            for (int i = 0; i < values.Count; i++)
                options.SetValue(i == 0 ? "OPEN" : "OPEN" + i, values[i], RegistryValueKind.String);
        }

        internal override AddinState State(OfficeEnvironment env)
        {
            string file = Path.Combine(InstallFolder(env), MainFile);
            if (!File.Exists(file)) return AddinState.Missing;
            foreach (string version in InstalledVersions(env))
                using (RegistryKey options = Open(env.User, Base(version) + @"\Options"))
                {
                    if (options == null) continue;
                    foreach (string value in ReadOpen(options))
                        if (string.Equals(PathOf(value), file, StringComparison.OrdinalIgnoreCase)) return AddinState.Installed;
                }
            return AddinState.Disabled;
        }

        internal override void InstallFrom(OfficeEnvironment env, string source)
        {
            string folder = InstallFolder(env);
            InstallFiles(env, source, folder);
            if (env.User == null) return;
            List<string> versions = InstalledVersions(env);
            if (versions.Count == 0) versions.Add("16.0");
            foreach (string version in versions)
            {
                Forget(env, version);
                using (RegistryKey options = env.User.CreateSubKey(Base(version) + @"\Options"))
                {
                    List<string> open = ReadOpen(options);
                    // No /R, so the add-in's VBA can still be edited and saved.
                    open.Add("\"" + Path.Combine(folder, MainFile) + "\"");
                    WriteOpen(options, open);
                }
                using (RegistryKey trust = env.User.CreateSubKey(Base(version) + @"\Security\Trusted Locations\" + TrustName))
                {
                    trust.SetValue("Path", folder + "\\", RegistryValueKind.String);
                    trust.SetValue("AllowSubfolders", 1, RegistryValueKind.DWord);
                    trust.SetValue("Description", "V-TOOL", RegistryValueKind.String);
                }
            }
        }

        // Takes vtool.xlam off the add-in list of one Excel version: the ticked entries (OPEN…) and the unticked ones (Add-in Manager).
        private void Forget(OfficeEnvironment env, string version)
        {
            using (RegistryKey options = env.User.OpenSubKey(Base(version) + @"\Options", true))
            {
                if (options != null)
                {
                    List<string> open = ReadOpen(options);
                    if (open.RemoveAll(delegate(string value) { return IsOurs(PathOf(value)); }) > 0) WriteOpen(options, open);
                }
            }
            using (RegistryKey manager = env.User.OpenSubKey(Base(version) + @"\Add-in Manager", true))
            {
                if (manager != null)
                    foreach (string name in manager.GetValueNames())
                        if (IsOurs(PathOf(name))) manager.DeleteValue(name, false);
            }
        }

        internal override void Uninstall(OfficeEnvironment env)
        {
            string folder = InstallFolder(env);
            UninstallFiles(env, folder);
            try { if (Directory.Exists(folder) && Directory.GetFileSystemEntries(folder).Length == 0) Directory.Delete(folder); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            if (env.User == null) return;
            foreach (string version in InstalledVersions(env))
            {
                Forget(env, version);
                using (RegistryKey locations = env.User.OpenSubKey(Base(version) + @"\Security\Trusted Locations", true))
                    if (locations != null) locations.DeleteSubKeyTree(TrustName, false);
            }
        }
    }

    // The icon of an installed program (WINWORD.EXE, EXCEL.EXE) exactly as Windows shows it, read from the program file
    // itself. Null when the program is not installed; the card then keeps its plain glyph.
    internal static class AppIcons
    {
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHDefExtractIcon(string file, int index, uint flags, out IntPtr large, out IntPtr small, uint size);
        [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);

        internal static Icon ForProgram(string exe, int size)
        {
            string path = ProgramPath(exe);
            if (path == null) return null;
            IntPtr large, small;
            try
            {
                // Low word: size of the large icon; high word: size of the small one.
                if (SHDefExtractIcon(path, 0, 0, out large, out small, (uint)size | (16u << 16)) != 0) return null;
            }
            catch (Exception) { return null; }
            try { return large == IntPtr.Zero ? null : (Icon)Icon.FromHandle(large).Clone(); }
            finally
            {
                if (large != IntPtr.Zero) DestroyIcon(large);
                if (small != IntPtr.Zero) DestroyIcon(small);
            }
        }
        // Office registers its programs under App Paths, the same place the Run box looks them up.
        private static string ProgramPath(string exe)
        {
            foreach (RegistryKey root in new RegistryKey[] { Registry.CurrentUser, Registry.LocalMachine })
            {
                using (RegistryKey key = OfficeAddin.Open(root, @"Software\Microsoft\Windows\CurrentVersion\App Paths\" + exe))
                {
                    string path = key == null ? null : Convert.ToString(key.GetValue(""));
                    if (string.IsNullOrEmpty(path)) continue;
                    path = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
                    if (File.Exists(path)) return path;
                }
            }
            return null;
        }
    }

}
