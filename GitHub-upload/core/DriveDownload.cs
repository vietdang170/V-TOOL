using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web;

namespace VietDang.VTool
{
    // Owned by the UI thread. Only workers that have already started continue after Pause.
    internal sealed class DriveQueue
    {
        internal const int Slots = 3;
        private TaskCompletionSource<bool> _resume;
        internal int WorkerLimit { get; private set; }
        internal bool Paused { get { return _resume != null; } }

        internal DriveQueue(int slots = Slots)
        {
            if (slots < 1 || slots > Slots) throw new ArgumentOutOfRangeException("slots");
            WorkerLimit = slots;
        }

        internal void Pause()
        {
            if (_resume == null) _resume = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        internal void Resume()
        {
            TaskCompletionSource<bool> resume = _resume;
            _resume = null;
            if (resume != null) resume.TrySetResult(true);
        }

        internal async Task Run<T>(IList<T> jobs, Func<T, Task> start, Action onPaused, CancellationToken cancel)
        {
            var active = new List<Task>(WorkerLimit);
            int next = 0;
            while (next < jobs.Count || active.Count > 0)
            {
                while (!cancel.IsCancellationRequested && !Paused && next < jobs.Count && active.Count < WorkerLimit)
                    active.Add(start(jobs[next++]));
                if (active.Count == 0 && (cancel.IsCancellationRequested || next == jobs.Count)) break;
                if (active.Count == 0)
                {
                    TaskCompletionSource<bool> resume = _resume;
                    onPaused();
                    using (cancel.Register(() => resume.TrySetResult(true))) await resume.Task;
                    continue;
                }
                Task[] waiting = active.ToArray();
                if (Paused && next < jobs.Count && !cancel.IsCancellationRequested)
                {
                    Array.Resize(ref waiting, waiting.Length + 1);
                    waiting[waiting.Length - 1] = _resume.Task;
                }
                Task done = await Task.WhenAny(waiting);
                if (active.Remove(done)) await done;
            }
            cancel.ThrowIfCancellationRequested();
        }
    }

    internal sealed class DriveItem
    {
        internal string Id, Kind, ResourceKey, Name, Problem, MimeType;
        internal readonly List<DriveItem> Children = new List<DriveItem>();
        internal bool IsFolder { get { return Kind == "folder"; } }

        internal string IconType
        {
            get
            {
                if (MimeType != null) return MimeType;
                switch (Kind)
                {
                    case "folder": return "application/vnd.google-apps.folder";
                    case "spreadsheets": return "application/vnd.google-apps.spreadsheet";
                    case "drawings": return "application/vnd.google-apps.drawing";
                    case "file":
                        switch (Path.GetExtension(DriveDownload.SafeName(Name)).ToLowerInvariant())
                        {
                            case ".pdf": return "application/pdf";
                            case ".doc": return "application/msword";
                            case ".docx": return "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
                            case ".xls": return "application/vnd.ms-excel";
                            case ".xlsx": return "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
                            case ".ppt": return "application/vnd.ms-powerpoint";
                            case ".pptx": return "application/vnd.openxmlformats-officedocument.presentationml.presentation";
                            case ".png": return "image/png";
                            case ".jpg": case ".jpeg": return "image/jpeg";
                            case ".gif": return "image/gif";
                            case ".webp": case ".bmp": case ".svg": return "image/png";
                            case ".mp4": case ".mkv": case ".avi": case ".mov": return "video/mp4";
                            case ".mp3": case ".wav": case ".flac": return "audio/mpeg";
                            case ".zip": return "application/zip";
                            case ".rar": return "application/x-rar-compressed";
                            case ".7z": return "application/x-7z-compressed";
                            case ".exe": case ".msi": return "application/x-msdownload";
                            case ".txt": case ".ini": case ".log": return "text/plain";
                            case ".csv": return "text/csv";
                            case ".json": return "application/json";
                            case ".xml": return "text/xml";
                        }
                        break;
                    default:
                        if (!string.IsNullOrEmpty(Kind) && Kind != "open") return "application/vnd.google-apps." + Kind;
                        break;
                }
                return "application/octet-stream";
            }
        }

