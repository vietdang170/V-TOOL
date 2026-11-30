using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

// Colour emoji as bitmaps, straight from Windows' own Segoe UI Emoji font, so the app carries no emoji images.
// GDI and GDI+ only draw emoji in one flat colour; DirectWrite through Direct2D draws the real colour glyphs.
// Each emoji is drawn once per size (256 px for the picture, 32 px for the picker grid) and cached.
// Calls go straight through the COM vtables, so no DirectX wrapper library is needed.
namespace VietDang.VTool.Wpf
{
    internal static class EmojiRenderer
    {
        private const int Max = 256;
        private static readonly Dictionary<string, Bitmap> Cache = new Dictionary<string, Bitmap>();
        private static readonly Dictionary<int, IntPtr> Formats = new Dictionary<int, IntPtr>();
        private static IntPtr _d2d, _dwrite, _target, _brush, _dc, _dib, _bits, _font;
        private static bool _failed;

        // All Direct2D / DirectWrite work runs on one background thread: a colour glyph of Windows 11's emoji font takes
        // about 10 ms to draw, so a screen of the picker would freeze the UI for most of a second. The picker asks
        // for what it shows and repaints as the emoji arrive; the overlay's single large emoji waits for its turn.
        private static readonly System.Collections.Concurrent.BlockingCollection<Action> Jobs = new System.Collections.Concurrent.BlockingCollection<Action>();
        private static readonly HashSet<string> Requested = new HashSet<string>();
        private static System.Threading.Thread _worker;

        private static void Post(Action job)
        {
            lock (Jobs)
            {
                if (_worker == null)
                {
                    _worker = new System.Threading.Thread(() => { foreach (Action j in Jobs.GetConsumingEnumerable()) j(); }) { IsBackground = true, Name = "Emoji renderer" };
                    _worker.Start();
                }
            }
            Jobs.Add(job);
        }

        private static void Run(Action job)
        {
            if (System.Threading.Thread.CurrentThread == _worker) { job(); return; }
            using (var done = new System.Threading.ManualResetEventSlim())
            {
                Post(() => { try { job(); } catch (Exception) { } finally { done.Set(); } });
                done.Wait();
            }
        }

        // The emoji drawn at size × size px (at most 256) on a transparent background (premultiplied ARGB). Never null.
        internal static Bitmap Get(string emoji, int size = Max)
        {
            size = Math.Max(8, Math.Min(Max, size));
            Bitmap bitmap;
            if (TryGet(emoji, size, out bitmap)) return bitmap;
            Run(() => Render(emoji, size));
            TryGet(emoji, size, out bitmap);
            return bitmap ?? DrawFlat(emoji, size);
        }

        internal static bool TryGet(string emoji, int size, out Bitmap bitmap)
        {
            lock (Cache) return Cache.TryGetValue(emoji + "|" + size, out bitmap);
        }

        // Draws the ones not cached yet in the background, then calls ready (on the background thread).
        internal static void Request(IList<string> emoji, int size, Action ready)
        {
            var todo = new List<string>();
            lock (Cache)
                foreach (string e in emoji)
                    if (!Cache.ContainsKey(e + "|" + size) && Requested.Add(e + "|" + size)) todo.Add(e);
            if (todo.Count == 0) return;
            Post(() =>
            {
                Prefetch(todo, size);
                lock (Cache) foreach (string e in todo) Requested.Remove(e + "|" + size);
                if (ready != null) ready();
            });
        }

        // Worker thread only.
        private static void Render(string emoji, int size)
        {
            string key = emoji + "|" + size;
            lock (Cache) if (Cache.ContainsKey(key)) return;
            Bitmap bitmap = null;
            if (!_failed)
            {
                try { bitmap = DrawColour(emoji, size); }
                catch (Exception) { _failed = true; } // no Direct2D (very old Windows, broken driver): flat fallback
            }
            bitmap = bitmap ?? DrawFlat(emoji, size);
            lock (Cache) Cache[key] = bitmap;
        }

