using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

// Reads QR codes (versions 1–40, ISO/IEC 18004) in a picture, on this PC only. Windows has no QR reader an app can hand a
// picture to. Steps: black and white, find the three corner squares, sample the grid, correct errors, read the text.
namespace VietDang.VTool
{
    internal sealed class QrCode
    {
        internal string Text;
        internal PointF[] Corners; // top left, top right, bottom right, bottom left of the code itself
    }

    internal static class QrReader
    {
        private sealed class Finder { internal double X, Y, Module; internal int Seen; }

        private sealed class Picture
        {
            internal int Width, Height;
            internal byte[] Gray;
            internal bool[] Dark; // only for finding the corner squares: the codes themselves are read from the grays

            // The brightness at a point, blended from the four pixels around it.
            internal double At(double x, double y)
            {
                x = Math.Max(0, Math.Min(Width - 1, x - 0.5));
                y = Math.Max(0, Math.Min(Height - 1, y - 0.5));
                int left = (int)x, top = (int)y, right = Math.Min(Width - 1, left + 1), bottom = Math.Min(Height - 1, top + 1);
                double across = x - left, down = y - top;
                return (Gray[top * Width + left] * (1 - across) + Gray[top * Width + right] * across) * (1 - down) + (Gray[bottom * Width + left] * (1 - across) + Gray[bottom * Width + right] * across) * down;
            }
        }
        // Every code in the picture.
        internal static List<QrCode> Read(Bitmap bitmap)
        {
            int width = bitmap.Width, height = bitmap.Height;
            byte[] gray = Gray(bitmap);
            var found = new List<QrCode>();
            for (int pass = 0; pass < 2; pass++)
            {
                if (pass == 1) for (int i = 0; i < gray.Length; i++) gray[i] = (byte)(255 - gray[i]); // light on dark
                // Corner squares that stand out as plain black on white, against a wide part of the picture (tinted codes), or
                // only against what is right beside them (small, blurred ones in photos).
                var picture = new Picture { Width = width, Height = height, Gray = gray, Dark = new bool[gray.Length] };
                var finders = new List<Finder>();
                foreach (int reach in new[] { 0, Math.Max(15, Math.Min(width, height) / 10), 12 })
                {
                    int[] means = reach == 0 ? null : Means(gray, width, height, reach);
                    for (int i = 0; i < gray.Length; i++) picture.Dark[i] = means == null ? gray[i] < 128 : gray[i] * 100 < means[i] * 93;
                    FindFinders(picture, finders);
                }
                Read(picture, finders, found);
            }
            return found;
        }
        // Enlarged too when nothing is found, as codes drawn with very small squares read better that way.
        internal static List<QrCode> ReadClosely(Bitmap bitmap)
        {
            for (int scale = 1; scale <= 4; scale++)
            {
                if (scale > 1 && (long)bitmap.Width * bitmap.Height * scale * scale > 9000000) break; // a full HD screen still fits twice as large
                using (var larger = new Bitmap(bitmap.Width * scale, bitmap.Height * scale, PixelFormat.Format32bppRgb))
                {
                    using (Graphics g = Graphics.FromImage(larger))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.DrawImage(bitmap, new Rectangle(Point.Empty, larger.Size));
                    }
                    List<QrCode> found = Read(larger);
                    foreach (QrCode code in found) for (int i = 0; i < 4; i++) code.Corners[i] = new PointF(code.Corners[i].X / scale, code.Corners[i].Y / scale);
                    if (found.Count > 0) return found;
                }
            }
            return new List<QrCode>();
        }

        private static byte[] Gray(Bitmap bitmap)
        {
            int width = bitmap.Width, height = bitmap.Height;
            var gray = new byte[width * height];
            BitmapData data = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
            try
            {
                var row = new byte[width * 4];
                for (int y = 0; y < height; y++)
                {
                    Marshal.Copy(new IntPtr(data.Scan0.ToInt64() + (long)y * data.Stride), row, 0, row.Length);
                    for (int x = 0; x < width; x++) gray[y * width + x] = (byte)((row[x * 4] * 29 + row[x * 4 + 1] * 150 + row[x * 4 + 2] * 77) >> 8);
                }
            }
            finally { bitmap.UnlockBits(data); }
            return gray;
        }

