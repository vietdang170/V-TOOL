using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;

// Text from a picture. Two engines:
// - Tesseract 5 with the Vietnamese model, downloaded on first use (about 18 MB, once) into the app's data folder,
//   so the exe stays small. It reads Vietnamese accents correctly.
// - Windows' own OCR (Windows.Media.Ocr), always there but without a Vietnamese model: the fallback.
// Windows.Media.Ocr is a Windows Runtime API, reached at run time by name, so the build needs no extra references.
namespace VietDang.VTool.Wpf
{
    internal static class TextRecognizer
    {
        private const string Runtime = ", System.Runtime.WindowsRuntime, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089";

        private static Type WinRT(string name) { return Type.GetType(name + ", Windows, ContentType=WindowsRuntime", true); }

        // Language tags Windows can read, e.g. "en-US", "vi-VN".
        internal static string[] Languages()
        {
            var tags = new System.Collections.Generic.List<string>();
            var list = (System.Collections.IEnumerable)WinRT("Windows.Media.Ocr.OcrEngine").GetProperty("AvailableRecognizerLanguages").GetValue(null, null);
            foreach (object language in list) tags.Add((string)language.GetType().GetProperty("LanguageTag").GetValue(language, null));
            return tags.ToArray();
        }

        // Reads the picture (call off the UI thread: it takes up to a second). Lines are kept as lines.
        // language: the engine used ("vi" for Tesseract Vietnamese, else Windows' language tag).
        // progress (optional, called from a worker thread): 0–100, or -1 when the engine cannot tell (Windows OCR).
        internal static string Read(Bitmap picture, out string language, Action<int> progress = null)
        {
            if (TesseractReady)
            {
                try { language = "vi"; return ReadTesseract(picture, progress); }
                catch (DllNotFoundException) { } // e.g. no Visual C++ 2015–2022 runtime: fall back to Windows OCR
                catch (BadImageFormatException) { }
                catch (EntryPointNotFoundException) { }
            }
            if (progress != null) progress(-1);
            return ReadWindows(picture, out language);
        }

        // ---- Tesseract (Vietnamese) -----------------------------------------------------------------------
        // Pinned downloads, checked by SHA-256: the Tesseract 5.2.0 NuGet package (native DLLs, Apache-2.0) and the
        // Vietnamese "best" model from the tessdata_best 4.1.0 tag (Apache-2.0). Each has backup links serving the same bytes.
        private static readonly string[] PackageUrls =
        {
            "https://api.nuget.org/v3-flatcontainer/tesseract/5.2.0/tesseract.5.2.0.nupkg",
            "https://www.nuget.org/api/v2/package/Tesseract/5.2.0"
        };
        private const string PackageHash = "202d82fc7c7d8384df7da57206d5e1f456ccdabd648c46e67cdfaa3a911d4795";
        private static readonly string[] ModelUrls =
        {
            "https://github.com/tesseract-ocr/tessdata_best/raw/4.1.0/vie.traineddata",
            "https://raw.githubusercontent.com/tesseract-ocr/tessdata_best/4.1.0/vie.traineddata",
            "https://cdn.jsdelivr.net/gh/tesseract-ocr/tessdata_best@4.1.0/vie.traineddata"
        };
        private const string ModelHash = "b6b49293d95d0b6dbd8780174627e82c75be957b6f4ed9862155540d6b00bb45";
        internal const string DownloadSize = "18 MB";
        private static readonly string[] Libraries = { "leptonica-1.82.0.dll", "tesseract50.dll" };
        private static readonly object Gate = new object();
        private static IntPtr _api;