        internal string ExportFormat
        {
            get
            {
                switch (Kind)
                {
                    case "document": return "docx";
                    case "spreadsheets": return "xlsx";
                    case "presentation": return "pptx";
                    case "drawings": return "png";
                    default: return null;
                }
            }
        }

        internal string SaveName
        {
            get
            {
                string format = ExportFormat;
                return format == null || Name.EndsWith("." + format, StringComparison.OrdinalIgnoreCase) ? Name : Name + "." + format;
            }
        }
    }

    internal sealed class DriveDownload
    {
        private const string Drive = "https://drive.google.com";
        private const string Docs = "https://docs.google.com";
        private const string DownloadHost = "https://drive.usercontent.google.com";
        private const string TokenPattern = @"\A[A-Za-z0-9_-]{1,256}\z";
        private const int HtmlLimit = 16 * 1024 * 1024;
        private const string UnreadableFolder = "Không đọc được danh sách thư mục do Drive trả về. Có thể Google đã đổi cách hiển thị.";
        private readonly CookieContainer _cookies = new CookieContainer();
        private readonly CancellationToken _cancel;
        private static readonly object SaveNameLock = new object();

        internal DriveDownload(CancellationToken cancel) { _cancel = cancel; }

        private sealed class TransferNetworkError : IOException
        {
            internal TransferNetworkError(string message, Exception cause) : base(message, cause) { }
        }

        internal static bool IsTemporary(WebExceptionStatus status)
        {
            return status == WebExceptionStatus.Timeout || status == WebExceptionStatus.ConnectFailure ||
                status == WebExceptionStatus.ConnectionClosed || status == WebExceptionStatus.ReceiveFailure ||
                status == WebExceptionStatus.SendFailure || status == WebExceptionStatus.KeepAliveFailure ||
                status == WebExceptionStatus.NameResolutionFailure || status == WebExceptionStatus.ProxyNameResolutionFailure;
        }

        internal static IOException ConnectionError(string host, WebExceptionStatus status, int timeout, bool reading = false,
            Exception cause = null)
        {
            string message = status == WebExceptionStatus.Timeout
                ? "Hết thời gian chờ (timeout) khi " + (reading ? "đọc dữ liệu" : "kết nối hoặc chờ phản hồi") + " từ " + host +
                    " sau " + (timeout / 1000) + " giây."
                : (reading ? "Lỗi khi đọc dữ liệu từ " : "Lỗi kết nối tới ") + host + " (" + status + ").";
            return IsTemporary(status) ? new TransferNetworkError(message, cause) : new IOException(message, cause);
        }

        internal static DriveItem ParseLink(string text)
        {
            Uri uri;
            if (!Uri.TryCreate(text.Trim(), UriKind.Absolute, out uri) || uri.Scheme != "https" ||
                !uri.IsDefaultPort || uri.UserInfo.Length != 0) return null;

            var query = HttpUtility.ParseQueryString(uri.Query);
            string id = null, kind = null;
            if (uri.Host == "drive.google.com")
            {
                Match path = Regex.Match(uri.AbsolutePath, @"^/(?:drive/(?:u/\d+/)?folders/|file/(?:u/\d+/)?d/)([^/]+)(?:/|$)");
                if (path.Success)
                {
                    id = path.Groups[1].Value;
                    kind = uri.AbsolutePath.StartsWith("/file/", StringComparison.Ordinal) ? "file" : "folder";
                }
                else if (uri.AbsolutePath == "/open" || uri.AbsolutePath == "/uc" || uri.AbsolutePath == "/embeddedfolderview")
                {
                    id = query["id"];
                    kind = uri.AbsolutePath == "/open" ? "open" : uri.AbsolutePath == "/uc" ? "file" : "folder";
                }
            }
            else if (uri.Host == "docs.google.com")
            {
                Match path = Regex.Match(uri.AbsolutePath, @"^/([a-z]+)/(?:u/\d+/)?d/([^/]+)(?:/|$)");
                if (path.Success)
                {
                    kind = path.Groups[1].Value;
                    id = path.Groups[2].Value;
                    if (kind == "file" || kind == "folder" || kind == "open") return null;
                }
            }
            string key = query["resourcekey"];
            if (id == null || !Regex.IsMatch(id, TokenPattern) || (key != null && !Regex.IsMatch(key, TokenPattern))) return null;
            return new DriveItem { Id = id, Kind = kind, ResourceKey = key, Name = id };
        }