        // Worker thread only. Many small emoji in one Direct2D pass (a 256 px sheet holds 64 cells of 32 px).
        private static void Prefetch(IList<string> emoji, int size)
        {
            var todo = new List<string>();
            foreach (string e in emoji) { Bitmap b; if (!TryGet(e, size, out b) && !todo.Contains(e)) todo.Add(e); }
            if (todo.Count == 0) return;
            if (_failed || size > 64) { foreach (string e in todo) Render(e, size); return; }
            try
            {
                if (_target == IntPtr.Zero) OpenTarget();
                IntPtr format = FormatFor(size);
                int perRow = Max / size, perSheet = perRow * perRow;
                for (int start = 0; start < todo.Count; start += perSheet)
                {
                    var rect = new Rect { Right = Max, Bottom = Max };
                    Check(Call<BindDcFn>(_target, 57)(_target, _dc, ref rect));
                    Call<VoidFn>(_target, 48)(_target);
                    var clear = new ColorF();
                    Call<ClearFn>(_target, 47)(_target, ref clear);
                    DrawTextFn draw = Call<DrawTextFn>(_target, 27);
                    int count = Math.Min(perSheet, todo.Count - start);
                    for (int i = 0; i < count; i++)
                    {
                        var area = new RectF { Left = i % perRow * size, Top = i / perRow * size };
                        area.Right = area.Left + size;
                        area.Bottom = area.Top + size;
                        draw(_target, todo[start + i], todo[start + i].Length, format, ref area, _brush, 4, 0);
                    }
                    long tag1, tag2;
                    Check(Call<EndDrawFn>(_target, 49)(_target, out tag1, out tag2));
                    GdiFlush();
                    for (int i = 0; i < count; i++)
                    {
                        var bitmap = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
                        BitmapData data = bitmap.LockBits(new Rectangle(0, 0, size, size), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
                        IntPtr from = _bits + (i / perRow * size * Max + i % perRow * size) * 4;
                        try { for (int y = 0; y < size; y++) CopyMemory(data.Scan0 + y * data.Stride, from + y * Max * 4, (UIntPtr)(size * 4)); }
                        finally { bitmap.UnlockBits(data); }
                        lock (Cache) Cache[todo[start + i] + "|" + size] = bitmap;
                    }
                }
            }
            catch (Exception) { _failed = true; foreach (string e in todo) Render(e, size); }
        }
        private static IntPtr FormatFor(int size)
        {
            IntPtr format;
            if (Formats.TryGetValue(size, out format)) return format;
            // DWRITE_FONT_WEIGHT_NORMAL 400, STYLE_NORMAL 0, STRETCH_NORMAL 5; the glyph fills about 3/4 of the box.
            Check(Call<CreateTextFormatFn>(_dwrite, 15)(_dwrite, "Segoe UI Emoji", IntPtr.Zero, 400, 0, 5, size * 0.75f, "en-us", out format));
            Check(Call<IntFn>(format, 3)(format, 2)); // SetTextAlignment(CENTER)
            Check(Call<IntFn>(format, 4)(format, 2)); // SetParagraphAlignment(CENTER)
            Formats[size] = format;
            return format;
        }

        // Every code point in the ranges (pairs of first, last) that Windows' emoji font can show, minus skipped ones.
        internal static List<string> Available(int[] ranges, Func<int, bool> skip)
        {
            var found = new List<string>();
            Run(() =>
            {
                if (_font == IntPtr.Zero) OpenFont();
                HasCharFn has = Call<HasCharFn>(_font, 12);
                for (int r = 0; r < ranges.Length; r += 2)
                    for (int cp = ranges[r]; cp <= ranges[r + 1]; cp++)
                    {
                        bool exists;
                        if (!skip(cp) && has(_font, cp, out exists) >= 0 && exists) found.Add(char.ConvertFromUtf32(cp));
                    }
            });
            return found;
        }
        private static void OpenFont()
        {
            if (_dwrite == IntPtr.Zero) OpenFactories();
            IntPtr collection, family;
            int index;
            bool exists;
            Check(Call<SystemFontsFn>(_dwrite, 3)(_dwrite, out collection, false));
            try
            {
                Check(Call<FindFamilyFn>(collection, 5)(collection, "Segoe UI Emoji", out index, out exists));
                if (!exists) throw new InvalidOperationException("Segoe UI Emoji");
                Check(Call<GetFamilyFn>(collection, 4)(collection, index, out family));
            }
            finally { Marshal.Release(collection); }
            try { Check(Call<MatchFontFn>(family, 7)(family, 400, 5, 0, out _font)); }
            finally { Marshal.Release(family); }
        }

        private static Bitmap DrawColour(string emoji, int size)
        {
            if (_target == IntPtr.Zero) OpenTarget();
            IntPtr format = FormatFor(size);
            var rect = new Rect { Right = size, Bottom = size };
            Check(Call<BindDcFn>(_target, 57)(_target, _dc, ref rect));
            Call<VoidFn>(_target, 48)(_target); // BeginDraw
            var clear = new ColorF();
            Call<ClearFn>(_target, 47)(_target, ref clear);
            var area = new RectF { Right = size, Bottom = size };
            // D2D1_DRAW_TEXT_OPTIONS_ENABLE_COLOR_FONT = 4
            Call<DrawTextFn>(_target, 27)(_target, emoji, emoji.Length, format, ref area, _brush, 4, 0);
            long tag1, tag2;
            Check(Call<EndDrawFn>(_target, 49)(_target, out tag1, out tag2));
            GdiFlush();

            var bitmap = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
            BitmapData data = bitmap.LockBits(new Rectangle(0, 0, size, size), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
            try { for (int y = 0; y < size; y++) CopyMemory(data.Scan0 + y * data.Stride, _bits + y * Max * 4, (UIntPtr)(size * 4)); }
            finally { bitmap.UnlockBits(data); }
            return bitmap;
        }

        private static void OpenFactories()
        {
            Guid dwriteId = new Guid("b859ee5a-d838-4b5b-a2e8-1adc7d93db48");
            Check(DWriteCreateFactory(0, ref dwriteId, out _dwrite));
        }

        private static void OpenTarget()
        {
            if (_dwrite == IntPtr.Zero) OpenFactories();
            Guid d2dId = new Guid("06152247-6f50-465a-9245-118bfd3b6007");
            Check(D2D1CreateFactory(0, ref d2dId, IntPtr.Zero, out _d2d));
            // Software target, 96 dpi, BGRA premultiplied, drawn into a 32-bit top-down DIB we can read back.
            var props = new RenderTargetProperties { Type = 1, Format = 87, AlphaMode = 1, DpiX = 96, DpiY = 96 };
            Check(Call<CreateDcTargetFn>(_d2d, 16)(_d2d, ref props, out _target));
            var black = new ColorF { A = 1 };
            Check(Call<CreateBrushFn>(_target, 8)(_target, ref black, IntPtr.Zero, out _brush));
            _dc = CreateCompatibleDC(IntPtr.Zero);
            var info = new BitmapInfo { Size = 40, Width = Max, Height = -Max, Planes = 1, BitCount = 32 };
            _dib = CreateDIBSection(_dc, ref info, 0, out _bits, IntPtr.Zero, 0);
            if (_dib == IntPtr.Zero) throw new InvalidOperationException("CreateDIBSection");
            SelectObject(_dc, _dib);
        }

        // Fallback: the emoji in one colour, as GDI+ draws it.
        private static Bitmap DrawFlat(string emoji, int size)
        {
            var bitmap = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(bitmap))
            using (var font = new Font("Segoe UI Emoji", size * 0.6f, GraphicsUnit.Pixel))
            using (var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
                g.DrawString(emoji, font, Brushes.Black, new RectangleF(0, 0, size, size), format);
            }
            return bitmap;
        }

        private static T Call<T>(IntPtr obj, int slot) where T : class
        {
            IntPtr fn = Marshal.ReadIntPtr(Marshal.ReadIntPtr(obj), slot * IntPtr.Size);
            return (T)(object)Marshal.GetDelegateForFunctionPointer(fn, typeof(T));
        }
        private static void Check(int hr) { if (hr < 0) Marshal.ThrowExceptionForHR(hr); }

        [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] private struct RectF { public float Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] private struct ColorF { public float R, G, B, A; }
        [StructLayout(LayoutKind.Sequential)] private struct RenderTargetProperties { public int Type, Format, AlphaMode; public float DpiX, DpiY; public int Usage, MinLevel; }
        [StructLayout(LayoutKind.Sequential)] private struct BitmapInfo { public int Size, Width, Height; public short Planes, BitCount; public int Compression, SizeImage, XPels, YPels, ClrUsed, ClrImportant; }

        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int CreateDcTargetFn(IntPtr self, ref RenderTargetProperties props, out IntPtr target);
        [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Unicode)] private delegate int CreateTextFormatFn(IntPtr self, string family, IntPtr collection, int weight, int style, int stretch, float size, string locale, out IntPtr format);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int IntFn(IntPtr self, int value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int CreateBrushFn(IntPtr self, ref ColorF color, IntPtr props, out IntPtr brush);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int BindDcFn(IntPtr self, IntPtr dc, ref Rect rect);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void VoidFn(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void ClearFn(IntPtr self, ref ColorF color);
        [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Unicode)] private delegate void DrawTextFn(IntPtr self, string text, int length, IntPtr format, ref RectF rect, IntPtr brush, int options, int measuring);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int EndDrawFn(IntPtr self, out long tag1, out long tag2);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int SystemFontsFn(IntPtr self, out IntPtr collection, [MarshalAs(UnmanagedType.Bool)] bool checkForUpdates);
        [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Unicode)] private delegate int FindFamilyFn(IntPtr self, string name, out int index, [MarshalAs(UnmanagedType.Bool)] out bool exists);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetFamilyFn(IntPtr self, int index, out IntPtr family);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int MatchFontFn(IntPtr self, int weight, int stretch, int style, out IntPtr font);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int HasCharFn(IntPtr self, int codePoint, [MarshalAs(UnmanagedType.Bool)] out bool exists);

        [DllImport("d2d1.dll")] private static extern int D2D1CreateFactory(int type, ref Guid id, IntPtr options, out IntPtr factory);
        [DllImport("dwrite.dll")] private static extern int DWriteCreateFactory(int type, ref Guid id, out IntPtr factory);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfo info, int usage, out IntPtr bits, IntPtr section, int offset);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")] private static extern bool GdiFlush();
        [DllImport("kernel32.dll", EntryPoint = "RtlMoveMemory")] private static extern void CopyMemory(IntPtr dest, IntPtr src, UIntPtr count);
    }
}