        internal static string Folder { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VietDang", "V-TOOL", "ocr"); } }
        private static string BinFolder { get { return Path.Combine(Folder, Environment.Is64BitProcess ? "x64" : "x86"); } }
        private static string DataFolder { get { return Path.Combine(Folder, "tessdata"); } }

        internal static bool TesseractReady
        {
            get { return Libraries.All(l => File.Exists(Path.Combine(BinFolder, l))) && File.Exists(Path.Combine(DataFolder, "vie.traineddata")); }
        }

        // Downloads and installs Tesseract + the Vietnamese model (off the UI thread). progress gets short status text.
        internal static void DownloadTesseract(Action<string> progress)
        {
            Directory.CreateDirectory(BinFolder);
            Directory.CreateDirectory(DataFolder);
            string package = Path.Combine(Folder, "tesseract.nupkg.part"), model = Path.Combine(DataFolder, "vie.traineddata.part");
            try
            {
                Fetch(PackageUrls, package, PackageHash, p => progress("Đang tải bộ đọc chữ (1/2)… " + p + "%"));
                using (var zip = new System.IO.Compression.ZipArchive(File.OpenRead(package), System.IO.Compression.ZipArchiveMode.Read))
                    foreach (string library in Libraries)
                    {
                        string entry = (Environment.Is64BitProcess ? "x64/" : "x86/") + library;
                        var file = zip.GetEntry(entry);
                        if (file == null) throw new InvalidDataException("Gói Tesseract thiếu " + entry + ".");
                        using (Stream input = file.Open())
                        using (FileStream output = File.Create(Path.Combine(BinFolder, library)))
                            input.CopyTo(output);
                    }
                Fetch(ModelUrls, model, ModelHash, p => progress("Đang tải dữ liệu tiếng Việt (2/2)… " + p + "%"));
                string final = Path.Combine(DataFolder, "vie.traineddata");
                if (File.Exists(final)) File.Delete(final);
                File.Move(model, final);
            }
            finally
            {
                foreach (string part in new[] { package, model }) { try { if (File.Exists(part)) File.Delete(part); } catch (IOException) { } }
            }
        }

        // Tries each link in turn; a copy counts only if it matches the pinned SHA-256. If none works, the IOException
        // says why in plain words (the last link's reason).
        private static void Fetch(string[] urls, string path, string sha256, Action<int> percent)
        {
            string reason = null;
            foreach (string url in urls)
            {
                try
                {
                    percent(0);
                    using (var response = Updates.Request(url, "application/octet-stream").GetResponse())
                    using (Stream input = response.GetResponseStream())
                    using (FileStream output = File.Create(path))
                    {
                        long total = response.ContentLength, done = 0;
                        var buffer = new byte[81920];
                        int read, shown = 0;
                        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            output.Write(buffer, 0, read);
                            done += read;
                            int now = total > 0 ? (int)(done * 100 / total) : 0;
                            if (now != shown) percent(shown = now);
                        }
                    }
                    if (string.Equals(Updates.Sha256(path), sha256, StringComparison.OrdinalIgnoreCase)) return;
                    reason = "File trên máy chủ không còn giống bản V-TOOL đã kiểm tra, nên đã bỏ để an toàn.";
                }
                catch (WebException ex) { reason = Explain(ex); }
                catch (IOException ex) { reason = "Kết nối bị ngắt giữa chừng hoặc không ghi được file (" + ex.Message + ")."; }
            }
            throw new IOException(reason);
        }

        private static string Explain(WebException ex)
        {
            var http = ex.Response as HttpWebResponse;
            if (http != null)
            {
                int code = (int)http.StatusCode;
                return code == 404 || code == 410 ? "Link tải không còn tồn tại (lỗi " + code + ")." : "Máy chủ tải đang lỗi (mã " + code + ").";
            }
            switch (ex.Status)
            {
                case WebExceptionStatus.NameResolutionFailure:
                case WebExceptionStatus.ConnectFailure:
                case WebExceptionStatus.ProxyNameResolutionFailure: return "Không kết nối được Internet, hoặc mạng đang chặn trang tải.";
                case WebExceptionStatus.Timeout: return "Mạng quá chậm, hết thời gian chờ.";
                case WebExceptionStatus.TrustFailure:
                case WebExceptionStatus.SecureChannelFailure: return "Không tạo được kết nối an toàn (HTTPS). Hãy kiểm tra giờ của máy, hoặc phần mềm diệt virus/proxy đang chặn.";
                default: return "Lỗi mạng (" + ex.Status + ").";
            }
        }

        // Removes the downloaded engine and model (the tab's "delete" button).
        internal static void DeleteTesseract()
        {
            lock (Gate)
            {
                if (_api != IntPtr.Zero) { TessBaseAPIDelete(_api); _api = IntPtr.Zero; }
                try { Directory.Delete(Folder, true); }
                catch (IOException) { throw new IOException("Bộ đọc chữ đang được dùng. Hãy khởi động lại V-TOOL rồi xóa."); }
                catch (UnauthorizedAccessException) { throw new IOException("Bộ đọc chữ đang được dùng. Hãy khởi động lại V-TOOL rồi xóa."); }
            }
        }