        // The average brightness around each pixel.
        private static int[] Means(byte[] gray, int width, int height, int reach)
        {
            var sums = new long[(width + 1) * (height + 1)];
            for (int y = 0; y < height; y++)
            {
                long row = 0;
                for (int x = 0; x < width; x++) { row += gray[y * width + x]; sums[(y + 1) * (width + 1) + x + 1] = sums[y * (width + 1) + x + 1] + row; }
            }
            var means = new int[gray.Length];
            for (int y = 0; y < height; y++)
            {
                int top = Math.Max(0, y - reach), bottom = Math.Min(height, y + reach + 1);
                for (int x = 0; x < width; x++)
                {
                    int left = Math.Max(0, x - reach), right = Math.Min(width, x + reach + 1);
                    long sum = sums[bottom * (width + 1) + right] - sums[top * (width + 1) + right] - sums[bottom * (width + 1) + left] + sums[top * (width + 1) + left];
                    means[y * width + x] = (int)(sum / ((long)(bottom - top) * (right - left)));
                }
            }
            return means;
        }

        // ---------- Finding codes ----------

        private static void Read(Picture picture, List<Finder> all, List<QrCode> found)
        {
            all.RemoveAll(f => f.Seen < 2);
            all.Sort((a, b) => b.Seen.CompareTo(a.Seen));
            if (all.Count > 60) all.RemoveRange(60, all.Count - 60); // shortcut: at most 60 corner squares, 20 codes at once; enough for a screen
            for (int a = 0; a < all.Count; a++)
                for (int b = 0; b < all.Count; b++)
                    for (int c = 0; c < all.Count; c++)
                    {
                        if (a == b || b == c || a == c) continue;
                        Finder corner = all[a], right = all[b], below = all[c];
                        double module = (corner.Module + right.Module + below.Module) / 3;
                        if (Math.Max(corner.Module, Math.Max(right.Module, below.Module)) > 1.5 * Math.Min(corner.Module, Math.Min(right.Module, below.Module))) continue;
                        double rx = right.X - corner.X, ry = right.Y - corner.Y, dx = below.X - corner.X, dy = below.Y - corner.Y;
                        double across = Math.Sqrt(rx * rx + ry * ry), down = Math.Sqrt(dx * dx + dy * dy);
                        if (across < 12 * module || down < 12 * module || Math.Max(across, down) > 1.3 * Math.Min(across, down)) continue;
                        if (rx * dy - ry * dx <= 0 || Math.Abs(rx * dx + ry * dy) > 0.3 * across * down) continue; // a right angle, turning clockwise
                        double middleX = (right.X + below.X) / 2, middleY = (right.Y + below.Y) / 2;
                        if (found.Exists(code => Inside(code.Corners, middleX, middleY))) continue;
                        // Lengths seen along a slanted line make squares look larger than they are, up to 1.41 times at 45 degrees.
                        double slant = Math.Max(Math.Abs(rx), Math.Abs(ry)) / across;
                        int version = (int)Math.Round(((across + down) / 2 / (module * slant) + 7 - 17) / 4);
                        QrCode read = null;
                        foreach (int change in new[] { 0, 1, -1, 2, -2, 3, -3 })
                        {
                            if (version + change < 1 || version + change > 40) continue;
                            read = Sample(picture, corner, right, below, version + change);
                            if (read != null) break;
                        }
                        if (read != null) found.Add(read);
                    }
        }

        private static bool Inside(PointF[] shape, double x, double y)
        {
            for (int i = 0; i < 4; i++)
            {
                PointF a = shape[i], b = shape[(i + 1) % 4];
                if ((b.X - a.X) * (y - a.Y) - (b.Y - a.Y) * (x - a.X) < 0) return false;
            }
            return true;
        }

        // The squares in three corners: any straight line through the middle crosses dark, light, dark, light, dark in 1:1:3:1:1.
        private static void FindFinders(Picture picture, List<Finder> all)
        {
            var runs = new int[5];
            for (int y = 0; y < picture.Height; y++)
            {
                Array.Clear(runs, 0, 5);
                bool dark = false;
                int length = 0, seen = 0;
                for (int x = 0; x <= picture.Width; x++)
                {
                    bool now = x < picture.Width && picture.Dark[y * picture.Width + x];
                    if (now == dark && x < picture.Width) { length++; continue; }
                    Array.Copy(runs, 1, runs, 0, 4);
                    runs[4] = length;
                    seen++;
                    if (dark && seen >= 5 && IsFinder(runs)) AddFinder(picture, all, x - runs[4] - runs[3] - runs[2] / 2.0, y + 0.5);
                    dark = now;
                    length = 1;
                }
            }
        }