        private static string Key(DriveItem item) { return item.ResourceKey == null ? "" : "&resourcekey=" + item.ResourceKey; }

        private static string Attribute(string html, string name)
        {
            Match match = Regex.Match(html, @"(?:^|\s)" + name + @"\s*=\s*(?:""([^""]*)""|'([^']*)')", RegexOptions.IgnoreCase);
            return match.Success ? WebUtility.HtmlDecode(match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value) : "";
        }

        private static string HtmlText(string text)
        {
            return Regex.Replace(WebUtility.HtmlDecode(Regex.Replace(text, "<[^>]*>", "")), @"[\r\n\t]", " ").Trim();
        }

        // The public embedded folder page lists direct children of one folder at a time.
        internal static void ParseFolder(DriveItem folder, string html)
        {
            Match title = Regex.Match(html, @"<title>\s*(.*?)\s*</title>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            Match list = Regex.Match(html, @"<div\s+class=""flip-entries""[^>]*>", RegexOptions.IgnoreCase);
            if (!title.Success || !list.Success || HtmlText(title.Groups[1].Value).Length == 0) throw PageError(html, UnreadableFolder);
            int start = list.Index + list.Length;
            folder.Name = HtmlText(title.Groups[1].Value);
            string contents = html.Substring(start);
            string[] rows = Regex.Split(contents, @"<div\s+class=""flip-entry""(?=\s|>)");
            if (!Regex.IsMatch(rows[0], @"^\s*(?:</div\s*>|$)") && !string.IsNullOrWhiteSpace(rows[0]))
                folder.Problem = UnreadableFolder;
            if (rows.Length == 1 && !Regex.IsMatch(contents, @"^\s*</div\s*>"))
                throw PageError(html, UnreadableFolder);
            for (int i = 1; i < rows.Length; i++)
            {
                Match anchor = Regex.Match(rows[i], @"<a\b([^>]*)>(.*?)</a>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
                Match name = Regex.Match(anchor.Groups[2].Value, @"<div\s+class=""flip-entry-title""[^>]*>(.*?)</div>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
                string label = HtmlText(name.Groups[1].Value);
                DriveItem child = ParseLink(Attribute(anchor.Groups[1].Value, "href"));
                if (child == null || child.Kind == "open" || label.Length == 0)
                {
                    folder.Children.Add(new DriveItem { Name = label.Length == 0 ? "Mục chưa đọc được" : label, Problem = UnreadableFolder });
                    continue;
                }
                child.Name = label;
                Match icon = Regex.Match(anchor.Groups[2].Value,
                    @"https://drive-thirdparty\.googleusercontent\.com/16/type/([a-z0-9_.+-]+/[a-z0-9_.+-]+)(?=[""\s])", RegexOptions.IgnoreCase);
                if (icon.Success) child.MimeType = icon.Groups[1].Value;
                folder.Children.Add(child);
            }
        }

        internal DriveItem Inspect(string link, Action<string> scanning)
        {
            DriveItem item = ParseLink(link);
            if (item == null) throw new IOException("Hãy dán đường liên kết tệp hoặc thư mục Google Drive.");
            if (item.Kind == "open")
            {
                DriveItem resolved = Read(Drive + "/open?id=" + item.Id + Key(item), response => ParseLink(response.ResponseUri.AbsoluteUri));
                if (resolved == null || resolved.Kind == "open") throw new IOException("Hãy sao chép đường liên kết chia sẻ trực tiếp của tệp hoặc thư mục.");
                if (resolved.ResourceKey == null) resolved.ResourceKey = item.ResourceKey;
                item = resolved;
            }
            if (item.IsFolder)
            {
                ScanFolder(item, new HashSet<string>(StringComparer.Ordinal), scanning);
                return item;
            }

            string view = item.Kind == "file" ? Drive + "/file/d/" + item.Id + "/view?hl=en" :
                Docs + "/" + item.Kind + "/d/" + item.Id + "/edit?hl=en";
            string html = Read(view + Key(item), ReadHtml);
            foreach (Match tag in Regex.Matches(html, @"<meta\b[^>]*>", RegexOptions.IgnoreCase))
            {
                if (Attribute(tag.Value, "property") != "og:title") continue;
                string name = Attribute(tag.Value, "content");
                if (name.Length != 0) item.Name = name;
                break;
            }
            if (item.Name == item.Id)
            {
                Match title = Regex.Match(html, @"<title>(.*?)</title>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
                string name = Regex.Replace(HtmlText(title.Groups[1].Value), @"\s+-\s+Google (?:Drive|Docs|Sheets|Slides|Drawings)$", "");
                if (name.Length != 0 && !Regex.IsMatch(name, @"^(Google|Sign in|[Pp]age|[Ee]rror)\b")) item.Name = name;
            }
            return item;
        }

        private void ScanFolder(DriveItem folder, HashSet<string> ancestry, Action<string> scanning)
        {
            _cancel.ThrowIfCancellationRequested();
            if (ancestry.Count >= 100 || !ancestry.Add(folder.Id))
                throw new IOException("Cây thư mục quá sâu hoặc có lối tắt tạo vòng lặp.");
            try
            {
                scanning(folder.Name == folder.Id ? "Đang đọc thư mục Drive" : "Đang đọc: " + folder.Name);
                string html = Read(Drive + "/embeddedfolderview?hl=en&id=" + folder.Id + Key(folder), ReadHtml);
                ParseFolder(folder, html);
                foreach (DriveItem child in folder.Children)
                {
                    _cancel.ThrowIfCancellationRequested();
                    if (!child.IsFolder) continue;
                    string entryName = child.Name;
                    try { ScanFolder(child, ancestry, scanning); }
                    catch (IOException ex) { child.Problem = ex.Message; }
                    finally { child.Name = entryName; }
                }
            }
            finally { ancestry.Remove(folder.Id); }
        }

        private static bool Allowed(Uri uri)
        {
            return uri.Scheme == "https" && uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
                (uri.Host == "drive.google.com" || uri.Host == "docs.google.com" || uri.Host == "drive.usercontent.google.com" ||
                uri.Host.EndsWith(".googleusercontent.com", StringComparison.Ordinal));
        }

        internal byte[] GetIcon(string mime)
        {
            if (!Regex.IsMatch(mime, @"\A[a-z0-9_.+-]+/[a-z0-9_.+-]+\z", RegexOptions.IgnoreCase)) return null;
            return Read("https://drive-thirdparty.googleusercontent.com/32/type/" + mime, response =>
            {
                if (!response.ContentType.StartsWith("image/png", StringComparison.OrdinalIgnoreCase)) return null;
                using (Stream input = response.GetResponseStream())
                {
                    byte[] data = new byte[16384];
                    int length = 0, count;
                    while (length < data.Length && (count = input.Read(data, length, data.Length - length)) != 0) length += count;
                    if (length < 24 || length == data.Length || data[0] != 137 || data[1] != 80 ||
                        data[16] != 0 || data[17] != 0 || data[18] != 0 || data[19] < 1 || data[19] > 128 ||
                        data[20] != 0 || data[21] != 0 || data[22] != 0 || data[23] < 1 || data[23] > 128) return null;
                    Array.Resize(ref data, length);
                    return data;
                }
            }, 3500);
        }

        private T Read<T>(string address, Func<HttpWebResponse, T> read, int timeout = 20000, string language = "en-US,en;q=0.9")
        {
            Uri uri = new Uri(address);
            for (int i = 0; i < 10; i++)
            {
                _cancel.ThrowIfCancellationRequested();
                if (uri.Host == "accounts.google.com") throw new IOException("Link yêu cầu đăng nhập hoặc tài khoản được cấp quyền.");
                if (!Allowed(uri)) throw new IOException("Drive chuyển sang một địa chỉ tải không được hỗ trợ.");
                HttpWebRequest request = (HttpWebRequest)WebRequest.Create(uri);
                if (request.ServicePoint.ConnectionLimit < DriveQueue.Slots) request.ServicePoint.ConnectionLimit = DriveQueue.Slots;
                request.AllowAutoRedirect = false;
                request.CookieContainer = _cookies;
                request.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome Safari/537.36";
                request.Headers[HttpRequestHeader.AcceptLanguage] = language;
                request.Timeout = timeout;
                request.ReadWriteTimeout = timeout;
                using (_cancel.Register(request.Abort))
                {
                    bool reading = false;
                    try
                    {
                        using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
                        {
                            int status = (int)response.StatusCode;
                            if (status >= 300 && status < 400)
                            {
                                Uri next;
                                if (!Uri.TryCreate(uri, response.Headers["Location"], out next)) throw new IOException("Đường dẫn chuyển hướng của Drive không hợp lệ.");
                                uri = next;
                                continue;
                            }
                            reading = true;
                            return read(response);
                        }
                    }
                    catch (WebException ex)
                    {
                        _cancel.ThrowIfCancellationRequested();
                        using (HttpWebResponse error = ex.Response as HttpWebResponse)
                        {
                            if (error == null) throw ConnectionError(uri.Host, ex.Status, timeout, reading, ex);
                            int status = (int)error.StatusCode;
                            string page = "";
                            try { page = ReadHtml(error); }
                            catch (IOException) { _cancel.ThrowIfCancellationRequested(); }
                            catch (WebException) { _cancel.ThrowIfCancellationRequested(); }
                            IOException diagnostic = PageError(page, "Google Drive trả về lỗi HTTP.", status,
                                error.ResponseUri == null ? uri.Host : error.ResponseUri.Host, error.Headers["Retry-After"]);
                            if (status == 408 || status == 500 || status == 502 || status == 503 || status == 504)
                                throw new TransferNetworkError(diagnostic.Message, ex);
                            throw diagnostic;
                        }
                    }
                }
            }
            throw new IOException("Drive chuyển hướng quá nhiều lần.");
        }

        private static string ReadHtml(HttpWebResponse response)
        {
            using (StreamReader reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
            {
                char[] buffer = new char[8192];
                StringBuilder body = new StringBuilder();
                int count;
                while ((count = reader.Read(buffer, 0, buffer.Length)) != 0)
                {
                    if (body.Length + count > HtmlLimit) throw new IOException("Trang phản hồi của Drive quá lớn để đọc.");
                    body.Append(buffer, 0, count);
                }
                return body.ToString();
            }
        }

        internal static IOException PageError(string html, string fallback, int status = 0, string host = null, string retryAfter = null)
        {
            const RegexOptions options = RegexOptions.Singleline | RegexOptions.IgnoreCase;
            string page = Regex.Replace(html, @"<!--.*?-->|<(script|style|template|noscript)\b[^>]*>.*?</\1\s*>", "", options);
            Match body = Regex.Match(page, @"<body\b[^>]*>(.*?)</body\s*>", options);
            string visible = ErrorText(body.Success ? body.Groups[1].Value : page);
            var captions = new List<string>();
            foreach (Match match in Regex.Matches(page, @"<(?<tag>p|div|h[1-4]|span)\b[^>]*\bclass\s*=\s*[""'][^""']*\b(?:uc-error-caption|uc-error-subcaption|errorMessage|error-message)\b[^""']*[""'][^>]*>(?<text>.*?)</\k<tag>\s*>", options))
            {
                string caption = ErrorText(match.Groups["text"].Value);
                if (caption.Length > 0 && !captions.Contains(caption)) captions.Add(caption);
            }
            string reason = string.Join(Environment.NewLine, captions);
            const string fileQuota = @"too many users have (?:recently )?(?:viewed or downloaded|viewed|downloaded) this file|" +
                @"(?:có )?quá nhiều người dùng (?:gần đây )?đã xem hoặc tải (?:tệp|tập tin) này";
            const string quotaHeading = @"(?:cannot|can't) view or download this file at this time|" +
                @"hiện tại bạn không thể xem hoặc tải (?:tệp|tập tin) này";
            bool explicitQuota = Regex.IsMatch(reason, fileQuota + @"|download quota (?:exceeded for this file|for this file has been exceeded)", options);
            bool visibleQuotaPage = Regex.IsMatch(visible, quotaHeading, options) && Regex.IsMatch(visible, fileQuota, options);
            if ((visibleQuotaPage && !explicitQuota) ||
                (status >= 400 && reason.Length == 0 && visible.Length <= 1200 && !Regex.IsMatch(visible, @"^[{\[]")))
                reason = visible;

            string title = ErrorText(Regex.Match(page, @"<title\b[^>]*>(.*?)</title\s*>", options).Groups[1].Value);
            string message = fallback;
            if (explicitQuota || visibleQuotaPage)
            {
                message = "Giới hạn lượt xem hoặc tải tệp. Có quá nhiều người đã truy cập tệp gần đây.";
                if (Regex.IsMatch(reason, @"up to 24 hours|tối đa 24 giờ", options))
                    message += " Google báo có thể phải chờ tối đa 24 giờ.";
            }
            else if (status == 429)
                message = "Quá nhiều yêu cầu gửi tới Google Drive trong thời gian ngắn.";
            else if (status == 408)
                message = "Yêu cầu tới Google Drive hết thời gian chờ.";
            else if (status == 504)
                message = "Hết thời gian chờ tại máy chủ trung gian (Gateway Timeout).";
            else if (Regex.IsMatch(reason, @"you need (?:permission|access)|access denied|bạn cần (?:có )?quyền truy cập", options) ||
                Regex.IsMatch(title, @"^(?:sign in|request access|đăng nhập|yêu cầu quyền truy cập)(?:\s*[-–].+)?$", options))
                message = "Link yêu cầu đăng nhập hoặc quyền truy cập qua liên kết.";
            else if (Regex.IsMatch(reason, @"download(?:ing|s)? (?:is |are )?(?:disabled|restricted)|owner has prevented|đã tắt tính năng tải xuống", options))
                message = "Chủ sở hữu hoặc tổ chức đã chặn tải tệp.";
            else if (status == 401)
                message = "Google Drive yêu cầu xác thực.";
            else if (status == 403)
                message = "Google Drive từ chối truy cập hoặc tải tệp.";
            else if (status == 404 || status == 410)
                message = "Google Drive không tìm thấy mục hoặc không cung cấp mục qua liên kết này.";
            else if (status >= 500)
                message = "Máy chủ Google Drive trả về lỗi.";

            if (reason.Length > 0)
                message += Environment.NewLine + "Thông báo của Google: " + (reason.Length <= 1200 ? reason : reason.Substring(0, 1200) + "…");
            if (status == 429)
            {
                int seconds;
                DateTimeOffset retryTime;
                if (int.TryParse(retryAfter, NumberStyles.None, CultureInfo.InvariantCulture, out seconds))
                    message += Environment.NewLine + "Máy chủ yêu cầu chờ " + seconds + " giây trước khi thử lại.";
                else if (DateTimeOffset.TryParseExact(retryAfter, "r", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out retryTime))
                    message += Environment.NewLine + "Máy chủ yêu cầu thử lại sau " + retryTime.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture) + ".";
            }
            if (status > 0)
                message += Environment.NewLine + "HTTP " + status + (string.IsNullOrEmpty(host) ? "." : " · " + host);
            return new IOException(message);
        }

        private static string ErrorText(string html)
        {
            return Regex.Replace(HtmlText(Regex.Replace(html, @"<[^>]*>", " ")), @"\s+", " ").Trim();
        }

        internal static string ConfirmationUrl(string html, Uri page, DriveItem item)
        {
            // Follow only Google's public large-file download form for the same file ID.
            Match form = Regex.Match(html, @"<form\b([^>]*)>(.*?)</form>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
            while (form.Success && Attribute(form.Groups[1].Value, "id") != "download-form") form = form.NextMatch();
            Uri target;
            if (!form.Success || !Uri.TryCreate(page, Attribute(form.Groups[1].Value, "action"), out target) ||
                !Allowed(target) || (target.Host != "drive.usercontent.google.com" && target.Host != "drive.google.com") ||
                (target.AbsolutePath != "/download" && target.AbsolutePath != "/uc")) return null;
            var query = HttpUtility.ParseQueryString(target.Query);
            foreach (Match input in Regex.Matches(form.Groups[2].Value, @"<input\b[^>]*>", RegexOptions.IgnoreCase))
            {
                string name = Attribute(input.Value, "name");
                if (Attribute(input.Value, "type") == "hidden" && (name == "id" || name == "confirm" || name == "export" || name == "uuid" || name == "resourcekey"))
                    query[name] = Attribute(input.Value, "value");
            }
            if (query["id"] != item.Id || string.IsNullOrEmpty(query["confirm"])) return null;
            if (item.ResourceKey != null) query["resourcekey"] = item.ResourceKey;
            return new UriBuilder(target) { Query = query.ToString() }.Uri.AbsoluteUri;
        }

        private T ReadDownload<T>(DriveItem item, Func<HttpWebResponse, T> consume, int timeout, bool direct)
        {
            string address = Drive + "/uc?export=download&hl=vi&id=" + item.Id + Key(item);
            if (direct && item.Kind == "file")
                address = DownloadHost + "/download?export=download&hl=vi&id=" + item.Id + Key(item);
            else if (item.Kind == "drawings")
                address = Docs + "/drawings/d/" + item.Id + "/export/png?hl=vi" + Key(item);
            else if (item.ExportFormat != null)
                address = Docs + "/" + item.Kind + "/d/" + item.Id + "/export?format=" + item.ExportFormat + "&hl=vi" + Key(item);

            T result = default(T);
            for (int i = 0; i < 3; i++)
            {
                address = Read(address, response =>
                {
                    if ((int)response.StatusCode == 200 && !string.IsNullOrEmpty(response.Headers["Content-Disposition"]))
                    {
                        result = consume(response);
                        return null;
                    }
                    string html = ReadHtml(response);
                    string next = item.ExportFormat == null ? ConfirmationUrl(html, response.ResponseUri, item) : null;
                    if (next != null && next != address) return next;
                    string fallback = item.Kind != "file" && item.ExportFormat == null
                        ? "Drive chưa cung cấp định dạng tải công khai cho loại tệp Google này."
                        : "Phản hồi không chứa tệp tải và không nêu rõ nguyên nhân.";
                    throw PageError(html, fallback, (int)response.StatusCode, response.ResponseUri.Host, response.Headers["Retry-After"]);
                }, timeout, "vi,en;q=0.8");
                if (address == null) return result;
            }
            throw new IOException("Drive tiếp tục yêu cầu xác nhận tải xuống.");
        }

        internal static string HeaderFileName(string header)
        {
            Match match = Regex.Match(header ?? "", @"(?:^|;)\s*filename\*=UTF-8''([^;]+)", RegexOptions.IgnoreCase);
            if (match.Success) return Uri.UnescapeDataString(match.Groups[1].Value.Trim());
            match = Regex.Match(header ?? "", @"(?:^|;)\s*filename\s*=\s*(?:""([^""]+)""|([^;]+))", RegexOptions.IgnoreCase);
            return match.Success ? (match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value.Trim()) : null;
        }

        internal static string SafeName(string name)
        {
            char[] invalid = Path.GetInvalidFileNameChars();
            StringBuilder clean = new StringBuilder(name.Length);
            foreach (char c in name) clean.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
            string result = clean.ToString().Trim().TrimEnd('.', ' ');
            if (result.Length == 0) result = "_";
            if (Regex.IsMatch(result.Split('.')[0].TrimEnd(), @"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|(?:COM|LPT)[0-9¹²³])$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) result = "_" + result;
            return result;
        }

        internal static string FreePath(string directory, string name, bool folder)
        {
            string safe = SafeName(name);
            string extension = folder ? "" : Path.GetExtension(safe);
            string stem = safe.Substring(0, safe.Length - extension.Length);
            string first = Path.Combine(directory, safe);
            if (!File.Exists(first) && !Directory.Exists(first)) return first;
            for (int i = 1; ; i++)
            {
                string path = Path.Combine(directory, stem + " (" + i + ")" + extension);
                if (!File.Exists(path) && !Directory.Exists(path)) return path;
            }
        }

        internal string Save(DriveItem item, string folder, Action<long, long, double> progress)
        {
            int[] timeouts = { 25000, 40000, 55000 };
            var earlierAttempts = new List<string>();
            for (int i = 0; ; i++)
            {
                _cancel.ThrowIfCancellationRequested();
                int timeout = timeouts[i];
                try { return ReadDownload(item, response => SaveResponse(item, folder, progress, response, timeout), timeout, i % 2 == 1); }
                catch (TransferNetworkError error)
                {
                    _cancel.ThrowIfCancellationRequested();
                    if (i == timeouts.Length - 1) throw WithAttemptHistory(error, earlierAttempts, i + 1);
                    earlierAttempts.Add("Lần " + (i + 1) + ": " + error.Message);
                    if (_cancel.WaitHandle.WaitOne(600 * (i + 1))) _cancel.ThrowIfCancellationRequested();
                    progress(0, -1, 0);
                }
                catch (IOException error)
                {
                    _cancel.ThrowIfCancellationRequested();
                    if (earlierAttempts.Count == 0) throw;
                    throw WithAttemptHistory(error, earlierAttempts, i + 1);
                }
            }
        }

        private static IOException WithAttemptHistory(IOException error, List<string> earlierAttempts, int lastAttempt)
        {
            return new IOException(error.Message + Environment.NewLine + "Lần thử cuối: " + lastAttempt + "." +
                Environment.NewLine + string.Join(Environment.NewLine, earlierAttempts), error);
        }

        private string SaveResponse(DriveItem item, string folder, Action<long, long, double> progress, HttpWebResponse response, int timeout)
        {
                string temporary = Path.Combine(folder, "." + Guid.NewGuid().ToString("N") + ".part");
                long total = response.ContentLength, written = 0;
                Stopwatch clock = Stopwatch.StartNew();
                long lastUpdate = 0;
                try
                {
                    using (Stream input = response.GetResponseStream())
                    using (FileStream output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        byte[] buffer = new byte[128 * 1024];
                        int count;
                        progress(0, total, 0);
                        while ((count = ReadChunk(input, buffer, response.ResponseUri.Host, timeout)) > 0)
                        {
                            _cancel.ThrowIfCancellationRequested();
                            output.Write(buffer, 0, count);
                            written += count;
                            long elapsed = clock.ElapsedMilliseconds;
                            if (elapsed - lastUpdate < 250) continue;
                            progress(written, total, 1000d * written / elapsed);
                            lastUpdate = elapsed;
                        }
                    }
                    _cancel.ThrowIfCancellationRequested();
                    if (total >= 0 && total != written)
                        throw new TransferNetworkError("Kết nối đến " + response.ResponseUri.Host + " kết thúc trước khi nhận đủ dữ liệu.", null);
                    string name = item.SaveName;
                    if (item.ExportFormat == null && (item.Kind != "file" || item.Name == item.Id))
                    {
                        string exported = HeaderFileName(response.Headers["Content-Disposition"]);
                        if (!string.IsNullOrEmpty(exported)) name = exported;
                    }
                    string path;
                    lock (SaveNameLock)
                    {
                        _cancel.ThrowIfCancellationRequested();
                        path = FreePath(folder, name, false);
                        File.Move(temporary, path);
                    }
                    progress(written, total, written / Math.Max(0.001d, clock.Elapsed.TotalSeconds));
                    return path;
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        private int ReadChunk(Stream stream, byte[] buffer, string host, int timeout)
        {
            try { return stream.Read(buffer, 0, buffer.Length); }
            catch (IOException ex)
            {
                _cancel.ThrowIfCancellationRequested();
                for (Exception cause = ex; cause != null; cause = cause.InnerException)
                {
                    var web = cause as WebException;
                    var socket = cause as SocketException;
                    if ((web != null && web.Status == WebExceptionStatus.Timeout) ||
                        (socket != null && socket.SocketErrorCode == SocketError.TimedOut))
                        throw ConnectionError(host, WebExceptionStatus.Timeout, timeout, true, ex);
                }
                throw new TransferNetworkError("Kết nối bị gián đoạn khi đọc dữ liệu từ " + host + ".", ex);
            }
        }
    }
}