        private static string ReadTesseract(Bitmap picture, Action<int> progress)
        {
            lock (Gate)
            {
                if (_api == IntPtr.Zero)
                {
                    // Load from the data folder by full path; LOAD_WITH_ALTERED_SEARCH_PATH lets tesseract find leptonica.
                    foreach (string library in Libraries)
                        if (LoadLibraryEx(Path.Combine(BinFolder, library), IntPtr.Zero, 8) == IntPtr.Zero)
                            throw new DllNotFoundException(library + " (" + new System.ComponentModel.Win32Exception().Message + ")");
                    IntPtr api = TessBaseAPICreate();
                    if (TessBaseAPIInit3(api, Utf8(DataFolder), Utf8("vie")) != 0) { TessBaseAPIDelete(api); throw new InvalidDataException("Không mở được dữ liệu tiếng Việt."); }
                    _api = api;
                }
                // 8-bit grey, enlarged when small: Tesseract wants text about 20–30 px high.
                int scale = picture.Width < 1600 && picture.Height < 1600 ? 2 : 1;
                using (var image = new Bitmap(picture.Width * scale, picture.Height * scale, PixelFormat.Format32bppArgb))
                {
                    using (Graphics g = Graphics.FromImage(image))
                    {
                        g.Clear(Color.White);
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.DrawImage(picture, 0, 0, image.Width, image.Height);
                    }
                    int w = image.Width, h = image.Height;
                    var grey = new byte[w * h];
                    BitmapData bits = image.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                    try
                    {
                        var row = new byte[w * 4];
                        for (int y = 0; y < h; y++)
                        {
                            System.Runtime.InteropServices.Marshal.Copy(bits.Scan0 + y * bits.Stride, row, 0, row.Length);
                            for (int x = 0; x < w; x++) grey[y * w + x] = (byte)((row[x * 4 + 2] * 299 + row[x * 4 + 1] * 587 + row[x * 4] * 114) / 1000);
                        }
                    }
                    finally { image.UnlockBits(bits); }
                    TessBaseAPISetImage(_api, grey, w, h, 1, w);
                    TessBaseAPISetSourceResolution(_api, 300);
                    // Recognise with a monitor whose percentage is polled for the progress bar.
                    IntPtr monitor = TessMonitorCreate();
                    try
                    {
                        if (progress == null) TessBaseAPIRecognize(_api, monitor);
                        else
                        {
                            // The LSTM engine counts words up to 70% only (the last 30% belongs to the legacy engine's second pass).
                            var poll = new System.Threading.Timer(_ => progress(Math.Min(99, TessMonitorGetProgress(monitor) * 100 / 70)), null, 0, 40);
                            try { TessBaseAPIRecognize(_api, monitor); }
                            finally
                            {
                                using (var stopped = new System.Threading.ManualResetEvent(false)) { poll.Dispose(stopped); stopped.WaitOne(); }
                            }
                            progress(100);
                        }
                    }
                    finally { TessMonitorDelete(monitor); }
                    IntPtr text = TessBaseAPIGetUTF8Text(_api);
                    try
                    {
                        int length = 0;
                        while (System.Runtime.InteropServices.Marshal.ReadByte(text, length) != 0) length++;
                        var bytes = new byte[length];
                        System.Runtime.InteropServices.Marshal.Copy(text, bytes, 0, length);
                        return Encoding.UTF8.GetString(bytes).Replace("\n", "\r\n").Trim();
                    }
                    finally { TessDeleteText(text); }
                }
            }
        }