        private static bool IsFinder(int[] runs)
        {
            double module = (runs[0] + runs[1] + runs[2] + runs[3] + runs[4]) / 7.0, slack = module * 0.5 + 0.3;
            return module >= 1 && runs[0] > 0 && runs[1] > 0 && runs[3] > 0 && runs[4] > 0 && Math.Abs(runs[0] - module) <= slack && Math.Abs(runs[1] - module) <= slack
                && Math.Abs(runs[2] - 3 * module) <= 2 * slack && Math.Abs(runs[3] - module) <= slack && Math.Abs(runs[4] - module) <= slack;
        }

        private static void AddFinder(Picture picture, List<Finder> all, double x, double y)
        {
            double tall, wide;
            if (!Cross(picture, x, ref y, true, out tall) || !Cross(picture, y, ref x, false, out wide) || Math.Max(tall, wide) > 1.6 * Math.Min(tall, wide)) return;
            double module = (tall + wide) / 2;
            foreach (Finder f in all)
                if (Math.Abs(f.X - x) < 2 * module && Math.Abs(f.Y - y) < 2 * module && Math.Max(f.Module, module) < 1.5 * Math.Min(f.Module, module))
                {
                    f.X = (f.X * f.Seen + x) / (f.Seen + 1);
                    f.Y = (f.Y * f.Seen + y) / (f.Seen + 1);
                    f.Module = (f.Module * f.Seen + module) / (f.Seen + 1);
                    f.Seen++;
                    return;
                }
            all.Add(new Finder { X = x, Y = y, Module = module, Seen = 1 });
        }

        // The same proportions along the other direction; moves "along" to the middle.
        private static bool Cross(Picture picture, double still, ref double along, bool vertical, out double module)
        {
            module = 0;
            int fixedAt = (int)still, start = (int)along, size = vertical ? picture.Height : picture.Width, width = picture.Width;
            if (fixedAt < 0 || fixedAt >= (vertical ? picture.Width : picture.Height) || start < 0 || start >= size) return false;
            bool[] dots = picture.Dark;
            Func<int, bool> dark = i => dots[vertical ? i * width + fixedAt : fixedAt * width + i];
            if (!dark(start)) return false;
            var runs = new int[5];
            int at = start, end;
            for (int part = 2; part >= 0; part--) while (at >= 0 && dark(at) == (part != 1)) { runs[part]++; at--; }
            at = start + 1;
            while (at < size && dark(at)) { runs[2]++; at++; }
            end = at;
            for (int part = 3; part <= 4; part++) while (at < size && dark(at) == (part == 4)) { runs[part]++; at++; }
            if (!IsFinder(runs)) return false;
            along = end - runs[2] / 2.0;
            module = (runs[0] + runs[1] + runs[2] + runs[3] + runs[4]) / 7.0;
            return true;
        }

        // ---------- From the corner squares to the grid ----------

        private static QrCode Sample(Picture picture, Finder corner, Finder right, Finder below, int version)
        {
            int size = 17 + 4 * version;
            double far = size - 3.5, lastX = right.X + below.X - corner.X, lastY = right.Y + below.Y - corner.Y;
            double[] flat = Map(new[] { 3.5, far, 3.5, far }, new[] { 3.5, 3.5, far, far }, new[] { corner.X, right.X, below.X, lastX }, new[] { corner.Y, right.Y, below.Y, lastY });
            if (!HasTiming(picture, flat, size)) return null;
            // The small square near the fourth corner shows how far the picture is slanted.
            double[] slanted = version == 1 ? null : FindAlignment(picture, flat, size, corner, right, below);
            foreach (double[] map in new[] { slanted, flat })
            {
                if (map == null) continue;
                var shades = new double[size, size];
                for (int y = 0; y < size; y++)
                    for (int x = 0; x < size; x++)
                        for (int i = 0; i < 4; i++) { PointF p = Apply(map, x + (i < 2 ? 0.35 : 0.65), y + (i % 2 == 0 ? 0.35 : 0.65)); shades[x, y] += picture.At(p.X, p.Y) / 4; }
                // Blur spreads each square over its neighbours: taking some of them off again brings out single ones.
                foreach (double sharper in new[] { 0.1, 0.2, 0, 0.3 })
                {
                    string text = Decode(BlackAndWhite(shades, size, sharper), version);
                    if (text != null) return new QrCode { Text = text, Corners = new[] { Apply(map, 0, 0), Apply(map, size, 0), Apply(map, size, size), Apply(map, 0, size) } };
                }
            }
            return null;
        }

