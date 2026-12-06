using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace VietDang.VTool
{
    // Builds one PDF from whole PDF files and pictures. Pages are copied object by object with their content untouched,
    // so text stays text. Written to a temp file as it goes and moved into place by Finish.
    internal sealed class PdfJoin : IDisposable
    {
        internal static readonly string[] ImageTypes = { ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tif", ".tiff" };
        private static readonly Encoding Latin1 = Encoding.GetEncoding(28591); // one byte per char both ways, so binary strings survive

        private readonly string _target, _part;
        private readonly FileStream _out;
        private readonly List<long> _offsets = new List<long> { 0, 0, 0 }; // by object number; 1 = page tree, 2 = catalog
        private readonly List<int> _pages = new List<int>();
        private bool _finished;

        internal PdfJoin(string target)
        {
            _target = target;
            _part = Path.Combine(Path.GetTempPath(), "vtool-pdf-" + Guid.NewGuid().ToString("N") + ".pdf");
            _out = new FileStream(_part, FileMode.Create, FileAccess.Write);
            Write("%PDF-1.7\n%âãÏÓ\n");
        }

        internal static bool IsImage(string path) { return Array.IndexOf(ImageTypes, Path.GetExtension(path).ToLowerInvariant()) >= 0; }

        internal int Pages { get { return _pages.Count; } }

        // Returns the pages added. Everything is read before anything is written, so a broken file adds nothing.
        internal int AddPdf(string path)
        {
            var source = new PdfSource(File.ReadAllBytes(path));
            List<int> pages = source.Pages();
            var order = new List<int>(pages);
            var seen = new HashSet<int>(pages);
            for (int i = 0; i < order.Count; i++) FindRefs(source.Get(order[i]), order, seen);
            var map = new Dictionary<int, int>();
            foreach (int old in order) map[old] = Reserve();
            foreach (int old in order)
            {
                object value = source.Get(old);
                var stream = value as PdfStream;
                if (stream == null) { Emit(map[old], Text(value, map), null); continue; }
                var dict = new Dictionary<string, object>(stream.Dict);
                dict["Length"] = stream.Data.Length.ToString(CultureInfo.InvariantCulture);
                Emit(map[old], Text(dict, map), stream.Data);
            }
            foreach (int page in pages) _pages.Add(map[page]);
            return pages.Count;
        }

        // Each picture (each page of a multi-page TIFF) on an A4 page, turned the way it is wider, never enlarged past its own size.
        internal int AddImage(string path)
        {
            using (Image picture = Image.FromFile(path))
            {
                int frames = 1;
                try { frames = picture.GetFrameCount(FrameDimension.Page); } catch (Exception) { } // GIF and others have no pages
                for (int i = 0; i < frames; i++)
                {
                    if (frames > 1) picture.SelectActiveFrame(FrameDimension.Page, i);
                    AddPicture(picture);
                }
                return frames;
            }
        }

        private void AddPicture(Image picture)
        {
            float dpi = picture.HorizontalResolution > 1 ? picture.HorizontalResolution : 96;
            int width, height;
            byte[] jpeg;
            using (var flat = new Bitmap(picture.Width, picture.Height, PixelFormat.Format24bppRgb))
            {
                using (Graphics g = Graphics.FromImage(flat))
                {
                    g.Clear(Color.White); // transparent parts print as paper
                    g.DrawImage(picture, 0, 0, picture.Width, picture.Height);
                }
                flat.RotateFlip(Upright(picture));
                width = flat.Width;
                height = flat.Height;
                jpeg = Jpeg(flat);
            }
            // The page is the picture's own size (pixels at its dpi), like a scan saved as PDF; 14400 pt is PDF's largest page.
            double scale = Math.Min(72.0 / dpi, Math.Min(14400.0 / width, 14400.0 / height));
            double w = width * scale, h = height * scale, pageWidth = w, pageHeight = h;
            int image = Reserve(), content = Reserve(), page = Reserve();
            Emit(image, "<< /Type /XObject /Subtype /Image /Width " + width + " /Height " + height
                + " /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length " + jpeg.Length + " >>", jpeg);
            byte[] draw = Latin1.GetBytes("q " + N(w) + " 0 0 " + N(h) + " " + N((pageWidth - w) / 2) + " " + N((pageHeight - h) / 2) + " cm /Im0 Do Q");
            Emit(content, "<< /Length " + draw.Length + " >>", draw);
            Emit(page, "<< /Type /Page /Parent 1 0 R /MediaBox [0 0 " + N(pageWidth) + " " + N(pageHeight) + "] /Resources << /XObject << /Im0 "
                + image + " 0 R >> >> /Contents " + content + " 0 R >>", null);
            _pages.Add(page);
        }

        // Phone photos are stored sideways with an EXIF note saying how to turn them.
        private static RotateFlipType Upright(Image picture)
        {
            try
            {
                if (Array.IndexOf(picture.PropertyIdList, 0x0112) < 0) return RotateFlipType.RotateNoneFlipNone;
                switch (BitConverter.ToUInt16(picture.GetPropertyItem(0x0112).Value, 0))
                {
                    case 2: return RotateFlipType.RotateNoneFlipX;
                    case 3: return RotateFlipType.Rotate180FlipNone;
                    case 4: return RotateFlipType.Rotate180FlipX;
                    case 5: return RotateFlipType.Rotate90FlipX;
                    case 6: return RotateFlipType.Rotate90FlipNone;
                    case 7: return RotateFlipType.Rotate270FlipX;
                    case 8: return RotateFlipType.Rotate270FlipNone;
                }
            }
            catch (Exception) { }
            return RotateFlipType.RotateNoneFlipNone;
        }

        private static byte[] Jpeg(Bitmap bitmap)
        {
            ImageCodecInfo codec = Array.Find(ImageCodecInfo.GetImageEncoders(), c => c.FormatID == ImageFormat.Jpeg.Guid);
            using (var parameters = new EncoderParameters(1))
            using (var data = new MemoryStream())
            {
                parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 90L);
                bitmap.Save(data, codec, parameters);
                return data.ToArray();
            }
        }

        private static string N(double value) { return value.ToString("0.##", CultureInfo.InvariantCulture); }

        // Writes the page tree, catalog and cross-reference table, then puts the file in place (replacing one the user chose to overwrite).
        internal void Finish()
        {
            if (_pages.Count == 0) throw new InvalidOperationException("Không có trang nào để lưu.");
            var kids = new StringBuilder();
            foreach (int page in _pages) kids.Append(page).Append(" 0 R ");
            Emit(1, "<< /Type /Pages /Count " + _pages.Count + " /Kids [" + kids + "] >>", null);
            Emit(2, "<< /Type /Catalog /Pages 1 0 R >>", null);
            long xref = _out.Position;
            var table = new StringBuilder("xref\n0 " + _offsets.Count + "\n0000000000 65535 f \n");
            for (int i = 1; i < _offsets.Count; i++) table.Append(_offsets[i].ToString("D10", CultureInfo.InvariantCulture)).Append(" 00000 n \n");
            table.Append("trailer\n<< /Size " + _offsets.Count + " /Root 2 0 R >>\nstartxref\n" + xref + "\n%%EOF\n");
            Write(table.ToString());
            _out.Dispose();
            File.Copy(_part, _target, true);
            _finished = true;
            try { File.Delete(_part); } catch (Exception) { }
        }

        public void Dispose()
        {
            _out.Dispose();
            if (!_finished) try { File.Delete(_part); } catch (Exception) { }
        }

        private int Reserve() { _offsets.Add(0); return _offsets.Count - 1; }

        private void Emit(int number, string head, byte[] data)
        {
            _offsets[number] = _out.Position;
            Write(number + " 0 obj\n" + head);
            if (data != null)
            {
                Write("\nstream\n");
                _out.Write(data, 0, data.Length);
                Write("\nendstream");
            }
            Write("\nendobj\n");
        }

        private void Write(string text)
        {
            byte[] bytes = Latin1.GetBytes(text);
            _out.Write(bytes, 0, bytes.Length);
        }

        private static void FindRefs(object value, List<int> order, HashSet<int> seen)
        {
            var reference = value as Ref;
            if (reference != null) { if (reference.Num > 0 && seen.Add(reference.Num)) order.Add(reference.Num); return; }
            var stream = value as PdfStream;
            if (stream != null) value = stream.Dict;
            var list = value as List<object>;
            if (list != null) { foreach (object item in list) FindRefs(item, order, seen); return; }
            var dict = value as Dictionary<string, object>;
            if (dict != null) foreach (object item in dict.Values) FindRefs(item, order, seen);
        }

        // The object as PDF text, with references renumbered for the output file.
        private static string Text(object value, Dictionary<int, int> map)
        {
            var text = new StringBuilder();
            Put(text, value, map);
            return text.ToString();
        }

        private static void Put(StringBuilder text, object value, Dictionary<int, int> map)
        {
            var reference = value as Ref;
            if (reference != null) { text.Append(reference.Num == 0 ? 1 : map[reference.Num]).Append(" 0 R"); return; }
            var list = value as List<object>;
            if (list != null)
            {
                text.Append('[');
                foreach (object item in list) { Put(text, item, map); text.Append(' '); }
                text.Append(']');
                return;
            }
            var dict = value as Dictionary<string, object>;
            if (dict != null)
            {
                text.Append("<<");
                foreach (KeyValuePair<string, object> pair in dict) { text.Append('/').Append(pair.Key).Append(' '); Put(text, pair.Value, map); text.Append('\n'); }
                text.Append(">>");
                return;
            }
            text.Append(value == null ? "null" : (string)value);
        }

        private static Exception Broken() { return new InvalidDataException("File PDF bị hỏng hoặc có dạng chưa hỗ trợ."); }

        // Atoms (names, numbers, strings, true/false/null) stay as their raw text, so they are written back byte for byte.
        private sealed class Ref
        {
            internal readonly int Num; // 0: the output's page tree
            internal Ref(int num) { Num = num; }
        }

        private sealed class PdfStream
        {
            internal readonly Dictionary<string, object> Dict;
            internal readonly byte[] Data; // still encoded
            internal PdfStream(Dictionary<string, object> dict, byte[] data) { Dict = dict; Data = data; }
        }

        private sealed class Lexer
        {
            internal readonly byte[] D;
            internal int Pos;
            internal Lexer(byte[] data, int pos) { D = data; Pos = pos; }

            private static bool Space(int c) { return c == 0 || c == 9 || c == 10 || c == 12 || c == 13 || c == 32; }
            private static bool Regular(int c) { return !Space(c) && "()<>[]{}/%".IndexOf((char)c) < 0; }

            internal void Skip()
            {
                while (Pos < D.Length)
                {
                    if (Space(D[Pos])) Pos++;
                    else if (D[Pos] == '%') while (Pos < D.Length && D[Pos] != 10 && D[Pos] != 13) Pos++;
                    else break;
                }
            }

            // True, and moved past it, when the next word is this keyword.
            internal bool Take(string word)
            {
                Skip();
                if (Pos + word.Length > D.Length) return false;
                for (int i = 0; i < word.Length; i++) if (D[Pos + i] != word[i]) return false;
                if (Pos + word.Length < D.Length && Regular(D[Pos + word.Length])) return false;
                Pos += word.Length;
                return true;
            }

            internal int Int()
            {
                var word = Read() as string;
                int value;
                if (word == null || !int.TryParse(word, NumberStyles.None, CultureInfo.InvariantCulture, out value)) throw Broken();
                return value;
            }

            internal object Read()
            {
                Skip();
                if (Pos >= D.Length) throw Broken();
                int start = Pos;
                byte c = D[Pos];
                if (c == '/')
                {
                    Pos++;
                    while (Pos < D.Length && Regular(D[Pos])) Pos++;
                    return Raw(start);
                }
                if (c == '(')
                {
                    for (int depth = 0; Pos < D.Length; Pos++)
                    {
                        if (D[Pos] == '\\') Pos++;
                        else if (D[Pos] == '(') depth++;
                        else if (D[Pos] == ')' && --depth == 0) { Pos++; return Raw(start); }
                    }
                    throw Broken();
                }
                if (c == '<' && Pos + 1 < D.Length && D[Pos + 1] == '<')
                {
                    Pos += 2;
                    var dict = new Dictionary<string, object>();
                    for (;;)
                    {
                        Skip();
                        if (Pos + 1 < D.Length && D[Pos] == '>' && D[Pos + 1] == '>') { Pos += 2; return dict; }
                        var key = Read() as string;
                        if (key == null || key[0] != '/') throw Broken();
                        dict[key.Substring(1)] = Read();
                    }
                }
                if (c == '<')
                {
                    while (Pos < D.Length && D[Pos] != '>') Pos++;
                    Pos++;
                    return Raw(start);
                }
                if (c == '[')
                {
                    Pos++;
                    var list = new List<object>();
                    for (;;)
                    {
                        Skip();
                        if (Pos >= D.Length) throw Broken();
                        if (D[Pos] == ']') { Pos++; return list; }
                        list.Add(Read());
                    }
                }
                while (Pos < D.Length && Regular(D[Pos])) Pos++;
                if (Pos == start) throw Broken(); // a stray delimiter
                string word = Raw(start);
                int number;
                if (int.TryParse(word, NumberStyles.None, CultureInfo.InvariantCulture, out number))
                {
                    int back = Pos; // "12 0 R" is a reference; otherwise only the number is taken
                    Skip();
                    int generation = Pos;
                    while (Pos < D.Length && D[Pos] >= '0' && D[Pos] <= '9') Pos++;
                    if (Pos > generation)
                    {
                        Skip();
                        if (Pos < D.Length && D[Pos] == 'R' && (Pos + 1 >= D.Length || !Regular(D[Pos + 1]))) { Pos++; return new Ref(number); }
                    }
                    Pos = back;
                }
                return word;
            }

            private string Raw(int start) { return Latin1.GetString(D, start, Pos - start); }
        }

        // Reads objects of an existing PDF through its cross-reference tables or streams, incremental updates included.
        // shortcut: no repair of a wrong xref and no encrypted files, upgrade if users bring such PDFs to merge.
        private sealed class PdfSource
        {
            private static readonly Ref TreeRoot = new Ref(0);
            private static readonly string[] Inherited = { "Resources", "MediaBox", "CropBox", "Rotate" };
            private readonly byte[] _data;
            private readonly Dictionary<int, int> _offset = new Dictionary<int, int>();
            private readonly Dictionary<int, int[]> _packed = new Dictionary<int, int[]>(); // in an object stream: { stream, index }
            private readonly Dictionary<int, object> _cache = new Dictionary<int, object>();
            private readonly Dictionary<int, KeyValuePair<byte[], int[]>> _unpacked = new Dictionary<int, KeyValuePair<byte[], int[]>>();
            private readonly Dictionary<string, object> _trailer;

            internal PdfSource(byte[] data)
            {
                _data = data;
                var visited = new HashSet<int>();
                for (int at = StartXref(); at >= 0 && at < data.Length && visited.Add(at);)
                {
                    var lex = new Lexer(data, at);
                    Dictionary<string, object> trailer;
                    if (lex.Take("xref"))
                    {
                        trailer = ReadTable(lex);
                        object hybrid;
                        if (trailer.TryGetValue("XRefStm", out hybrid)) ReadXrefStream(Int(hybrid));
                    }
                    else trailer = ReadXrefStream(at);
                    if (_trailer == null) _trailer = trailer; // the newest one
                    object previous;
                    at = trailer.TryGetValue("Prev", out previous) ? Int(previous) : -1;
                }
                if (_trailer == null) throw Broken();
                if (_trailer.ContainsKey("Encrypt")) throw new InvalidOperationException("File PDF có mật khẩu hoặc bị khóa, không gộp được.");
            }

            // Leaf pages in reading order, each given what it inherits from the tree and pointed at the output's page tree.
            internal List<int> Pages()
            {
                object root, tree = null;
                var catalog = _trailer.TryGetValue("Root", out root) ? Resolve(root) as Dictionary<string, object> : null;
                if (catalog == null || !catalog.TryGetValue("Pages", out tree) || !(tree is Ref)) throw Broken();
                var pages = new List<int>();
                Walk((Ref)tree, new Dictionary<string, object>(), pages, new HashSet<int>());
                if (pages.Count == 0) throw new InvalidDataException("File PDF không có trang nào.");
                return pages;
            }

            private void Walk(Ref node, Dictionary<string, object> inherited, List<int> pages, HashSet<int> seen)
            {
                var dict = Get(node.Num) as Dictionary<string, object>;
                if (dict == null || !seen.Add(node.Num)) return; // a loop in a broken tree
                object type, kids;
                dict.TryGetValue("Type", out type);
                if ((type as string) == "/Pages" || (type == null && dict.ContainsKey("Kids")))
                {
                    var passed = new Dictionary<string, object>(inherited);
                    foreach (string key in Inherited) { object value; if (dict.TryGetValue(key, out value)) passed[key] = value; }
                    var list = dict.TryGetValue("Kids", out kids) ? Resolve(kids) as List<object> : null;
                    if (list != null) foreach (object kid in list) { var child = kid as Ref; if (child != null) Walk(child, passed, pages, seen); }
                    return;
                }
                foreach (KeyValuePair<string, object> pair in inherited) if (!dict.ContainsKey(pair.Key)) dict[pair.Key] = pair.Value;
                dict["Parent"] = TreeRoot;
                pages.Add(node.Num);
            }

            internal object Get(int number)
            {
                object value;
                if (_cache.TryGetValue(number, out value)) return value;
                _cache[number] = null; // an object whose /Length points back at itself reads as null instead of looping
                int offset;
                int[] packed;
                if (_offset.TryGetValue(number, out offset)) value = ReadAt(offset, number);
                else if (_packed.TryGetValue(number, out packed)) value = Unpack(packed[0], packed[1]);
                _cache[number] = value; // a missing object is null
                return value;
            }

            private object Resolve(object value)
            {
                var reference = value as Ref;
                return reference == null ? value : Get(reference.Num);
            }

            private int Int(object value)
            {
                var word = Resolve(value) as string;
                double number;
                if (word == null || !double.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out number)) throw Broken();
                return (int)number;
            }

            private int StartXref()
            {
                byte[] word = Latin1.GetBytes("startxref");
                for (int at = _data.Length - word.Length; at >= Math.Max(0, _data.Length - 4096); at--)
                {
                    int i = 0;
                    while (i < word.Length && _data[at + i] == word[i]) i++;
                    if (i == word.Length) return new Lexer(_data, at + word.Length).Int();
                }
                throw Broken();
            }

            private bool Known(int number) { return _offset.ContainsKey(number) || _packed.ContainsKey(number); }

            // Free entries are skipped: a hybrid file lists its packed objects as free here and in its stream as packed.
            private Dictionary<string, object> ReadTable(Lexer lex)
            {
                while (!lex.Take("trailer"))
                {
                    int first = lex.Int(), count = lex.Int();
                    for (int i = 0; i < count; i++)
                    {
                        int offset = lex.Int();
                        lex.Int();
                        bool used = lex.Take("n");
                        if (!used && !lex.Take("f")) throw Broken();
                        if (used && !Known(first + i)) _offset[first + i] = offset;
                    }
                }
                var trailer = lex.Read() as Dictionary<string, object>;
                if (trailer == null) throw Broken();
                return trailer;
            }

            private Dictionary<string, object> ReadXrefStream(int at)
            {
                var xref = ReadAt(at, -1) as PdfStream;
                if (xref == null) throw Broken();
                byte[] rows = Decode(xref);
                var widths = (List<object>)xref.Dict["W"];
                int w0 = Int(widths[0]), w1 = Int(widths[1]), w2 = Int(widths[2]), size = w0 + w1 + w2;
                object index;
                var ranges = xref.Dict.TryGetValue("Index", out index) ? (List<object>)Resolve(index) : new List<object> { "0", xref.Dict["Size"] };
                int row = 0;
                for (int k = 0; k + 1 < ranges.Count; k += 2)
                {
                    int first = Int(ranges[k]), count = Int(ranges[k + 1]);
                    for (int i = 0; i < count; i++, row++)
                    {
                        int p = row * size;
                        if (p + size > rows.Length) throw Broken();
                        int type = w0 == 0 ? 1 : Field(rows, p, w0), a = Field(rows, p + w0, w1), b = Field(rows, p + w0 + w1, w2);
                        if (Known(first + i)) continue;
                        if (type == 1) _offset[first + i] = a;
                        else if (type == 2) _packed[first + i] = new[] { a, b };
                    }
                }
                return xref.Dict;
            }

            private static int Field(byte[] data, int at, int width)
            {
                int value = 0;
                for (int i = 0; i < width; i++) value = (value << 8) | data[at + i];
                return value;
            }

            private object ReadAt(int offset, int expected)
            {
                var lex = new Lexer(_data, offset);
                int number = lex.Int();
                lex.Int();
                if (!lex.Take("obj") || (expected >= 0 && number != expected)) throw Broken();
                object value = lex.Read();
                var dict = value as Dictionary<string, object>;
                if (dict == null || !lex.Take("stream")) return value;
                if (lex.Pos < _data.Length && _data[lex.Pos] == 13) lex.Pos++;
                if (lex.Pos < _data.Length && _data[lex.Pos] == 10) lex.Pos++;
                int start = lex.Pos, length = -1;
                object declared;
                if (dict.TryGetValue("Length", out declared)) try { length = Int(declared); } catch (Exception) { }
                if (length < 0 || start + length > _data.Length || !new Lexer(_data, start + length).Take("endstream")) length = FindEnd(start) - start;
                var data = new byte[length];
                Buffer.BlockCopy(_data, start, data, 0, length);
                return new PdfStream(dict, data);
            }

            // For a wrong /Length: the data ends before "endstream" and the line end in front of it.
            private int FindEnd(int start)
            {
                byte[] word = Latin1.GetBytes("endstream");
                for (int at = start; at + word.Length <= _data.Length; at++)
                {
                    int i = 0;
                    while (i < word.Length && _data[at + i] == word[i]) i++;
                    if (i < word.Length) continue;
                    if (at > start && _data[at - 1] == 10) at--;
                    if (at > start && _data[at - 1] == 13) at--;
                    return at;
                }
                throw Broken();
            }

            private object Unpack(int stream, int index)
            {
                KeyValuePair<byte[], int[]> unpacked;
                if (!_unpacked.TryGetValue(stream, out unpacked))
                {
                    var holder = Get(stream) as PdfStream;
                    if (holder == null) throw Broken();
                    byte[] data = Decode(holder);
                    int count = Int(holder.Dict["N"]), first = Int(holder.Dict["First"]);
                    var offsets = new int[count];
                    var lex = new Lexer(data, 0);
                    for (int i = 0; i < count; i++) { lex.Int(); offsets[i] = first + lex.Int(); }
                    unpacked = new KeyValuePair<byte[], int[]>(data, offsets);
                    _unpacked[stream] = unpacked;
                }
                if (index >= unpacked.Value.Length) throw Broken();
                return new Lexer(unpacked.Key, unpacked.Value[index]).Read();
            }

            // Only what cross-reference and object streams use: Flate, with or without a PNG predictor.
            private byte[] Decode(PdfStream stream)
            {
                object filter, parms;
                stream.Dict.TryGetValue("Filter", out filter);
                filter = Resolve(filter);
                var filters = filter as List<object>;
                if (filters != null) filter = filters.Count == 0 ? null : Resolve(filters[0]);
                if (filter == null) return stream.Data;
                if ((filter as string) != "/FlateDecode" || (filters != null && filters.Count > 1)) throw Broken();
                byte[] data = Inflate(stream.Data);
                stream.Dict.TryGetValue("DecodeParms", out parms);
                parms = Resolve(parms);
                var parmsList = parms as List<object>;
                if (parmsList != null) parms = parmsList.Count == 0 ? null : Resolve(parmsList[0]);
                var settings = parms as Dictionary<string, object>;
                object predictor, columns;
                if (settings == null || !settings.TryGetValue("Predictor", out predictor) || Int(predictor) < 10) return data;
                return Unpredict(data, settings.TryGetValue("Columns", out columns) ? Int(columns) : 1);
            }

            private static byte[] Inflate(byte[] data)
            {
                if (data.Length < 2) throw Broken();
                using (var input = new DeflateStream(new MemoryStream(data, 2, data.Length - 2), CompressionMode.Decompress)) // past the zlib header
                using (var output = new MemoryStream())
                {
                    input.CopyTo(output);
                    return output.ToArray();
                }
            }

            // PNG row filters, one byte per sample (all that cross-reference streams use).
            private static byte[] Unpredict(byte[] data, int row)
            {
                int rows = data.Length / (row + 1);
                var output = new byte[rows * row];
                for (int r = 0; r < rows; r++)
                {
                    int type = data[r * (row + 1)];
                    for (int i = 0; i < row; i++)
                    {
                        int left = i > 0 ? output[r * row + i - 1] : 0, up = r > 0 ? output[(r - 1) * row + i] : 0;
                        int upLeft = i > 0 && r > 0 ? output[(r - 1) * row + i - 1] : 0;
                        int guess = type == 1 ? left : type == 2 ? up : type == 3 ? (left + up) / 2 : type == 4 ? Paeth(left, up, upLeft) : 0;
                        output[r * row + i] = (byte)(data[r * (row + 1) + 1 + i] + guess);
                    }
                }
                return output;
            }

            private static int Paeth(int a, int b, int c)
            {
                int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
                return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
            }
        }
    }
}