        private static byte[] Utf8(string text) { return Encoding.UTF8.GetBytes(text + "\0"); }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibraryEx(string path, IntPtr file, int flags);
        [System.Runtime.InteropServices.DllImport("tesseract50.dll")] private static extern IntPtr TessBaseAPICreate();
        [System.Runtime.InteropServices.DllImport("tesseract50.dll")] private static extern int TessBaseAPIInit3(IntPtr api, byte[] dataPath, byte[] language);
        [System.Runtime.InteropServices.DllImport("tesseract50.dll")] private static extern void TessBaseAPISetImage(IntPtr api, byte[] data, int width, int height, int bytesPerPixel, int bytesPerLine);
        [System.Runtime.InteropServices.DllImport("tesseract50.dll")] private static extern void TessBaseAPISetSourceResolution(IntPtr api, int ppi);
        [System.Runtime.InteropServices.DllImport("tesseract50.dll")] private static extern IntPtr TessBaseAPIGetUTF8Text(IntPtr api);
        [System.Runtime.InteropServices.DllImport("tesseract50.dll")] private static extern void TessDeleteText(IntPtr text);
        [System.Runtime.InteropServices.DllImport("tesseract50.dll")] private static extern void TessBaseAPIDelete(IntPtr api);
        [System.Runtime.InteropServices.DllImport("tesseract50.dll")] private static extern IntPtr TessMonitorCreate();
        [System.Runtime.InteropServices.DllImport("tesseract50.dll")] private static extern void TessMonitorDelete(IntPtr monitor);
        [System.Runtime.InteropServices.DllImport("tesseract50.dll")] private static extern int TessMonitorGetProgress(IntPtr monitor);
        [System.Runtime.InteropServices.DllImport("tesseract50.dll")] private static extern int TessBaseAPIRecognize(IntPtr api, IntPtr monitor);

        // ---- Windows OCR (fallback) -----------------------------------------------------------------------
        private static string ReadWindows(Bitmap picture, out string language)
        {
            Type engineType = WinRT("Windows.Media.Ocr.OcrEngine");
            object engine = null;
            // Vietnamese first when its pack is installed, else the user's Windows languages.
            if (Languages().Any(t => t.StartsWith("vi", StringComparison.OrdinalIgnoreCase)))
            {
                object vietnamese = Activator.CreateInstance(WinRT("Windows.Globalization.Language"), "vi");
                engine = engineType.GetMethod("TryCreateFromLanguage").Invoke(null, new[] { vietnamese });
            }
            if (engine == null) engine = engineType.GetMethod("TryCreateFromUserProfileLanguages").Invoke(null, null);
            if (engine == null) throw new NotSupportedException("Windows chưa có gói nhận dạng chữ (OCR) nào.");
            object recognizer = engine.GetType().GetProperty("RecognizerLanguage").GetValue(engine, null);
            language = (string)recognizer.GetType().GetProperty("LanguageTag").GetValue(recognizer, null);

            // Small text reads better enlarged; the engine accepts up to 10,000 px.
            int scale = picture.Width < 1200 && picture.Height < 1200 ? 2 : 1;
            using (var image = new Bitmap(picture.Width * scale, picture.Height * scale, PixelFormat.Format32bppArgb))
            using (var png = new MemoryStream())
            {
                using (Graphics g = Graphics.FromImage(image))
                {
                    g.Clear(Color.White);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(picture, 0, 0, image.Width, image.Height);
                }
                image.Save(png, ImageFormat.Png);
                png.Position = 0;
                Type streams = Type.GetType("System.IO.WindowsRuntimeStreamExtensions" + Runtime, true);
                object stream = streams.GetMethod("AsRandomAccessStream").Invoke(null, new object[] { png });
                Type decoderType = WinRT("Windows.Graphics.Imaging.BitmapDecoder");
                object decoder = Await(decoderType.GetMethods().First(m => m.Name == "CreateAsync" && m.GetParameters().Length == 1), null, stream);
                object bitmap = Await(decoderType.GetMethods().First(m => m.Name == "GetSoftwareBitmapAsync" && m.GetParameters().Length == 0), decoder);
                object result = Await(engineType.GetMethod("RecognizeAsync"), engine, bitmap);

                var text = new StringBuilder();
                foreach (object line in (System.Collections.IEnumerable)result.GetType().GetProperty("Lines").GetValue(result, null))
                    text.AppendLine((string)line.GetType().GetProperty("Text").GetValue(line, null));
                return text.ToString().TrimEnd();
            }
        }

        // Runs a Windows Runtime async call and waits for its result.
        private static object Await(MethodInfo call, object target, params object[] args)
        {
            object operation = call.Invoke(target, args);
            Type extensions = Type.GetType("System.WindowsRuntimeSystemExtensions" + Runtime, true);
            MethodInfo asTask = extensions.GetMethods()
                .First(m => m.Name == "AsTask" && m.IsGenericMethod && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType.Name.StartsWith("IAsyncOperation`"))
                .MakeGenericMethod(call.ReturnType.GetGenericArguments()[0]);
            var task = (Task)asTask.Invoke(null, new[] { operation });
            task.Wait();
            return task.GetType().GetProperty("Result").GetValue(task, null);
        }
    }
}