        // Every code has a row and a column of squares in turn dark and light between its corner squares. Looking there first
        // saves the full work on chance patterns, and on a wrong size.
        private static bool HasTiming(Picture picture, double[] flat, int size)
        {
            int right = 0, all = 0;
            for (int line = 0; line < 2; line++)
                for (int i = 8; i <= size - 9; i++)
                {
                    var near = new double[3];
                    for (int k = 0; k < 3; k++) { double along = i + k - 0.5; PointF p = line == 0 ? Apply(flat, along, 6.5) : Apply(flat, 6.5, along); near[k] = picture.At(p.X, p.Y); }
                    all++;
                    if (near[1] != (near[0] + near[2]) / 2 && near[1] < (near[0] + near[2]) / 2 == (i % 2 == 0)) right++;
                }
            return right >= all * 0.7;
        }

        // Each square against the darkest and the lightest near it, as a photo is not lit evenly.
        private static bool[,] BlackAndWhite(double[,] shades, int size, double sharper)
        {
            var sharp = new double[size, size];
            var dark = new bool[size, size];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                    sharp[x, y] = shades[x, y] * (1 + 4 * sharper) - sharper * (shades[Math.Max(0, x - 1), y] + shades[Math.Min(size - 1, x + 1), y] + shades[x, Math.Max(0, y - 1)] + shades[x, Math.Min(size - 1, y + 1)]);
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    double low = double.MaxValue, high = double.MinValue;
                    for (int v = Math.Max(0, y - 3); v <= Math.Min(size - 1, y + 3); v++)
                        for (int u = Math.Max(0, x - 3); u <= Math.Min(size - 1, x + 3); u++) { low = Math.Min(low, sharp[u, v]); high = Math.Max(high, sharp[u, v]); }
                    dark[x, y] = sharp[x, y] < (low + high) / 2;
                }
            return dark;
        }

        private static double[] FindAlignment(Picture picture, double[] flat, int size, Finder corner, Finder right, Finder below)
        {
            double middle = size - 6.5, best = 1, sumX = 0, sumY = 0; // of 255
            int ties = 0; // in a sharp picture many places are equally good: the middle of them is meant
            for (double dy = -5; dy <= 5; dy += 0.25)
                for (double dx = -5; dx <= 5; dx += 0.25)
                {
                    double light = 0, dark = 0; // the averages of its 8 light and 17 dark squares
                    for (int y = -2; y <= 2; y++)
                        for (int x = -2; x <= 2; x++)
                        {
                            PointF p = Apply(flat, middle + dx + x, middle + dy + y);
                            if (Math.Max(Math.Abs(x), Math.Abs(y)) == 1) light += picture.At(p.X, p.Y) / 8; else dark += picture.At(p.X, p.Y) / 17;
                        }
                    if (light - dark < best - 0.01) continue;
                    if (light - dark > best + 0.01) { best = light - dark; sumX = sumY = ties = 0; }
                    sumX += dx; sumY += dy; ties++;
                }
            if (ties == 0) return null;
            PointF at = Apply(flat, middle + sumX / ties, middle + sumY / ties);
            return Map(new[] { 3.5, size - 3.5, 3.5, middle }, new[] { 3.5, 3.5, size - 3.5, middle }, new[] { corner.X, right.X, below.X, at.X }, new[] { corner.Y, right.Y, below.Y, at.Y });
        }
        // The perspective map taking four points to four others: eight unknowns, solved by elimination.
        private static double[] Map(double[] x, double[] y, double[] toX, double[] toY)
        {
            var m = new double[8, 9];
            for (int i = 0; i < 4; i++)
            {
                double[] one = { x[i], y[i], 1, 0, 0, 0, -x[i] * toX[i], -y[i] * toX[i], toX[i] }, two = { 0, 0, 0, x[i], y[i], 1, -x[i] * toY[i], -y[i] * toY[i], toY[i] };
                for (int k = 0; k < 9; k++) { m[i * 2, k] = one[k]; m[i * 2 + 1, k] = two[k]; }
            }
            for (int c = 0; c < 8; c++)
            {
                int pivot = c;
                for (int r = c + 1; r < 8; r++) if (Math.Abs(m[r, c]) > Math.Abs(m[pivot, c])) pivot = r;
                if (Math.Abs(m[pivot, c]) < 1e-9) return null;
                for (int k = 0; k < 9; k++) { double t = m[c, k]; m[c, k] = m[pivot, k]; m[pivot, k] = t; }
                for (int r = 0; r < 8; r++)
                {
                    if (r == c) continue;
                    double by = m[r, c] / m[c, c];
                    for (int k = c; k < 9; k++) m[r, k] -= by * m[c, k];
                }
            }
            var map = new double[8];
            for (int i = 0; i < 8; i++) map[i] = m[i, 8] / m[i, i];
            return map;
        }

        private static PointF Apply(double[] m, double x, double y)
        {
            double w = m[6] * x + m[7] * y + 1;
            return new PointF((float)((m[0] * x + m[1] * y + m[2]) / w), (float)((m[3] * x + m[4] * y + m[5]) / w));
        }

        // ---------- From the grid to the text ----------

        // By error correction level (L, M, Q, H), then by version.
        private static readonly int[][] CheckBytes =
        {
            new[] { 7, 10, 15, 20, 26, 18, 20, 24, 30, 18, 20, 24, 26, 30, 22, 24, 28, 30, 28, 28, 28, 28, 30, 30, 26, 28, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30 },
            new[] { 10, 16, 26, 18, 24, 16, 18, 22, 22, 26, 30, 22, 22, 24, 24, 28, 28, 26, 26, 26, 26, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28 },
            new[] { 13, 22, 18, 26, 18, 24, 18, 22, 20, 24, 28, 26, 24, 20, 30, 24, 28, 28, 26, 30, 28, 30, 30, 30, 30, 28, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30 },
            new[] { 17, 28, 22, 16, 22, 28, 26, 26, 24, 28, 24, 28, 22, 24, 24, 30, 28, 28, 26, 28, 30, 24, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30, 30 }
        };
        private static readonly int[][] Blocks =
        {
            new[] { 1, 1, 1, 1, 1, 2, 2, 2, 2, 4, 4, 4, 4, 4, 6, 6, 6, 6, 7, 8, 8, 9, 9, 10, 12, 12, 12, 13, 14, 15, 16, 17, 18, 19, 19, 20, 21, 22, 24, 25 },
            new[] { 1, 1, 1, 2, 2, 4, 4, 4, 5, 5, 5, 8, 9, 9, 10, 10, 11, 13, 14, 16, 17, 17, 18, 20, 21, 23, 25, 26, 28, 29, 31, 33, 35, 37, 38, 40, 43, 45, 47, 49 },
            new[] { 1, 1, 2, 2, 4, 4, 6, 6, 8, 8, 8, 10, 12, 16, 12, 17, 16, 18, 21, 20, 23, 23, 25, 27, 29, 34, 34, 35, 38, 40, 43, 45, 48, 51, 53, 56, 59, 62, 65, 68 },
            new[] { 1, 1, 2, 4, 4, 4, 5, 6, 8, 8, 11, 11, 16, 16, 18, 16, 19, 21, 25, 25, 25, 34, 30, 32, 35, 37, 40, 42, 45, 48, 51, 54, 57, 60, 63, 66, 70, 74, 77, 81 }
        };
        private static readonly int[] LevelOf = { 1, 0, 3, 2 }; // the two level bits, to the order above

        private static string Decode(bool[,] grid, int version)
        {
            int size = 17 + 4 * version, one = 0, two = 0, format = -1, closest = 4;
            for (int i = 0; i < 15; i++)
            {
                bool first = i < 6 ? grid[8, i] : i < 8 ? grid[8, i + 1] : i == 8 ? grid[7, 8] : grid[14 - i, 8];
                bool second = i < 8 ? grid[size - 1 - i, 8] : grid[8, size - 15 + i];
                if (first) one |= 1 << i;
                if (second) two |= 1 << i;
            }
            for (int f = 0; f < 32; f++)
            {
                int rest = f;
                for (int i = 0; i < 10; i++) rest = (rest << 1) ^ ((rest >> 9) * 0x537);
                int bits = (f << 10 | rest) ^ 0x5412, wrong = Math.Min(CountBits(bits ^ one), CountBits(bits ^ two));
                if (wrong < closest) { closest = wrong; format = f; }
            }
            if (format < 0) return null;
            int level = LevelOf[format >> 3], mask = format & 7;

            bool[,] taken = Patterns(version);
            var bytes = new List<byte>();
            int value = 0, count = 0;
            for (int right = size - 1; right >= 1; right -= 2)
            {
                if (right == 6) right = 5;
                for (int step = 0; step < size; step++)
                    for (int j = 0; j < 2; j++)
                    {
                        int x = right - j, y = ((right + 1) & 2) == 0 ? size - 1 - step : step;
                        if (taken[x, y]) continue;
                        value = value << 1 | (grid[x, y] != Masked(mask, x, y) ? 1 : 0);
                        if (++count == 8) { bytes.Add((byte)value); value = count = 0; }
                    }
            }

            // The blocks are woven together: byte 1 of each, byte 2 of each…; the last blocks may be one data byte longer.
            int blocks = Blocks[level][version - 1], check = CheckBytes[level][version - 1], shorter = blocks - bytes.Count % blocks, data = bytes.Count / blocks - check, next = 0;
            var all = new byte[blocks][];
            for (int b = 0; b < blocks; b++) all[b] = new byte[data + check + (b < shorter ? 0 : 1)];
            for (int i = 0; i <= data; i++) for (int b = 0; b < blocks; b++) if (i < data || b >= shorter) all[b][i] = bytes[next++];
            for (int i = 0; i < check; i++) for (int b = 0; b < blocks; b++) all[b][all[b].Length - check + i] = bytes[next++];
            var text = new List<byte>();
            foreach (byte[] block in all)
            {
                if (!Correct(block, check)) return null;
                for (int i = 0; i < block.Length - check; i++) text.Add(block[i]);
            }
            return ReadText(text, version);
        }

        private static int CountBits(int value) { int n = 0; for (; value != 0; value &= value - 1) n++; return n; }

        private static bool Masked(int mask, int x, int y)
        {
            switch (mask)
            {
                case 0: return (x + y) % 2 == 0;
                case 1: return y % 2 == 0;
                case 2: return x % 3 == 0;
                case 3: return (x + y) % 3 == 0;
                case 4: return (x / 3 + y / 2) % 2 == 0;
                case 5: return x * y % 2 + x * y % 3 == 0;
                case 6: return (x * y % 2 + x * y % 3) % 2 == 0;
                default: return ((x + y) % 2 + x * y % 3) % 2 == 0;
            }
        }

        // The squares that hold fixed patterns instead of data.
        private static bool[,] Patterns(int version)
        {
            int size = 17 + 4 * version;
            var taken = new bool[size, size];
            Action<int, int, int, int> take = (left, top, width, height) => { for (int x = left; x < left + width; x++) for (int y = top; y < top + height; y++) taken[x, y] = true; };
            take(0, 0, 9, 9); take(size - 8, 0, 8, 9); take(0, size - 8, 9, 8);
            take(6, 0, 1, size); take(0, 6, size, 1);
            if (version >= 7) { take(size - 11, 0, 3, 6); take(0, size - 11, 6, 3); }
            if (version == 1) return taken;
            int number = version / 7 + 2, gap = version == 32 ? 26 : (version * 4 + number * 2 + 1) / (number * 2 - 2) * 2;
            var at = new int[number];
            at[0] = 6;
            for (int i = number - 1, place = size - 7; i >= 1; i--, place -= gap) at[i] = place;
            for (int i = 0; i < number; i++)
                for (int j = 0; j < number; j++)
                    if (!(i == 0 && j == 0 || i == 0 && j == number - 1 || i == number - 1 && j == 0)) take(at[i] - 2, at[j] - 2, 5, 5);
            return taken;
        }

        // ---- Reed–Solomon error correction in GF(256) ----
        private static readonly int[] Exp = new int[512], Log = new int[256];
        static QrReader()
        {
            for (int i = 0, x = 1; i < 255; i++) { Exp[i] = Exp[i + 255] = x; Log[x] = i; x <<= 1; if (x > 255) x ^= 0x11D; }
        }
        private static int Times(int a, int b) { return a == 0 || b == 0 ? 0 : Exp[Log[a] + Log[b]]; }

        private static int[] Syndromes(byte[] block, int check)
        {
            var s = new int[check];
            bool clean = true;
            for (int i = 0; i < check; i++)
            {
                foreach (byte b in block) s[i] = Times(s[i], Exp[i]) ^ b;
                if (s[i] != 0) clean = false;
            }
            return clean ? null : s;
        }

        private static bool Correct(byte[] block, int check)
        {
            int[] s = Syndromes(block, check);
            if (s == null) return true;
            // Berlekamp–Massey: the polynomial whose roots say where the errors are.
            int[] where = new int[check + 1], before = new int[check + 1];
            where[0] = before[0] = 1;
            int errors = 0, shift = 1, last = 1;
            for (int n = 0; n < check; n++)
            {
                int off = s[n];
                for (int i = 1; i <= errors; i++) off ^= Times(where[i], s[n - i]);
                if (off == 0) { shift++; continue; }
                var copy = (int[])where.Clone();
                int by = Times(off, Exp[255 - Log[last]]);
                for (int i = 0; i + shift <= check; i++) where[i + shift] ^= Times(by, before[i]);
                if (2 * errors > n) { shift++; continue; }
                errors = n + 1 - errors;
                before = copy;
                last = off;
                shift = 1;
            }
            if (errors * 2 > check) return false;
            for (int i = 0; i < block.Length; i++)
            {
                int power = (block.Length - 1 - i) % 255, inverse = (255 - power) % 255, sum = 0, slope = 0, size = 0;
                for (int k = 0; k <= errors; k++) sum ^= Times(where[k], Exp[inverse * k % 255]);
                if (sum != 0) continue;
                for (int k = 1; k <= errors; k += 2) slope ^= Times(where[k], Exp[inverse * (k - 1) % 255]);
                for (int k = 0; k < errors; k++)
                {
                    int part = 0;
                    for (int j = 0; j <= k; j++) part ^= Times(where[j], s[k - j]);
                    size ^= Times(part, Exp[inverse * k % 255]);
                }
                if (slope == 0) return false;
                block[i] ^= (byte)Times(Exp[power], Times(size, Exp[255 - Log[slope]]));
            }
            return Syndromes(block, check) == null;
        }

        private static string ReadText(List<byte> data, int version)
        {
            int at = 0, end = data.Count * 8;
            Func<int, int> take = count =>
            {
                int value = 0;
                for (; count > 0; count--, at++) value = value << 1 | (at < end ? data[at / 8] >> (7 - at % 8) & 1 : 0);
                return value;
            };
            const string Signs = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ $%*+-./:";
            int range = version < 10 ? 0 : version < 27 ? 1 : 2;
            var text = new StringBuilder();
            var bytes = new List<byte>(); // gathered, as one character may be split over two parts
            Action flush = () =>
            {
                if (bytes.Count == 0) return;
                try { text.Append(new UTF8Encoding(false, true).GetString(bytes.ToArray())); }
                catch (DecoderFallbackException) { text.Append(Encoding.GetEncoding(1252).GetString(bytes.ToArray())); }
                bytes.Clear();
            };
            while (at + 4 <= end)
            {
                int mode = take(4);
                if (mode == 0) break;
                if (mode != 4 && mode != 3) flush();
                if (mode == 1)
                {
                    int left = take(new[] { 10, 12, 14 }[range]);
                    for (; left >= 3 && at < end; left -= 3) text.Append(take(10).ToString("000", CultureInfo.InvariantCulture));
                    if (left == 2) text.Append(take(7).ToString("00", CultureInfo.InvariantCulture));
                    else if (left == 1) text.Append(take(4).ToString(CultureInfo.InvariantCulture));
                }
                else if (mode == 2)
                {
                    int left = take(new[] { 9, 11, 13 }[range]);
                    for (; left >= 2 && at < end; left -= 2) { int pair = take(11); if (pair >= 45 * 45) return null; text.Append(Signs[pair / 45]).Append(Signs[pair % 45]); }
                    if (left == 1) { int sign = take(6); if (sign >= 45) return null; text.Append(Signs[sign]); }
                }
                else if (mode == 4) for (int left = take(range == 0 ? 8 : 16); left > 0 && at < end; left--) bytes.Add((byte)take(8));
                else if (mode == 8)
                {
                    for (int left = take(new[] { 8, 10, 12 }[range]); left > 0 && at < end; left--)
                    {
                        int pair = take(13);
                        pair = pair / 0xC0 << 8 | pair % 0xC0;
                        pair += pair < 0x1F00 ? 0x8140 : 0xC140;
                        text.Append(Encoding.GetEncoding(932).GetString(new[] { (byte)(pair >> 8), (byte)pair }));
                    }
                }
                else if (mode == 7) { int first = take(8); if ((first & 0x80) != 0) take((first & 0x40) == 0 ? 8 : 16); } // names an encoding; UTF-8 is told by its bytes
                else if (mode == 3) take(16); // one of several codes that belong together: each is read by itself
                else if (mode == 9) take(8);
                else if (mode != 5) return null;
            }
            flush();
            return text.ToString();
        }
    }

    // A bank transfer code (VietQR: the EMVCo layout, with NAPAS's own fields for the account).
    internal sealed class BankTransfer
    {
        internal string Bank, Account, Message;
        internal decimal? Amount;

        private static readonly Dictionary<string, string> Banks = new Dictionary<string, string>
        {
            { "970436", "Vietcombank" }, { "970415", "VietinBank" }, { "970418", "BIDV" }, { "970405", "Agribank" }, { "970407", "Techcombank" }, { "970422", "MB Bank" },
            { "970416", "ACB" }, { "970432", "VPBank" }, { "970423", "TPBank" }, { "970403", "Sacombank" }, { "970437", "HDBank" }, { "970441", "VIB" },
            { "970443", "SHB" }, { "970431", "Eximbank" }, { "970426", "MSB" }, { "970448", "OCB" }, { "970440", "SeABank" }, { "970449", "LPBank" }
        };

        // Null when the text is something else, or fails its own checksum.
        internal static BankTransfer Parse(string text)
        {
            if (!text.StartsWith("000201", StringComparison.Ordinal) || text.Length < 12 || text.Substring(text.Length - 8, 4) != "6304") return null;
            int crc = 0xFFFF;
            foreach (byte b in Encoding.UTF8.GetBytes(text.Substring(0, text.Length - 4)))
            {
                crc ^= b << 8;
                for (int i = 0; i < 8; i++) crc = (crc & 0x8000) != 0 ? (crc << 1 ^ 0x1021) & 0xFFFF : crc << 1;
            }
            if (!string.Equals(crc.ToString("X4"), text.Substring(text.Length - 4), StringComparison.OrdinalIgnoreCase)) return null;
            string bank = Field(Field(Field(text, "38"), "01"), "00"), account = Field(Field(Field(text, "38"), "01"), "01"), name;
            if (Field(Field(text, "38"), "00") != "A000000727" || bank == null || account == null) return null;
            decimal amount;
            return new BankTransfer
            {
                Bank = Banks.TryGetValue(bank, out name) ? name : "Mã ngân hàng " + bank, Account = account, Message = Field(Field(text, "62"), "08"),
                Amount = decimal.TryParse(Field(text, "54"), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out amount) ? amount : (decimal?)null
            };
        }

        // Fields follow one another: two digits of name, two of length, the value.
        private static string Field(string text, string name)
        {
            int length;
            for (int at = 0; text != null && at + 4 <= text.Length; at += 4 + length)
            {
                if (!int.TryParse(text.Substring(at + 2, 2), NumberStyles.None, CultureInfo.InvariantCulture, out length) || at + 4 + length > text.Length) return null;
                if (text.Substring(at, 2) == name) return text.Substring(at + 4, length);
            }
            return null;
        }
    }
}
