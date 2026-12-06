using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Printing;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace VietDang.VTool
{
    internal enum DuplexChoice { PrinterDefault, OneSided, LongEdge, ShortEdge }

    internal sealed class PrinterInfo
    {
        internal readonly string Name;
        internal readonly bool CanDuplex, IsDefault;
        internal readonly List<PaperSource> Trays; // as the driver names them; empty when it has none (PDF printers)
        internal PrinterInfo(string name, bool canDuplex, bool isDefault, List<PaperSource> trays) { Name = name; CanDuplex = canDuplex; IsDefault = isDefault; Trays = trays; }
    }

    internal static class Printers
    {
        // Slow for offline network printers, so call it off the UI thread.
        internal static List<PrinterInfo> Installed()
        {
            var list = new List<PrinterInfo>();
            foreach (string name in PrinterSettings.InstalledPrinters)
            {
                var settings = new PrinterSettings { PrinterName = name };
                bool duplex = false;
                try { duplex = settings.IsValid && settings.CanDuplex; } // asks the driver (DeviceCapabilities DC_DUPLEX)
                catch (Exception) { }
                var trays = new List<PaperSource>();
                try { if (settings.IsValid) foreach (PaperSource tray in settings.PaperSources) trays.Add(tray); } // DeviceCapabilities DC_BINS
                catch (Exception) { }
                list.Add(new PrinterInfo(name, duplex, settings.IsDefaultPrinter, trays));
            }
            return list;
        }

        // Windows' own window for this printer: "/o" its queue, "/e" its printing preferences.
        internal static void OpenWindow(string printer, string window)
        {
            System.Diagnostics.Process.Start("rundll32.exe", "printui.dll,PrintUIEntry " + window + " /n \"" + printer + "\"");
        }

        internal static bool HasJobs(string printer)
        {
            IntPtr handle;
            if (!OpenPrinter(printer, out handle, IntPtr.Zero)) return false;
            try
            {
                int needed, count;
                EnumJobs(handle, 0, int.MaxValue, 1, IntPtr.Zero, 0, out needed, out count); // needed > 0 only when a job is queued
                return needed > 0;
            }
            finally { ClosePrinter(handle); }
        }

        // Like "Cancel all documents" in the queue window. Returns the jobs removed and the jobs that could not be
        // (other people's jobs on a shared printer need admin rights on it).
        internal static int CancelAll(string printer, out int refused)
        {
            refused = 0;
            IntPtr handle;
            var admin = new PrinterDefaults { DesiredAccess = PRINTER_ACCESS_ADMINISTER | PRINTER_ACCESS_USE };
            if (!OpenPrinter(printer, out handle, ref admin) && !OpenPrinter(printer, out handle, IntPtr.Zero))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Không mở được máy in " + printer);
            try
            {
                int needed, count;
                EnumJobs(handle, 0, int.MaxValue, 1, IntPtr.Zero, 0, out needed, out count);
                if (needed <= 0) return 0;
                IntPtr buffer = Marshal.AllocHGlobal(needed);
                try
                {
                    if (!EnumJobs(handle, 0, int.MaxValue, 1, buffer, needed, out needed, out count))
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "Không đọc được hàng đợi in");
                    int stride = IntPtr.Size == 8 ? 96 : 64; // sizeof(JOB_INFO_1W); JobId is its first field
                    int removed = 0;
                    for (int i = 0; i < count; i++)
                    {
                        if (SetJob(handle, Marshal.ReadInt32(buffer, i * stride), 0, IntPtr.Zero, JOB_CONTROL_DELETE)) removed++;
                        else refused++;
                    }
                    return removed;
                }
                finally { Marshal.FreeHGlobal(buffer); }
            }
            finally { ClosePrinter(handle); }
        }

        private const int PRINTER_ACCESS_ADMINISTER = 4, PRINTER_ACCESS_USE = 8, JOB_CONTROL_DELETE = 5;

        [StructLayout(LayoutKind.Sequential)]
        private struct PrinterDefaults { public IntPtr DataType, DevMode; public int DesiredAccess; }

        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool OpenPrinter(string name, out IntPtr handle, ref PrinterDefaults defaults);
        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool OpenPrinter(string name, out IntPtr handle, IntPtr defaults);
        [DllImport("winspool.drv", SetLastError = true)]
        private static extern bool ClosePrinter(IntPtr handle);
        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool EnumJobs(IntPtr handle, int first, int count, int level, IntPtr buffer, int size, out int needed, out int returned);
        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetJob(IntPtr handle, int jobId, int level, IntPtr info, int command);

        // Explorer's sort order: "2.xlsx" before "10.xlsx".
        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        internal static extern int StrCmpLogicalW(string a, string b);
    }

    // Changes the printer's 1-sided/2-sided default and paper tray for the current user only (no admin rights needed),
    // then puts the old default back on Dispose. A copy of the old default is kept in the registry
    // until then, so a crash mid-print is undone the next time V-TOOL starts (RestoreLeftover).
    internal sealed class DuplexOverride : IDisposable
    {
        private const int DM_OUT_BUFFER = 2, DM_IN_BUFFER = 8, DM_DUPLEX = 0x1000, DM_DEFAULTSOURCE = 0x200;
        private const int FieldsOffset = 72, SourceOffset = 88, DuplexOffset = 94; // DEVMODEW.dmFields, dmDefaultSource, dmDuplex
        private const string LeftoverKey = "PrintDuplexRestore";

        private readonly string _printer;
        private readonly byte[] _original;
        private bool _restored;

        // False when the driver silently ignored that change; printing then follows the printer's own setting.
        internal readonly bool DuplexAccepted, TrayAccepted;

        private DuplexOverride(string printer, byte[] original, bool duplexAccepted, bool trayAccepted)
        {
            _printer = printer; _original = original; DuplexAccepted = duplexAccepted; TrayAccepted = trayAccepted;
        }

        // tray: the driver's bin number (PaperSource.RawKind), 0 = leave as is.
        private static void Want(byte[] devMode, DuplexChoice sides, short tray)
        {
            int fields = BitConverter.ToInt32(devMode, FieldsOffset);
            if (sides != DuplexChoice.PrinterDefault) { fields |= DM_DUPLEX; BitConverter.GetBytes(ModeFor(sides)).CopyTo(devMode, DuplexOffset); }
            if (tray != 0) { fields |= DM_DEFAULTSOURCE; BitConverter.GetBytes(tray).CopyTo(devMode, SourceOffset); }
            BitConverter.GetBytes(fields).CopyTo(devMode, FieldsOffset);
        }

        internal static short ModeFor(DuplexChoice choice)
        {
            if (choice == DuplexChoice.LongEdge) return 2;  // DMDUP_VERTICAL
            if (choice == DuplexChoice.ShortEdge) return 3; // DMDUP_HORIZONTAL
            return 1;                                        // DMDUP_SIMPLEX
        }

        internal static DuplexOverride Apply(string printer, DuplexChoice sides, short tray)
        {
            IntPtr handle = Open(printer);
            try
            {
                byte[] original = ReadUserDevMode(handle);
                byte[] wanted = CurrentDevMode(handle, printer);
                Want(wanted, sides, tray);
                byte[] merged = Merge(handle, printer, wanted); // lets the driver sync its private data with the public fields
                AppSetting.Set(LeftoverKey, printer + "|" + (original == null ? "" : Convert.ToBase64String(original)));
                WriteUserDevMode(handle, merged);
                byte[] now = CurrentDevMode(handle, printer);
                return new DuplexOverride(printer, original,
                    sides == DuplexChoice.PrinterDefault || BitConverter.ToInt16(now, DuplexOffset) == ModeFor(sides),
                    tray == 0 || BitConverter.ToInt16(now, SourceOffset) == tray);
            }
            finally { ClosePrinter(handle); }
        }

        // Excel prints each sheet with the printer settings saved in the file (xl/printerSettings/*.bin, a DEVMODEW),
        // which beat the printer's default; this writes the chosen mode and tray into every one of them.
        internal static void PatchPackage(string package, string printer, DuplexChoice sides, short tray)
        {
            IntPtr handle;
            if (!OpenPrinter(printer, out handle, IntPtr.Zero)) handle = IntPtr.Zero; // then only the public field is set
            try
            {
                using (var zip = new ZipArchive(File.Open(package, FileMode.Open, FileAccess.ReadWrite), ZipArchiveMode.Update))
                    foreach (ZipArchiveEntry entry in new List<ZipArchiveEntry>(zip.Entries))
                    {
                        if (!entry.FullName.StartsWith("xl/printerSettings/", StringComparison.OrdinalIgnoreCase)) continue;
                        using (Stream stream = entry.Open())
                        {
                            var buffer = new MemoryStream();
                            stream.CopyTo(buffer);
                            byte[] devMode = buffer.ToArray();
                            if (devMode.Length < DuplexOffset + 2 || BitConverter.ToUInt16(devMode, 68) + BitConverter.ToUInt16(devMode, 70) != devMode.Length) continue; // not a DEVMODEW
                            Want(devMode, sides, tray);
                            string device = Encoding.Unicode.GetString(devMode, 0, 64);
                            if (device.IndexOf('\0') >= 0) device = device.Substring(0, device.IndexOf('\0'));
                            // Same driver: let it update its private data too, where many drivers keep their own 2-sided switch.
                            if (handle != IntPtr.Zero && device.Length > 0 && printer.StartsWith(device, StringComparison.OrdinalIgnoreCase))
                                try { devMode = Merge(handle, printer, devMode); } catch (Win32Exception) { }
                            stream.SetLength(0);
                            stream.Write(devMode, 0, devMode.Length);
                        }
                    }
            }
            finally { if (handle != IntPtr.Zero) ClosePrinter(handle); }
        }

        public void Dispose()
        {
            if (_restored) return;
            _restored = true;
            Restore(_printer, _original);
        }

        internal static void RestoreLeftover()
        {
            string saved = AppSetting.Get(LeftoverKey, "");
            int bar = saved.LastIndexOf('|');
            if (bar <= 0) return;
            try { Restore(saved.Substring(0, bar), bar == saved.Length - 1 ? null : Convert.FromBase64String(saved.Substring(bar + 1))); }
            catch (Exception) { AppSetting.Set(LeftoverKey, ""); } // printer removed since: nothing left to restore
        }

        private static void Restore(string printer, byte[] original)
        {
            IntPtr handle = Open(printer);
            try { WriteUserDevMode(handle, original); }
            finally { ClosePrinter(handle); }
            AppSetting.Set(LeftoverKey, "");
        }

        private static IntPtr Open(string printer)
        {
            IntPtr handle;
            if (!OpenPrinter(printer, out handle, IntPtr.Zero)) throw new Win32Exception(Marshal.GetLastWin32Error(), "Không mở được máy in " + printer);
            return handle;
        }

        // The settings a program gets right now: the user's own default if one is set, else the printer's.
        private static byte[] CurrentDevMode(IntPtr handle, string printer) { return Merge(handle, printer, null); }

        private static byte[] Merge(IntPtr handle, string printer, byte[] input)
        {
            int size = DocumentProperties(IntPtr.Zero, handle, printer, IntPtr.Zero, IntPtr.Zero, 0);
            if (size <= 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "Driver máy in không trả về cài đặt");
            IntPtr output = Marshal.AllocHGlobal(size), source = IntPtr.Zero;
            try
            {
                if (input != null)
                {
                    source = Marshal.AllocHGlobal(Math.Max(size, input.Length));
                    Marshal.Copy(input, 0, source, input.Length);
                }
                int mode = input == null ? DM_OUT_BUFFER : DM_OUT_BUFFER | DM_IN_BUFFER;
                if (DocumentProperties(IntPtr.Zero, handle, printer, output, source, mode) < 0)
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Driver máy in không nhận cài đặt");
                return Copy(output);
            }
            finally
            {
                Marshal.FreeHGlobal(output);
                if (source != IntPtr.Zero) Marshal.FreeHGlobal(source);
            }
        }

        private static byte[] Copy(IntPtr devMode)
        {
            int length = (ushort)Marshal.ReadInt16(devMode, 68) + (ushort)Marshal.ReadInt16(devMode, 70); // dmSize + dmDriverExtra
            var bytes = new byte[length];
            Marshal.Copy(devMode, bytes, 0, length);
            return bytes;
        }

        // PRINTER_INFO_9 holds a single pointer: the user's own default DEVMODE, or null when there is none.
        private static byte[] ReadUserDevMode(IntPtr handle)
        {
            int needed;
            GetPrinter(handle, 9, IntPtr.Zero, 0, out needed);
            if (needed <= 0) return null;
            IntPtr buffer = Marshal.AllocHGlobal(needed);
            try
            {
                if (!GetPrinter(handle, 9, buffer, needed, out needed)) return null;
                IntPtr devMode = Marshal.ReadIntPtr(buffer);
                return devMode == IntPtr.Zero ? null : Copy(devMode);
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }

        // Null removes the user's own default, so the printer's default applies again.
        private static void WriteUserDevMode(IntPtr handle, byte[] devMode)
        {
            IntPtr data = IntPtr.Zero, info = Marshal.AllocHGlobal(IntPtr.Size);
            try
            {
                if (devMode != null)
                {
                    data = Marshal.AllocHGlobal(devMode.Length);
                    Marshal.Copy(devMode, 0, data, devMode.Length);
                }
                Marshal.WriteIntPtr(info, data);
                if (!SetPrinter(handle, 9, info, 0)) throw new Win32Exception(Marshal.GetLastWin32Error(), "Không đổi được chế độ in 1 mặt/2 mặt");
            }
            finally
            {
                Marshal.FreeHGlobal(info);
                if (data != IntPtr.Zero) Marshal.FreeHGlobal(data);
            }
        }

        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool OpenPrinter(string name, out IntPtr handle, IntPtr defaults);
        [DllImport("winspool.drv", SetLastError = true)]
        private static extern bool ClosePrinter(IntPtr handle);
        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int DocumentProperties(IntPtr window, IntPtr handle, string name, IntPtr output, IntPtr input, int mode);
        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool GetPrinter(IntPtr handle, int level, IntPtr buffer, int size, out int needed);
        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetPrinter(IntPtr handle, int level, IntPtr buffer, int command);
    }

    internal sealed class PrintOptions
    {
        internal int Copies = 1;
        internal bool Collate = true, SheetPerPaper;
        internal DuplexChoice Sides;
        internal short Tray; // the driver's bin number (PaperSource.RawKind); 0 = the printer's own choice
        internal bool ChangesPrinter { get { return Sides != DuplexChoice.PrinterDefault || Tray != 0; } }
    }

    // A paper size by its real size, matched to the printer's own list of papers: sizes such as A6 have
    // no Office code, and drivers may number their papers their own way.
    internal sealed class PaperChoice
    {
        internal readonly string Name;
        internal readonly double WidthMm, HeightMm; // portrait; 0 for the two special choices
        private readonly bool _printerDefault;
        private PaperChoice(string name, double widthMm, double heightMm, bool printerDefault = false)
        {
            Name = name; WidthMm = widthMm; HeightMm = heightMm; _printerDefault = printerDefault;
        }
        internal bool KeepFile { get { return WidthMm == 0 && !_printerDefault; } }

        // "The printer's paper" becomes that paper's size.
        internal PaperChoice ForPrinter(string printer)
        {
            if (!_printerDefault) return this;
            try
            {
                PaperSize size = new PrinterSettings { PrinterName = printer }.DefaultPageSettings.PaperSize;
                double w = size.Width * 0.254, h = size.Height * 0.254; // hundredths of an inch
                return new PaperChoice(size.PaperName, Math.Min(w, h), Math.Max(w, h));
            }
            catch (Exception) { return All[All.Length - 1]; }
        }

        // The printer's entry for this size, or null when it cannot print on it.
        internal PaperSize FindOn(PrinterSettings settings)
        {
            foreach (PaperSize size in settings.PaperSizes)
            {
                double w = size.Width * 0.254, h = size.Height * 0.254;
                if ((Near(w, WidthMm) && Near(h, HeightMm)) || (Near(w, HeightMm) && Near(h, WidthMm))) return size;
            }
            return null;
        }

        private static bool Near(double a, double b) { return Math.Abs(a - b) <= 2; } // drivers round sizes to a few tenths of a mm

        internal static readonly PaperChoice[] All =
        {
            new PaperChoice("Theo cài đặt máy in", 0, 0, true),
            new PaperChoice("A3", 297, 420),
            new PaperChoice("A4", 210, 297),
            new PaperChoice("A5", 148, 210),
            new PaperChoice("A6", 105, 148),
            new PaperChoice("Letter", 215.9, 279.4),
            new PaperChoice("Legal", 215.9, 355.6),
            new PaperChoice("Giữ khổ của từng file", 0, 0)
        };
    }

    // Counts and prints Excel, Word and PDF files. Office work goes to hidden Excel and Word instances of our own,
    // started on first use and closed on Dispose, so the user's open Office windows are never touched.
    // Use from one STA thread only.
    internal sealed class FilePrinter : IDisposable
    {
        internal static readonly string[] ExcelTypes = { ".xls", ".xlsx", ".xlsm", ".xlsb" };
        internal static readonly string[] WordTypes = { ".doc", ".docx", ".docm" };
        private const string WrongPassword = "\u0001v-tool"; // a password-protected file then fails at once instead of asking

        private readonly string _printer;
        private readonly PaperChoice _paper;
        private dynamic _excel, _word;
        private string _excelPrinter;
        private JobWatch _jobs;
        private bool _excelMapsPaper, _wordMapsPaper; // the user's own setting, put back before Office quits and saves it
        private PaperSize _paperSize; // the printer's entry for _paper
        private string _paperMissing;

        internal FilePrinter(string printer, PaperChoice paper)
        {
            _printer = printer;
            _paper = paper.ForPrinter(printer);
            MessageFilter.Register();
        }

        // For SavePdf only: no printer chosen, each file keeps its own paper size.
        internal FilePrinter() : this(null, PaperChoice.All[PaperChoice.All.Length - 1]) { }

        // Saves an Excel (every visible sheet) or Word file as a PDF at target.
        internal void SavePdf(string path, string target)
        {
            bool excel = IsExcel(path);
            try
            {
                // Office's "scale content for A4 or Letter" turns A4 into Letter (content shrunk) when the printer's default paper
                // is Letter, e.g. Microsoft Print to PDF; a PDF keeps the file's own paper, so it is off while exporting.
                if (excel)
                {
                    dynamic app = Excel;
                    bool mapped = app.MapPaperSize;
                    if (mapped) app.MapPaperSize = false;
                    try
                    {
                        dynamic book = OpenBook(app, path);
                        try { book.ExportAsFixedFormat(Type: 0, Filename: target, OpenAfterPublish: false); } // xlTypePDF
                        finally { try { book.Close(false); } catch (COMException) { } }
                    }
                    finally { if (mapped) try { app.MapPaperSize = true; } catch (COMException) { } } // the user's setting, saved when Excel quits
                    return;
                }
                dynamic word = Word;
                bool wordMapped = word.Options.MapPaperSize;
                if (wordMapped) word.Options.MapPaperSize = false;
                try
                {
                    dynamic doc = word.Documents.Open(FileName: path, ConfirmConversions: false, ReadOnly: true, AddToRecentFiles: false,
                        PasswordDocument: WrongPassword, NoEncodingDialog: true, Visible: false);
                    try { doc.ExportAsFixedFormat(OutputFileName: target, ExportFormat: 17, OpenAfterExport: false); } // wdExportFormatPDF
                    finally { try { doc.Close(SaveChanges: 0); } catch (COMException) { } }
                }
                finally { if (wordMapped) try { word.Options.MapPaperSize = true; } catch (COMException) { } }
            }
            catch (COMException ex)
            {
                if (IsGone(ex)) Forget(excel);
                if (PrinterSettings.InstalledPrinters.Count == 0) // Office lays out pages through a printer driver
                    throw new InvalidOperationException("Máy chưa có máy in nào: Office cần ít nhất một máy in (kể cả máy in ảo Microsoft Print to PDF) để xuất PDF.", ex);
                throw new InvalidOperationException(Explain(ex), ex);
            }
        }

        // Looked up once; a printer without this size fails every file with the same plain message.
        private PaperSize Paper
        {
            get
            {
                if (_paperSize == null && _paperMissing == null)
                {
                    try { _paperSize = _paper.FindOn(new PrinterSettings { PrinterName = _printer }); }
                    catch (Exception) { }
                    if (_paperSize == null) _paperMissing = "Máy in " + _printer + " không có khổ giấy " + _paper.Name + ".";
                }
                if (_paperMissing != null) throw new InvalidOperationException(_paperMissing);
                return _paperSize;
            }
        }

        internal static bool IsExcel(string path) { return Array.IndexOf(ExcelTypes, Path.GetExtension(path).ToLowerInvariant()) >= 0; }
        internal static bool IsPdf(string path) { return Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase); }
        internal static bool IsSupported(string path)
        {
            return IsExcel(path) || IsPdf(path) || Array.IndexOf(WordTypes, Path.GetExtension(path).ToLowerInvariant()) >= 0;
        }

        internal int CountPages(string path) { return Run(path, null, -1, null, null); }

        // Visible sheets of the last Excel file read, also those OnlySheets leaves out; 0 after a Word or PDF file.
        internal int Sheets;

        // Excel only: the visible sheets to print, counted from 1 as the tabs show them; null prints them all.
        internal HashSet<int> OnlySheets;

        // The pages to print in every file, counted from 1 through the printout (after OnlySheets); null prints them all.
        internal HashSet<int> OnlyPages;

        // Tests only: print into numbered PDFs here (with "Microsoft Print to PDF") instead of Windows asking where to save.
        internal string OutputFolder = null; // set by tests/batch-print-check.ps1 through reflection
        private int _outputs;
        private object NextOutput() { return OutputFolder == null ? Type.Missing : Path.Combine(OutputFolder, ++_outputs + ".pdf"); }

        // "3", "1,3-5" or blank (all, null). False when the text is not such a list.
        internal static bool TryParseNumbers(string text, out HashSet<int> numbers)
        {
            numbers = null;
            if (string.IsNullOrWhiteSpace(text)) return true;
            var chosen = new HashSet<int>();
            foreach (string part in text.Split(',', ';'))
            {
                string[] ends = part.Split('-');
                int from, to;
                if (ends.Length > 2 || !int.TryParse(ends[0].Trim(), out from) || from < 1) return false;
                if (ends.Length == 1) to = from;
                else if (!int.TryParse(ends[1].Trim(), out to) || to < from || to - from > 10000) return false;
                for (int i = from; i <= to; i++) chosen.Add(i);
            }
            numbers = chosen;
            return true;
        }

        // How many of a file's total pages get printed.
        internal static int Chosen(HashSet<int> only, int total)
        {
            if (only == null) return total;
            int count = 0;
            foreach (int page in only) if (page <= total) count++;
            return count;
        }

        // The chosen pages as from-to runs, in order: {1,2,3,5} of 10 pages is 1-3 and 5-5.
        internal static List<int[]> Runs(HashSet<int> only, int total)
        {
            var runs = new List<int[]>();
            for (int page = 1; page <= total; page++)
            {
                if (only != null && !only.Contains(page)) continue;
                if (runs.Count > 0 && runs[runs.Count - 1][1] == page - 1) runs[runs.Count - 1][1] = page;
                else runs.Add(new[] { page, page });
            }
            return runs;
        }

        // Returns the pages in one copy; 0 means the file had nothing to print and was skipped.
        // knownPages (from CountPages, or -1) saves counting the pages again, which costs Excel a layout pass.
        internal int Print(string path, PrintOptions options, int knownPages, Action<string> status, CancellationToken cancel)
        {
            if (_jobs == null) _jobs = new JobWatch(_printer);
            _jobs.Reset();
            int pages = Run(path, options, knownPages, status, cancel);
            // E.g. "Microsoft Print to PDF" asked where to save and the user cancelled: Office reports no error.
            if (pages > 0 && !_jobs.JobAdded(3000)) throw new PrintNotSentException();
            return pages;
        }

        private int Run(string path, PrintOptions options, int knownPages, Action<string> status, CancellationToken? cancel)
        {
            Sheets = 0;
            if (IsPdf(path)) return options == null ? PdfFile.CountPages(path) : PdfFile.Print(path, _printer, _paper.KeepFile ? null : Paper, options, OnlyPages, NextOutput(), status, cancel.Value);
            bool excel = IsExcel(path);
            try { return excel ? RunExcel(path, options, knownPages, status, cancel) : RunWord(path, options, knownPages); }
            catch (COMException ex)
            {
                if (IsGone(ex)) Forget(excel); // Office crashed or was closed: start a fresh one for the next file
                throw new InvalidOperationException(Explain(ex), ex);
            }
        }

        private int RunExcel(string path, PrintOptions options, int knownPages, Action<string> status, CancellationToken? cancel)
        {
            dynamic app = Excel;
            string copy = options != null && options.ChangesPrinter ? DuplexCopy(app, path, options) : null;
            dynamic book = null;
            try
            {
                book = OpenBook(app, copy ?? path);
                // Excel refuses a printer while no workbook is open; doing it per file also stops a printer saved in the file from winning.
                if (_excelPrinter == null) _excelPrinter = SelectExcelPrinter(app, _printer);
                else app.ActivePrinter = _excelPrinter;
                int count = book.Sheets.Count, total = 0, printable = 0;
                var visible = new bool[count + 1];
                var names = new List<object>(); // the sheets to print, for printing just those in one job
                for (int i = 1; i <= count; i++)
                {
                    visible[i] = (int)book.Sheets[i].Visible == -1; // hidden sheets are never printed
                    if (!visible[i]) continue;
                    Sheets++;
                    if (OnlySheets != null && !OnlySheets.Contains(Sheets)) visible[i] = false;
                    else names.Add((string)book.Sheets[i].Name);
                }
                if (names.Count == 0) return 0; // e.g. sheet 3 chosen and this file has 2
                if (!_paper.KeepFile) SetExcelPaper(app, book, visible);
                dynamic chosen = OnlySheets == null ? book : book.Sheets[names.ToArray()];
                if (options != null && !options.SheetPerPaper && knownPages > 0)
                {
                    status("Đang gửi lệnh in…");
                    return PrintExcelPages(chosen, knownPages, options, cancel.Value);
                }
                var pages = new int[count + 1];
                for (int i = 1; i <= count; i++)
                {
                    if (!visible[i]) continue;
                    dynamic sheet = book.Sheets[i];
                    try { sheet.Activate(); } catch (COMException) { } // Excel lays out only the active sheet; the others report 0 pages
                    try { pages[i] = sheet.PageSetup.Pages.Count; }
                    catch (Exception) { pages[i] = 1; } // chart sheets have no page count and print on one page
                    total += pages[i];
                    if (pages[i] > 0) printable++;
                }
                if (options == null || total == 0) return total;

                if (!options.SheetPerPaper)
                {
                    status("Đang in " + printable + " sheet…");
                    return PrintExcelPages(chosen, total, options, cancel.Value);
                }
                // The chosen pages of each sheet, renumbered from its own first page; null = all of it.
                var sheetPages = new HashSet<int>[count + 1];
                if (OnlyPages != null)
                {
                    printable = 0;
                    int before = 0;
                    for (int i = 1; i <= count; i++)
                    {
                        sheetPages[i] = new HashSet<int>();
                        foreach (int page in OnlyPages) if (page > before && page <= before + pages[i]) sheetPages[i].Add(page - before);
                        before += pages[i];
                        if (sheetPages[i].Count == 0) pages[i] = 0; // nothing chosen on this sheet: skipped below
                        else printable++;
                    }
                    if (printable == 0) return 0;
                }
                // One print job per sheet, so in 2-sided mode a sheet never starts on the back of the previous one.
                int rounds = options.Collate ? options.Copies : 1, copiesEach = options.Collate ? 1 : options.Copies;
                for (int round = 1; round <= rounds; round++)
                {
                    int done = 0;
                    for (int i = 1; i <= count; i++)
                    {
                        if (pages[i] == 0) continue;
                        cancel.Value.ThrowIfCancellationRequested();
                        done++;
                        status("Đang in sheet " + done + "/" + printable + (rounds > 1 ? " · bộ " + round + "/" + rounds : "") + ": " + (string)book.Sheets[i].Name);
                        if (sheetPages[i] == null) book.Sheets[i].PrintOut(Copies: copiesEach, Collate: true, PrintToFile: OutputFolder != null, PrToFileName: NextOutput());
                        else foreach (int[] run in Runs(sheetPages[i], pages[i]))
                                book.Sheets[i].PrintOut(From: run[0], To: run[1], Copies: copiesEach, Collate: true, PrintToFile: OutputFolder != null, PrToFileName: NextOutput());
                    }
                }
                return Chosen(OnlyPages, total);
            }
            finally
            {
                if ((object)book != null) try { book.Close(false); } catch (COMException) { } // never hide the real error behind a failed close
                if (copy != null) try { Directory.Delete(Path.GetDirectoryName(copy), true); } catch (Exception) { }
            }
        }

        // Excel prints one from-to range per job, so "1-3,5" is two jobs, sent once per copy when collated.
        // Returns the pages printed in one copy.
        private int PrintExcelPages(dynamic target, int total, PrintOptions options, CancellationToken cancel)
        {
            if (OnlyPages == null)
            {
                target.PrintOut(Copies: options.Copies, Collate: options.Collate, PrintToFile: OutputFolder != null, PrToFileName: NextOutput());
                return total;
            }
            List<int[]> runs = Runs(OnlyPages, total);
            int rounds = options.Collate && runs.Count > 1 ? options.Copies : 1, copiesEach = rounds > 1 ? 1 : options.Copies;
            for (int round = 0; round < rounds; round++)
                foreach (int[] run in runs)
                {
                    cancel.ThrowIfCancellationRequested();
                    target.PrintOut(From: run[0], To: run[1], Copies: copiesEach, Collate: options.Collate, PrintToFile: OutputFolder != null, PrToFileName: NextOutput());
                }
            return Chosen(OnlyPages, total);
        }

        private static dynamic OpenBook(dynamic app, string path)
        {
            return app.Workbooks.Open(Filename: path, UpdateLinks: 0, ReadOnly: true, Password: WrongPassword,
                IgnoreReadOnlyRecommended: true, Notify: false, AddToMru: false);
        }

        // A temp copy (same file name, so the print queue shows it) whose saved printer settings say the chosen mode and tray.
        // .xls keeps them in a binary format, so it is first saved as .xlsx. Null when the file is no zip (password-protected).
        // shortcut: a header/footer with &[Path] prints the temp folder, upgrade if users print file paths in headers.
        private string DuplexCopy(dynamic app, string path, PrintOptions options)
        {
            bool xls = Path.GetExtension(path).Equals(".xls", StringComparison.OrdinalIgnoreCase);
            string dir = Path.Combine(Path.GetTempPath(), "vtool-print-" + Guid.NewGuid().ToString("N"));
            string copy = Path.Combine(dir, Path.GetFileNameWithoutExtension(path) + (xls ? ".xlsx" : Path.GetExtension(path)));
            Directory.CreateDirectory(dir);
            try
            {
                if (xls)
                {
                    dynamic book = OpenBook(app, path);
                    try { book.SaveAs(Filename: copy, FileFormat: 51, AddToMru: false); } // xlOpenXMLWorkbook
                    finally { try { book.Close(false); } catch (COMException) { } }
                }
                else File.Copy(path, copy);
                DuplexOverride.PatchPackage(copy, _printer, options.Sides, options.Tray);
                return copy;
            }
            catch (InvalidDataException) { Directory.Delete(dir, true); return null; }
            catch (Exception) { try { Directory.Delete(dir, true); } catch (Exception) { } throw; }
        }

        // Only in memory: the file is open read-only and never saved.
        private void SetExcelPaper(dynamic app, dynamic book, bool[] visible)
        {
            int id = Paper.RawKind; // the printer's own id for this size, which Excel takes as its PaperSize
            try { app.PrintCommunication = false; } catch (COMException) { } // batch the changes instead of asking the printer per sheet
            try
            {
                for (int i = 1; i < visible.Length; i++)
                {
                    if (!visible[i]) continue;
                    dynamic setup = book.Sheets[i].PageSetup;
                    if ((int)setup.PaperSize != id) setup.PaperSize = id;
                }
                app.PrintCommunication = true;
            }
            catch (COMException)
            {
                try { app.PrintCommunication = true; } catch (COMException) { }
                throw new InvalidOperationException("Máy in không nhận khổ giấy " + _paper.Name + ".");
            }
        }

        private int RunWord(string path, PrintOptions options, int knownPages)
        {
            // No Visible: false here: PrintOut needs a document window. Word itself stays hidden, so nothing shows.
            dynamic doc = Word.Documents.Open(FileName: path, ConfirmConversions: false, ReadOnly: true, AddToRecentFiles: false,
                PasswordDocument: WrongPassword, NoEncodingDialog: true, Visible: options != null); // only printing needs the window
            try
            {
                if (!_paper.KeepFile) SetWordPaper(doc);
                if (options != null && options.Tray != 0) // a tray saved in the document beats the printer's default; in memory only
                {
                    dynamic setup = doc.PageSetup; // every section
                    setup.FirstPageTray = options.Tray;
                    setup.OtherPagesTray = options.Tray;
                }
                if (options != null && OnlyPages != null)
                {
                    int total = knownPages;
                    string list = PlainNumbering(doc) && knownPages > 0 ? PlainPageList(knownPages) : PageListFromCopy(path, ref total);
                    if (list.Length == 0) return 0;
                    doc.PrintOut(Background: false, Range: 4, Pages: list, // wdPrintRangeOfPages: one job
                        Copies: options.Copies, Collate: options.Collate, PrintToFile: OutputFolder != null, OutputFileName: NextOutput());
                    return Chosen(OnlyPages, total);
                }
                int pages = options != null && knownPages > 0 ? knownPages : (int)doc.ComputeStatistics(2); // wdStatisticPages
                if (options != null && pages > 0)
                    doc.PrintOut(Background: false, Copies: options.Copies, Collate: options.Collate, PrintToFile: OutputFolder != null, OutputFileName: NextOutput());
                return pages;
            }
            finally { try { doc.Close(SaveChanges: 0); } catch (COMException) { } }
        }

        // Asking Word where a page is (GoTo, Information) can change how it then prints that document: seen dropping the
        // empty line a page break leaves at the top of the next page, which pushed a form up and onto the wrong page.
        // So the document printed is never asked. Word reads "3" as the page whose number shows 3: with numbering that
        // never restarts that is the 3rd page; else a temporary copy is asked for "p<shown number>s<section>".
        private static bool PlainNumbering(dynamic doc)
        {
            int count = doc.Sections.Count;
            for (int i = 1; i <= count; i++)
            {
                dynamic numbers = doc.Sections[i].Headers[1].PageNumbers; // wdHeaderFooterPrimary
                if ((bool)numbers.RestartNumberingAtSection && (i > 1 || (int)numbers.StartingNumber != 1)) return false;
            }
            return true;
        }

        private string PlainPageList(int total)
        {
            var parts = new List<string>();
            foreach (int[] run in Runs(OnlyPages, total)) parts.Add(run[0] + "-" + run[1]);
            return string.Join(",", parts);
        }

        // total: the pages of the file, or 0 or less to count them on the copy.
        private string PageListFromCopy(string path, ref int total)
        {
            string dir = Path.Combine(Path.GetTempPath(), "vtool-pages-" + Guid.NewGuid().ToString("N"));
            string copy = Path.Combine(dir, Path.GetFileName(path));
            Directory.CreateDirectory(dir);
            dynamic doc = null;
            try
            {
                File.Copy(path, copy);
                doc = Word.Documents.Open(FileName: copy, ConfirmConversions: false, ReadOnly: true, AddToRecentFiles: false,
                    PasswordDocument: WrongPassword, NoEncodingDialog: true, Visible: true); // without a window Word lays out (and GoTo) differently, once crashing
                if (!_paper.KeepFile) SetWordPaper(doc); // laid out like the one printed
                if (total <= 0) total = (int)doc.ComputeStatistics(2); // wdStatisticPages
                var parts = new List<string>();
                foreach (int[] run in Runs(OnlyPages, total)) parts.Add(WordPage(doc, run[0]) + "-" + WordPage(doc, run[1]));
                return string.Join(",", parts);
            }
            finally
            {
                if ((object)doc != null) try { doc.Close(SaveChanges: 0); } catch (COMException) { }
                try { Directory.Delete(dir, true); } catch (Exception) { }
            }
        }

        private static string WordPage(dynamic doc, int page)
        {
            dynamic at = doc.GoTo(What: 1, Which: 1, Count: page); // wdGoToPage, wdGoToAbsolute
            return "p" + (int)at.Information(1) + "s" + (int)at.Information(2); // wdActiveEndAdjustedPageNumber, wdActiveEndSectionNumber
        }

        // Word has no paper id for A6 (or the printer's own sizes), so every section gets the size itself (in points),
        // keeping its orientation; Word then prints on the printer's paper of that size. In memory only, never saved.
        private void SetWordPaper(dynamic doc)
        {
            PaperSize unused = Paper; // fails plainly when the printer has no such paper
            float width = (float)(_paper.WidthMm * 72 / 25.4), height = (float)(_paper.HeightMm * 72 / 25.4);
            try
            {
                int count = doc.Sections.Count;
                for (int i = 1; i <= count; i++)
                {
                    dynamic setup = doc.Sections[i].PageSetup;
                    bool landscape = (int)setup.Orientation == 1; // wdOrientLandscape
                    float wantWidth = landscape ? height : width, wantHeight = landscape ? width : height;
                    // Already that size: leave it, since Word refuses any resize of some layouts (columns of unequal width).
                    if (Math.Abs((float)setup.PageWidth - wantWidth) < 2 && Math.Abs((float)setup.PageHeight - wantHeight) < 2) continue;
                    setup.PageWidth = wantWidth;
                    setup.PageHeight = wantHeight;
                }
            }
            catch (COMException ex)
            {
                throw new InvalidOperationException("Word không đổi được sang khổ " + _paper.Name + " (" + ex.Message.Trim()
                    + "). Chọn khổ giấy «Giữ khổ của từng file» để in file này.", ex);
            }
        }

        // Explorer hands a file the user opens to a running Excel or Word, which can be ours: that Office then shows
        // itself, with our files popping up in it. It is the user's now, so it is left running and a fresh one is used.
        // Ours is never shown, so being visible is the sign (a file of ours left open is not: that one may still be quit).
        private static bool TakenOver(dynamic app)
        {
            try { return (bool)app.Visible; }
            catch (COMException) { return false; } // gone: the next call reports it
        }

        // Leaves the user's settings as found and lets go of the instance without closing it.
        private void HandOver(bool excel)
        {
            try
            {
                if (excel && _excelMapsPaper) _excel.MapPaperSize = true;
                if (!excel && _wordMapsPaper) _word.Options.MapPaperSize = true;
            }
            catch (Exception) { }
            Forget(excel);
        }

        private dynamic Excel
        {
            get
            {
                if (_excel != null && TakenOver(_excel)) HandOver(true);
                if (_excel != null) return _excel;
                _excel = Start("Excel.Application", "Microsoft Excel");
                try
                {
                    _excel.Visible = false;
                    _excel.DisplayAlerts = false;
                    _excel.ScreenUpdating = false;
                    _excel.AskToUpdateLinks = false;
                    _excel.EnableEvents = false;
                    try { _excel.AutomationSecurity = 3; } catch (Exception) { } // msoAutomationSecurityForceDisable: never run macros
                    // Otherwise Office quietly prints A4 on Letter (and back) when the printer's default paper differs.
                    if (!_paper.KeepFile) { _excelMapsPaper = _excel.MapPaperSize; _excel.MapPaperSize = false; }
                }
                catch (Exception) { Quit(true); throw; }
                return _excel;
            }
        }

        private dynamic Word
        {
            get
            {
                if (_word != null && TakenOver(_word)) HandOver(false);
                if (_word != null) return _word;
                _word = Start("Word.Application", "Microsoft Word");
                try
                {
                    _word.Visible = false;
                    _word.DisplayAlerts = 0; // wdAlertsNone
                    try { _word.AutomationSecurity = 3; } catch (Exception) { }
                    _word.Options.PrintBackground = false; // PrintOut returns only once the job is spooled
                    if (!_paper.KeepFile) { _wordMapsPaper = _word.Options.MapPaperSize; _word.Options.MapPaperSize = false; }
                    if (_printer != null) _word.WordBasic.FilePrintSetup(Printer: _printer, DoNotSetAsSysDefault: 1); // unlike ActivePrinter, leaves the Windows default alone
                }
                catch (Exception) { Quit(false); throw; }
                return _word;
            }
        }

        private static object Start(string progId, string product)
        {
            Type type = Type.GetTypeFromProgID(progId);
            if (type == null) throw new InvalidOperationException("Máy chưa cài " + product + ".");
            return Activator.CreateInstance(type);
        }

        // Excel names printers "<name> on <port>", with "on" translated into Office's language.
        private static string SelectExcelPrinter(dynamic app, string printer)
        {
            string current = app.ActivePrinter;
            string defaultName = new PrinterSettings().PrinterName;
            int portStart = current.LastIndexOf(' ') + 1;
            string connector = current.StartsWith(defaultName, StringComparison.OrdinalIgnoreCase) && portStart > defaultName.Length
                ? current.Substring(defaultName.Length, portStart - defaultName.Length)
                : " on ";
            var candidates = new List<string>();
            string port = PortOf(printer);
            if (port != null) candidates.Add(printer + connector + port);
            for (int i = 0; i < 100; i++) candidates.Add(printer + connector + "Ne" + i.ToString("00") + ":");
            foreach (string name in candidates)
            {
                try { app.ActivePrinter = name; return name; }
                catch (COMException) { }
            }
            throw new InvalidOperationException("Excel không chọn được máy in " + printer + ".");
        }

        private static string PortOf(string printer)
        {
            using (RegistryKey devices = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows NT\CurrentVersion\Devices"))
            {
                string value = devices == null ? null : devices.GetValue(printer) as string; // "winspool,Ne01:"
                int comma = value == null ? -1 : value.IndexOf(',');
                return comma < 0 ? null : value.Substring(comma + 1);
            }
        }

        private static bool IsGone(COMException ex)
        {
            uint code = (uint)ex.ErrorCode;
            return code == 0x800706BA || code == 0x800706BE || code == 0x80010108; // server unavailable, call failed, disconnected
        }

        private static string Explain(COMException ex)
        {
            string message = (ex.Message ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
            string lower = message.ToLowerInvariant();
            if (lower.Contains("password") || lower.Contains("mật khẩu")) return "File có đặt mật khẩu mở, không mở được.";
            if (IsGone(ex)) return "Office bị đóng hoặc bị treo giữa chừng (" + message + ")";
            return message.Length == 0 ? "Lỗi Office 0x" + ex.ErrorCode.ToString("X8") : message;
        }

        private void Forget(bool excel)
        {
            // Cast to object: a late-bound call would touch the (maybe dead) Office process just to pick the overload.
            if (excel) { Release((object)_excel); _excel = null; _excelPrinter = null; }
            else { Release((object)_word); _word = null; }
        }

        private static void Release(object app)
        {
            if (app == null) return;
            try { Marshal.FinalReleaseComObject(app); } catch (Exception) { }
        }

        private void Quit(bool excel)
        {
            // Quitting would close the user's own file unsaved.
            dynamic app = excel ? _excel : _word;
            if ((object)app != null && TakenOver(app)) { HandOver(excel); return; }
            try
            {
                if (excel && _excel != null) { if (_excelMapsPaper) _excel.MapPaperSize = true; _excel.Quit(); }
                if (!excel && _word != null) { if (_wordMapsPaper) _word.Options.MapPaperSize = true; _word.Quit(SaveChanges: 0); }
            }
            catch (Exception) { }
            Forget(excel);
        }

        public void Dispose()
        {
            if (_jobs != null) _jobs.Dispose();
            Quit(true);
            Quit(false);
            // Leftover references from late binding keep Office running until they are finalized.
            GC.Collect();
            GC.WaitForPendingFinalizers();
            MessageFilter.Revoke();
        }

        // Office rejects calls while it is busy (RPC_E_CALL_REJECTED); this retries them instead of failing.
        [ComImport, Guid("00000016-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IOleMessageFilter
        {
            [PreserveSig] int HandleInComingCall(int callType, IntPtr caller, int tickCount, IntPtr interfaceInfo);
            [PreserveSig] int RetryRejectedCall(IntPtr callee, int tickCount, int rejectType);
            [PreserveSig] int MessagePending(IntPtr callee, int tickCount, int pendingType);
        }

        private sealed class MessageFilter : IOleMessageFilter
        {
            internal static void Register() { IOleMessageFilter old; CoRegisterMessageFilter(new MessageFilter(), out old); }
            internal static void Revoke() { IOleMessageFilter old; CoRegisterMessageFilter(null, out old); }
            public int HandleInComingCall(int callType, IntPtr caller, int tickCount, IntPtr interfaceInfo) { return 0; }
            public int RetryRejectedCall(IntPtr callee, int tickCount, int rejectType) { return rejectType == 2 && tickCount < 120000 ? 250 : -1; }
            public int MessagePending(IntPtr callee, int tickCount, int pendingType) { return 2; }

            [DllImport("ole32.dll")]
            private static extern int CoRegisterMessageFilter(IOleMessageFilter newFilter, out IOleMessageFilter oldFilter);
        }
    }

    internal sealed class PrintNotSentException : Exception
    {
        internal PrintNotSentException() : base("Lệnh in đã bị hủy, không có gì được gửi tới máy in.") { }
    }

    // Tells whether a job reached the printer's queue, through the spooler's "job added" signal.
    // If the signal cannot be set up (old driver, odd network printer), it answers yes so printing never stops on a guess.
    internal sealed class JobWatch : IDisposable
    {
        private const int PRINTER_CHANGE_ADD_JOB = 0x100;
        private static readonly IntPtr Invalid = new IntPtr(-1);
        private IntPtr _printer, _change = Invalid;

        internal JobWatch(string printer)
        {
            if (OpenPrinter(printer, out _printer, IntPtr.Zero)) _change = FindFirstPrinterChangeNotification(_printer, PRINTER_CHANGE_ADD_JOB, 0, IntPtr.Zero);
        }

        private bool Works { get { return _change != Invalid && _change != IntPtr.Zero; } }

        // Forget jobs added so far (by us or by another program).
        internal void Reset()
        {
            if (!Works) return;
            int changes;
            for (int i = 0; i < 100 && WaitForSingleObject(_change, 0) == 0; i++) FindNextPrinterChangeNotification(_change, out changes, IntPtr.Zero, IntPtr.Zero);
        }

        internal bool JobAdded(int waitMs) { return !Works || WaitForSingleObject(_change, waitMs) == 0; }

        public void Dispose()
        {
            if (Works) FindClosePrinterChangeNotification(_change);
            _change = Invalid;
            if (_printer != IntPtr.Zero) ClosePrinter(_printer);
            _printer = IntPtr.Zero;
        }

        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool OpenPrinter(string name, out IntPtr handle, IntPtr defaults);
        [DllImport("winspool.drv")]
        private static extern bool ClosePrinter(IntPtr handle);
        [DllImport("winspool.drv", SetLastError = true)]
        private static extern IntPtr FindFirstPrinterChangeNotification(IntPtr printer, int filter, int options, IntPtr notifyOptions);
        [DllImport("winspool.drv", SetLastError = true)]
        private static extern bool FindNextPrinterChangeNotification(IntPtr change, out int changes, IntPtr options, IntPtr info);
        [DllImport("winspool.drv")]
        private static extern bool FindClosePrinterChangeNotification(IntPtr change);
        [DllImport("kernel32.dll")]
        private static extern uint WaitForSingleObject(IntPtr handle, int milliseconds);
    }

    // PDFs go through Windows' own PDF engine (Windows.Data.Pdf, Windows 10+), so no PDF reader is needed.
    // It is reached at run time because this project's C# 5 compiler cannot reference WinRT metadata.
    internal static class PdfFile
    {
        private const int RenderDpi = 300;
        private const string WinRt = ", ContentType=WindowsRuntime";
        private const string Bridge = ", System.Runtime.WindowsRuntime, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089";

        internal static int CountPages(string path) { return (int)(uint)Open(path).PageCount; }

        // Each page is drawn as a 300 dpi picture, shrunk or enlarged to fit the paper like "Fit" in a PDF reader.
        // paper: the printer's entry to print on, or null for its default paper.
        // onlyPages: null for every page. output: a file to print into (tests), or Type.Missing.
        internal static int Print(string path, string printer, PaperSize paper, PrintOptions options, HashSet<int> onlyPages, object output, Action<string> status, CancellationToken cancel)
        {
            dynamic doc = Open(path);
            var chosen = new List<int>(); // 0-based page indexes, in order
            foreach (int[] run in FilePrinter.Runs(onlyPages, (int)(uint)doc.PageCount))
                for (int page = run[0]; page <= run[1]; page++) chosen.Add(page - 1);
            int count = chosen.Count;
            if (count == 0) return 0;
            int next = 0;
            Image current = null;
            bool stopped = false;
            using (var job = new PrintDocument())
            {
                job.DocumentName = Path.GetFileName(path);
                job.PrintController = new StandardPrintController(); // no "printing page…" window
                job.PrinterSettings.PrinterName = printer;
                job.PrinterSettings.Copies = (short)options.Copies;
                job.PrinterSettings.Collate = options.Collate;
                if (output is string) { job.PrinterSettings.PrintToFile = true; job.PrinterSettings.PrintFileName = (string)output; }
                if (options.Sides == DuplexChoice.OneSided) job.PrinterSettings.Duplex = Duplex.Simplex;
                else if (options.Sides == DuplexChoice.LongEdge) job.PrinterSettings.Duplex = Duplex.Vertical;
                else if (options.Sides == DuplexChoice.ShortEdge) job.PrinterSettings.Duplex = Duplex.Horizontal;
                if (paper != null) job.DefaultPageSettings.PaperSize = paper;
                if (options.Tray != 0)
                    foreach (PaperSource tray in job.PrinterSettings.PaperSources)
                        if (tray.RawKind == options.Tray) job.DefaultPageSettings.PaperSource = tray;
                job.QueryPageSettings += (s, e) =>
                {
                    if (current != null) current.Dispose();
                    current = Render(doc, chosen[next]);
                    e.PageSettings.Landscape = current.Width > current.Height;
                };
                job.PrintPage += (s, e) =>
                {
                    if (cancel.IsCancellationRequested) { stopped = e.Cancel = true; return; }
                    status("Đang in trang " + (next + 1) + "/" + count + (options.Copies > 1 ? " (" + options.Copies + " bản)" : ""));
                    RectangleF area = e.Graphics.VisibleClipBounds; // the printable part of the sheet
                    float scale = Math.Min(area.Width / current.Width, area.Height / current.Height);
                    float width = current.Width * scale, height = current.Height * scale;
                    e.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    e.Graphics.DrawImage(current, area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2, width, height);
                    next++;
                    e.HasMorePages = next < count;
                };
                try { job.Print(); }
                finally { if (current != null) current.Dispose(); }
            }
            if (stopped) throw new OperationCanceledException();
            return count;
        }

        private static dynamic Open(string path)
        {
            Type storageFile = RtType("Windows.Storage.StorageFile, Windows.Storage"), pdf = RtType("Windows.Data.Pdf.PdfDocument, Windows.Data");
            try
            {
                object file = Await(storageFile.GetMethod("GetFileFromPathAsync").Invoke(null, new object[] { path }), storageFile);
                return Await(pdf.GetMethod("LoadFromFileAsync", new[] { storageFile }).Invoke(null, new[] { file }), pdf);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("Không mở được file PDF (có mật khẩu hoặc file hỏng): " + Innermost(ex).Message, ex);
            }
        }

        private static Image Render(dynamic doc, int index)
        {
            dynamic page = doc.GetPage((uint)index);
            dynamic stream = Activator.CreateInstance(RtType("Windows.Storage.Streams.InMemoryRandomAccessStream, Windows.Storage"));
            try
            {
                dynamic options = Activator.CreateInstance(RtType("Windows.Data.Pdf.PdfPageRenderOptions, Windows.Data"));
                double width = page.Size.Width; // in 1/96 inch
                options.DestinationWidth = (uint)Math.Min(width * RenderDpi / 96, 6000);
                Wait(page.RenderToStreamAsync(stream, options));
                stream.Seek(0ul);
                MethodInfo asStream = null;
                foreach (MethodInfo m in Type.GetType("System.IO.WindowsRuntimeStreamExtensions" + Bridge, true).GetMethods())
                    if (m.Name == "AsStreamForRead" && m.GetParameters().Length == 1) asStream = m;
                using (var data = (Stream)asStream.Invoke(null, new object[] { stream }))
                using (Image picture = Image.FromStream(data))
                    return new Bitmap(picture); // FromStream needs its stream alive; the copy does not
            }
            finally
            {
                ((IDisposable)page).Dispose();
                ((IDisposable)stream).Dispose();
            }
        }

        private static Type RtType(string name)
        {
            Type type = Type.GetType(name + WinRt);
            if (type == null) throw new InvalidOperationException("Windows này không có bộ đọc PDF (cần Windows 10 trở lên).");
            return type;
        }

        private static object Await(object operation, Type result)
        {
            foreach (MethodInfo m in Type.GetType("System.WindowsRuntimeSystemExtensions" + Bridge, true).GetMethods())
            {
                if (m.Name != "AsTask" || !m.IsGenericMethod || m.GetParameters().Length != 1 || m.GetParameters()[0].ParameterType.Name != "IAsyncOperation`1") continue;
                var task = (Task)m.MakeGenericMethod(result).Invoke(null, new[] { operation });
                task.Wait();
                return task.GetType().GetProperty("Result").GetValue(task, null);
            }
            throw new MissingMethodException("AsTask");
        }

        private static void Wait(object action)
        {
            foreach (MethodInfo m in Type.GetType("System.WindowsRuntimeSystemExtensions" + Bridge, true).GetMethods())
            {
                if (m.Name != "AsTask" || m.IsGenericMethod || m.GetParameters().Length != 1 || m.GetParameters()[0].ParameterType.Name != "IAsyncAction") continue;
                ((Task)m.Invoke(null, new[] { action })).Wait();
                return;
            }
            throw new MissingMethodException("AsTask");
        }

        private static Exception Innermost(Exception ex)
        {
            while (ex.InnerException != null) ex = ex.InnerException;
            return ex;
        }
    }
}
