// Lucian UX/UI Prompt #479 · MIT License (c) 2026 Seokwoooo · https://lucianlabs.dev/uxui-prompt/#479
using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Forms;

// HSV colour picker for the screenshot toolbar: saturation–value square, hue bar, HEX field and four swatches.
// A port of the HTML original to GDI+, since the capture overlay is a WinForms window. Same sizes, curves and timings:
// handles glide to a new spot in .55 s with a springy overshoot and plump up while pressed.
namespace VietDang.VTool.Wpf
{
    // Rounded corners for the small popups. A window Region cuts its corners pixel by pixel, which looks jagged;
    // Windows 11 draws rounded window corners itself, smoothed, with a thin border. Older Windows keep the Region.
    internal static class WindowCorners
    {
        [System.Runtime.InteropServices.DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        internal static void Round(Form form, int fallbackRadius)
        {
            int round = 2, border = 0x003A3A40; // DWMWCP_ROUND; COLORREF 0x00BBGGRR of a soft grey edge
            if (DwmSetWindowAttribute(form.Handle, 33, ref round, 4) == 0)
            {
                DwmSetWindowAttribute(form.Handle, 34, ref border, 4); // DWMWA_BORDER_COLOR
                return;
            }
            var path = new GraphicsPath();
            int d = fallbackRadius * 2, w = form.Width, h = form.Height;
            path.AddArc(0, 0, d, d, 180, 90);
            path.AddArc(w - d, 0, d, d, 270, 90);
            path.AddArc(w - d, h - d, d, d, 0, 90);
            path.AddArc(0, h - d, d, d, 90, 90);
            path.CloseFigure();
            form.Region = new Region(path);
        }
    }

    internal sealed class ColorPicker : Form
    {
        // The overlay is always dark, so the prompt's dark token values are used, mapped onto the toolbar's colours.
        private static readonly Color Surface = Color.FromArgb(40, 40, 44), Surface2 = Color.FromArgb(54, 54, 60);
        private static readonly Color Ink = Color.FromArgb(0xF4, 0xF0, 0xE8), Ink3 = Color.FromArgb(107, 0xF4, 0xF0, 0xE8);
        private static readonly Color Line = Color.FromArgb(20, 255, 255, 255), Line2 = Color.FromArgb(41, 255, 255, 255);
        private static readonly Color Accent = Color.FromArgb(59, 130, 246), AccentSoft = Color.FromArgb(38, 59, 130, 246), Danger = Color.FromArgb(0xFF, 0x7D, 0x8C);
        private static readonly Color DarkText = Color.FromArgb(0x16, 0x15, 0x1B);
        // The annotation colours people use most; black and white are the square's corners or the HEX field.
        private static readonly string[] Swatches = { "E53935", "FDD835", "43A047", "1E88E5" };

        private static readonly Rectangle SvRect = new Rectangle(14, 14, 256, 140), HueRect = new Rectangle(14, 168, 256, 14);
        private static readonly Rectangle PreviewRect = new Rectangle(14, 196, 44, 32), HexRect = new Rectangle(66, 196, 89, 32);
        private const int FocusSv = 0, FocusHue = 1, FocusHex = 2, FocusSwatch = 3;

        // cubic-bezier curves from the original CSS
        private static readonly double[] Glide = { .34, 1.45, .5, 1 }, Plump = { .34, 1.9, .5, 1 }, Pop = { .34, 1.8, .5, 1 };
        private static readonly double[] CssEase = { .25, .1, .25, 1 }, Shake = { .36, .07, .19, .97 };

        private readonly TextBox _hex = new TextBox();
        private readonly Timer _tick = new Timer { Interval = 15 };
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly bool _motion = MotionEnabled();
        private readonly Anim _svX = new Anim(), _svY = new Anim(), _hueX = new Anim(), _svScale = new Anim(1), _hueScale = new Anim(1), _textDark = new Anim();
        private readonly Anim[] _swScale = { new Anim(1), new Anim(1), new Anim(1), new Anim(1) }, _ringOpacity = new Anim[4], _ringScale = new Anim[4];
        private readonly bool[] _pressed = new bool[4];
        private Bitmap _square, _hueBar;
        private double _h, _s, _v, _shakeStart = -1, _squareHue = -1;
        private int _drag = -1, _focus = FocusSv, _hover = -1, _down = -1;
        private bool _moved, _focusVisible, _bad;
        private Point _press;

        internal event Action<Color> Picked;
        internal Color Value { get { return ToColor(_h, _s, _v); } }

        internal ColorPicker(Color start)
        {
            for (int i = 0; i < 4; i++) { _ringOpacity[i] = new Anim(); _ringScale[i] = new Anim(.7); }
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            ShowInTaskbar = false;
            TopMost = true;
            KeyPreview = true;
            BackColor = Surface;
            ClientSize = new Size(284, 242);
            Text = "Chọn màu";
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);


            _hex.BorderStyle = BorderStyle.None;
            _hex.BackColor = Surface2;
            _hex.ForeColor = Ink;
            _hex.Font = new Font("Segoe UI Semibold", 13f, GraphicsUnit.Pixel);
            _hex.MaxLength = 7;
            _hex.CharacterCasing = CharacterCasing.Upper;
            _hex.AccessibleName = "Mã màu HEX";
            _hex.Bounds = new Rectangle(HexRect.X + 21, 0, HexRect.Width - 25, 20);
            _hex.Top = HexRect.Y + (HexRect.Height - _hex.PreferredHeight) / 2;
            _hex.TextChanged += (s, e) =>
            {
                if (_syncing) return;
                _bad = false;
                string text = _hex.Text.Trim();
                if (Regex.IsMatch(text, "^#?[0-9A-F]{6}$")) SetHex(text, true);
                Invalidate();
            };
            _hex.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Commit(); } };
            _hex.GotFocus += (s, e) => { _focus = FocusHex; Invalidate(); };
            _hex.LostFocus += (s, e) => { Commit(); Invalidate(); };
            Controls.Add(_hex);
            AccessibleName = "Chọn màu";

            _tick.Tick += (s, e) => { Invalidate(); if (!Animating()) _tick.Stop(); };
            SetHex(start.R.ToString("X2") + start.G.ToString("X2") + start.B.ToString("X2"), false);
            // The first frame shows the handles in place, not gliding in from the corner.
            _svX.Jump(_s); _svY.Jump(1 - _v); _hueX.Jump(_h / 360);
            for (int i = 0; i < 4; i++) { _ringOpacity[i].Jump(_ringOpacity[i].Target); _ringScale[i].Jump(_ringScale[i].Target); }
            _textDark.Jump(_textDark.Target);
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); WindowCorners.Round(this, 20); }

        protected override void OnShown(EventArgs e) { base.OnShown(e); ActiveControl = null; Activate(); }
        protected override void OnDeactivate(EventArgs e) { base.OnDeactivate(e); Close(); } // a click anywhere else closes it

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _tick.Dispose();
                if (_square != null) _square.Dispose();
                if (_hueBar != null) _hueBar.Dispose();
                _hex.Font.Dispose();
            }
            base.Dispose(disposing);
        }

        // ---- colour model -------------------------------------------------------------------------------------
        private bool _syncing;

        private static Color ToColor(double h, double s, double v)
        {
            Func<double, int> f = n =>
            {
                double k = (n + h / 60) % 6;
                return (int)Math.Round((v - v * s * Math.Max(0, Math.Min(Math.Min(k, 4 - k), 1))) * 255);
            };
            return Color.FromArgb(f(5), f(3), f(1));
        }

        private static string Hex(Color c) { return c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2"); }

        private static double Luminance(Color c)
        {
            Func<int, double> lin = x => { double v = x / 255.0; return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4); };
            return 0.2126 * lin(c.R) + 0.7152 * lin(c.G) + 0.0722 * lin(c.B);
        }

        private bool SetHex(string text, bool fromInput)
        {
            Match m = Regex.Match(text ?? "", "^#?([0-9a-fA-F]{3}|[0-9a-fA-F]{6})$");
            if (!m.Success) return false;
            string s = m.Groups[1].Value;
            if (s.Length == 3) s = new string(new[] { s[0], s[0], s[1], s[1], s[2], s[2] });
            double r = int.Parse(s.Substring(0, 2), NumberStyles.HexNumber) / 255.0, g = int.Parse(s.Substring(2, 2), NumberStyles.HexNumber) / 255.0, b = int.Parse(s.Substring(4, 2), NumberStyles.HexNumber) / 255.0;
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min, h = 0;
            if (d > 0) h = max == r ? ((g - b) / d) % 6 : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
            double sat = max > 0 ? d / max : 0;
            if (sat > 0 && max > 0) _h = (h * 60 + 360) % 360; // greys keep the current hue
            _s = sat;
            _v = max;
            Changed(fromInput);
            return true;
        }

        // Moves everything to the current colour: the handles glide unless they are being dragged.
        private void Changed(bool fromInput)
        {
            double now = Now();
            Color c = Value;
            string hex = Hex(c);
            Retarget(_svX, _s, _drag == FocusSv && _moved, now);
            Retarget(_svY, 1 - _v, _drag == FocusSv && _moved, now);
            Retarget(_hueX, _h / 360, _drag == FocusHue && _moved, now);
            double l = Luminance(c);
            double dark = (l + 0.05) / 0.05 > 1.05 / (l + 0.05) ? 1 : 0;
            if (_textDark.Target != dark) _textDark.Go(dark, Ms(250), CssEase, now);
            for (int i = 0; i < 4; i++)
            {
                double on = Swatches[i] == hex ? 1 : 0;
                if (_ringOpacity[i].Target == on) continue;
                _ringOpacity[i].Go(on, Ms(200), CssEase, now);
                _ringScale[i].Go(on == 1 ? 1 : .7, Ms(400), Pop, now);
            }
            if (!fromInput) { _syncing = true; _hex.Text = hex; _hex.SelectionStart = _hex.Text.Length; _syncing = false; }
            if (Picked != null) Picked(c);
            Animate();
        }

        private void Retarget(Anim a, double target, bool dragging, double now)
        {
            if (dragging) a.Jump(target);
            else if (a.Target != target) a.Go(target, Ms(550), Glide, now);
        }

        private void Commit()
        {
            if (SetHex(_hex.Text.Trim(), false)) return;
            _bad = true;
            _shakeStart = Now();
            Changed(false); // the field shows the last good colour again
            _bad = true;
            Animate();
        }

        // ---- mouse --------------------------------------------------------------------------------------------
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            _focusVisible = false;
            _press = e.Location;
            _moved = false;
            if (Rectangle.Inflate(SvRect, 0, 0).Contains(e.Location) || Near(e.Location, HandleCenter(FocusSv))) _drag = FocusSv;
            else if (Rectangle.Inflate(HueRect, 0, 4).Contains(e.Location)) _drag = FocusHue;
            else
            {
                for (int i = 0; i < 4; i++)
                    if (Inside(e.Location, SwatchRect(i))) { _down = i; _pressed[i] = true; _swScale[i].Go(.9, Ms(100), Pop, Now()); Animate(); }
                return;
            }
            _focus = _drag;
            ActiveControl = null;
            Focus();
            (_drag == FocusSv ? _svScale : _hueScale).Go(1.28, Ms(450), Plump, Now());
            At(e.Location);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_drag >= 0)
            {
                if (Math.Abs(e.X - _press.X) + Math.Abs(e.Y - _press.Y) > 3) _moved = true;
                At(e.Location);
                return;
            }
            int hover = -1;
            for (int i = 0; i < 4; i++) if (Inside(e.Location, SwatchRect(i))) hover = i;
            if (hover != _hover)
            {
                if (_hover >= 0 && !_pressed[_hover]) _swScale[_hover].Go(1, Ms(400), Pop, Now());
                if (hover >= 0 && !_pressed[hover]) _swScale[hover].Go(1.15, Ms(400), Pop, Now());
                _hover = hover;
                Animate();
            }
            Cursor = SvRect.Contains(e.Location) ? Cursors.Cross : HueRect.Contains(e.Location) || hover >= 0 ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (_drag >= 0)
            {
                (_drag == FocusSv ? _svScale : _hueScale).Go(1, Ms(450), Plump, Now());
                _drag = -1;
                _moved = false;
                Animate();
            }
            if (_down >= 0)
            {
                int i = _down;
                _down = -1;
                _pressed[i] = false;
                _swScale[i].Go(i == _hover ? 1.15 : 1, Ms(400), Pop, Now());
                if (Inside(e.Location, SwatchRect(i))) { _focus = FocusSwatch + i; SetHex(Swatches[i], false); }
                Animate();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hover >= 0 && !_pressed[_hover]) { _swScale[_hover].Go(1, Ms(400), Pop, Now()); Animate(); }
            _hover = -1;
        }

        private void At(Point p)
        {
            double x = Math.Max(0, Math.Min(1, (p.X - (_drag == FocusSv ? SvRect.X : HueRect.X)) / (double)SvRect.Width));
            double y = Math.Max(0, Math.Min(1, (p.Y - SvRect.Y) / (double)SvRect.Height));
            if (_drag == FocusSv) { _s = x; _v = 1 - y; }
            else _h = Math.Min(359.9, x * 360);
            Changed(false);
        }

        // ---- keyboard -----------------------------------------------------------------------------------------
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            Keys key = keyData & Keys.KeyCode;
            if (key == Keys.Escape) { Close(); return true; }
            if (key == Keys.Tab)
            {
                int count = FocusSwatch + 4;
                _focus = ((keyData & Keys.Shift) != 0 ? _focus + count - 1 : _focus + 1) % count;
                _focusVisible = true;
                if (_focus == FocusHex) { _hex.Focus(); _hex.SelectAll(); }
                else { ActiveControl = null; Focus(); }
                Invalidate();
                return true;
            }
            if (_focus == FocusHex) return base.ProcessCmdKey(ref msg, keyData);
            if (_focus >= FocusSwatch && (key == Keys.Enter || key == Keys.Space)) { SetHex(Swatches[_focus - FocusSwatch], false); return true; }
            int step = (keyData & Keys.Shift) != 0 ? 10 : 1, dx = 0, dy = 0;
            switch (key)
            {
                case Keys.Left: dx = -step; break;
                case Keys.Right: dx = step; break;
                case Keys.Up: dy = step; break;
                case Keys.Down: dy = -step; break;
                case Keys.Home: dx = dy = -1000; break;
                case Keys.End: dx = dy = 1000; break;
                default: return base.ProcessCmdKey(ref msg, keyData);
            }
            _focusVisible = true;
            if (_focus == FocusSv) { _s = Math.Max(0, Math.Min(1, _s + dx / 100.0)); _v = Math.Max(0, Math.Min(1, _v + dy / 100.0)); }
            else if (_focus == FocusHue) _h = Math.Max(0, Math.Min(359, _h + dx + dy));
            else return true;
            Changed(false);
            return true;
        }

        // ---- painting -----------------------------------------------------------------------------------------
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            double now = Now();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;


            if (_square == null || _squareHue != _h) BuildSquare();
            if (_hueBar == null) BuildHueBar();
            DrawImageRounded(g, _square, SvRect, 12);
            DrawImageRounded(g, _hueBar, HueRect, 7);

            DrawHandle(g, HandleCenter(FocusSv, now), Value, _svScale.Value(now), _focusVisible && _focus == FocusSv);
            DrawHandle(g, HandleCenter(FocusHue, now), ToColor(_h, 1, 1), _hueScale.Value(now), _focusVisible && _focus == FocusHue);

            // Preview chip: "Aa" in whichever of white and near-black reads better on the colour.
            using (GraphicsPath chip = Rounded(PreviewRect, 10))
            using (var fill = new SolidBrush(Value)) g.FillPath(fill, chip);
            using (GraphicsPath chip = Rounded(PreviewRect, 10))
            using (var edge = new Pen(Color.FromArgb(20, 0, 0, 0))) g.DrawPath(edge, chip);
            Color text = Mix(Color.White, DarkText, _textDark.Value(now));
            using (var font = new Font("Segoe UI", 14f, FontStyle.Bold, GraphicsUnit.Pixel))
                TextRenderer.DrawText(g, "Aa", font, PreviewRect, text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            // HEX field, which shakes when Enter or leaving it finds an invalid code.
            int shake = ShakeOffset(now);
            Rectangle box = HexRect;
            box.Offset(shake, 0);
            if (_hex.Left != box.X + 21) _hex.Left = box.X + 21;
            bool focused = _hex.Focused;
            if (focused && !_bad) using (GraphicsPath glow = Rounded(Rectangle.Inflate(box, 3, 3), 13)) using (var soft = new SolidBrush(AccentSoft)) g.FillPath(soft, glow);
            using (GraphicsPath field = Rounded(box, 10))
            {
                using (var back = new SolidBrush(Surface2)) g.FillPath(back, field);
                using (var edge = new Pen(_bad ? Danger : focused ? Accent : Line2)) g.DrawPath(edge, field);
            }
            using (var font = new Font("Segoe UI Semibold", 13f, GraphicsUnit.Pixel))
                TextRenderer.DrawText(g, "#", font, new Rectangle(box.X + 9, box.Y, 14, box.Height), Ink3, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            for (int i = 0; i < 4; i++)
            {
                Color sw = ColorTranslator.FromHtml("#" + Swatches[i]);
                Rectangle r = SwatchRect(i);
                PointF c = new PointF(r.X + r.Width / 2f, r.Y + r.Height / 2f);
                float k = (float)_swScale[i].Value(now), rad = 10.5f * k;
                using (var fill = new SolidBrush(sw)) g.FillEllipse(fill, c.X - rad, c.Y - rad, rad * 2, rad * 2);
                using (var edge = new Pen(Color.FromArgb(26, 0, 0, 0))) g.DrawEllipse(edge, c.X - rad + .5f, c.Y - rad + .5f, rad * 2 - 1, rad * 2 - 1);
                double opacity = _ringOpacity[i].Value(now);
                if (opacity > 0.01)
                {
                    float ring = (10.5f + 3.5f) * (float)_ringScale[i].Value(now) * k;
                    using (var pen = new Pen(Color.FromArgb((int)(Math.Min(1, opacity) * 255), sw), 1.5f)) g.DrawEllipse(pen, c.X - ring, c.Y - ring, ring * 2, ring * 2);
                }
                if (_focusVisible && _focus == FocusSwatch + i)
                    using (var pen = new Pen(Accent, 2)) g.DrawEllipse(pen, c.X - 16.5f, c.Y - 16.5f, 33, 33);
            }
        }

        private void DrawHandle(Graphics g, PointF c, Color fill, double scale, bool focus)
        {
            float k = (float)scale, r = 11 * k;
            using (var shadow = new SolidBrush(Color.FromArgb(45, 0, 0, 0))) g.FillEllipse(shadow, c.X - r - 4, c.Y - r, (r + 4) * 2, (r + 4) * 2 + 2);
            float outer = r + (focus ? 5 : 4);
            using (var ring = new SolidBrush(focus ? Accent : Color.FromArgb(46, 0, 0, 0))) g.FillEllipse(ring, c.X - outer, c.Y - outer, outer * 2, outer * 2);
            float white = r + 3;
            g.FillEllipse(Brushes.White, c.X - white, c.Y - white, white * 2, white * 2);
            using (var brush = new SolidBrush(fill)) g.FillEllipse(brush, c.X - r, c.Y - r, r * 2, r * 2);
        }

        private PointF HandleCenter(int which, double now)
        {
            if (which == FocusSv) return new PointF(SvRect.X + (float)_svX.Value(now) * SvRect.Width, SvRect.Y + (float)_svY.Value(now) * SvRect.Height);
            return new PointF(HueRect.X + (float)_hueX.Value(now) * HueRect.Width, HueRect.Y + HueRect.Height / 2f);
        }
        private PointF HandleCenter(int which) { return HandleCenter(which, Now()); }

        private void BuildSquare()
        {
            if (_square != null) _square.Dispose();
            _squareHue = _h;
            _square = new Bitmap(SvRect.Width, SvRect.Height);
            using (Graphics g = Graphics.FromImage(_square))
            {
                var area = new Rectangle(0, 0, SvRect.Width, SvRect.Height);
                using (var across = new LinearGradientBrush(area, Color.White, ToColor(_h, 1, 1), LinearGradientMode.Horizontal)) g.FillRectangle(across, area);
                using (var down = new LinearGradientBrush(area, Color.FromArgb(0, 0, 0, 0), Color.Black, LinearGradientMode.Vertical)) g.FillRectangle(down, area);
            }
        }

        private void BuildHueBar()
        {
            _hueBar = new Bitmap(HueRect.Width, HueRect.Height);
            using (Graphics g = Graphics.FromImage(_hueBar))
            {
                var area = new Rectangle(0, 0, HueRect.Width, HueRect.Height);
                using (var brush = new LinearGradientBrush(area, Color.Red, Color.Red, LinearGradientMode.Horizontal))
                {
                    brush.InterpolationColors = new ColorBlend
                    {
                        Colors = new[] { Color.Red, Color.Yellow, Color.Lime, Color.Cyan, Color.Blue, Color.Magenta, Color.Red },
                        Positions = new[] { 0f, 1 / 6f, 2 / 6f, 3 / 6f, 4 / 6f, 5 / 6f, 1f }
                    };
                    g.FillRectangle(brush, area);
                }
            }
        }

        private static void DrawImageRounded(Graphics g, Bitmap image, Rectangle r, int radius)
        {
            using (var brush = new TextureBrush(image))
            using (GraphicsPath path = Rounded(r, radius))
            {
                brush.TranslateTransform(r.X, r.Y);
                g.FillPath(brush, path);
                using (var edge = new Pen(Color.FromArgb(20, 0, 0, 0))) g.DrawPath(edge, path);
            }
        }

        // ---- motion -------------------------------------------------------------------------------------------
        // Windows' "Show animations" setting is the desktop's prefers-reduced-motion.
        [DllImport("user32.dll")] private static extern bool SystemParametersInfo(int action, int param, out bool value, int ini);
        private static bool MotionEnabled()
        {
            bool on;
            return !SystemParametersInfo(0x1042 /* SPI_GETCLIENTAREAANIMATION */, 0, out on, 0) || on;
        }
        private double Ms(double ms) { return _motion ? ms : 0; }
        private double Now() { return _clock.Elapsed.TotalMilliseconds; }
        private void Animate() { Invalidate(); if (_motion && !_tick.Enabled) _tick.Start(); }

        private bool Animating()
        {
            double now = Now();
            if (_svX.Running(now) || _svY.Running(now) || _hueX.Running(now) || _svScale.Running(now) || _hueScale.Running(now) || _textDark.Running(now)) return true;
            for (int i = 0; i < 4; i++) if (_swScale[i].Running(now) || _ringOpacity[i].Running(now) || _ringScale[i].Running(now)) return true;
            return _shakeStart >= 0 && now - _shakeStart < 380;
        }

        // @keyframes u479-shake {25%,75% {-3px} 50% {3px}}, .38 s, the curve applied to each step as CSS does.
        private int ShakeOffset(double now)
        {
            if (_shakeStart < 0 || !_motion) return 0;
            double p = (now - _shakeStart) / 380;
            if (p >= 1) { _shakeStart = -1; return 0; }
            double[] stops = { 0, -3, 3, -3, 0 };
            int seg = Math.Min(3, (int)(p * 4));
            double local = Anim.Ease(Shake, p * 4 - seg);
            return (int)Math.Round(stops[seg] + (stops[seg + 1] - stops[seg]) * local);
        }

        private sealed class Anim
        {
            private double _from, _to, _start, _duration;
            private double[] _curve;
            internal Anim(double value = 0) { _from = _to = value; }
            internal double Target { get { return _to; } }
            internal void Jump(double value) { _from = _to = value; _duration = 0; }
            internal void Go(double target, double duration, double[] curve, double now)
            {
                _from = Value(now);   // like a CSS transition, a new target starts from where the value is now
                _to = target;
                _start = now;
                _duration = duration;
                _curve = curve;
            }
            internal bool Running(double now) { return _duration > 0 && now - _start < _duration; }
            internal double Value(double now)
            {
                if (_duration <= 0 || now - _start >= _duration) return _to;
                return _from + (_to - _from) * Ease(_curve, (now - _start) / _duration);
            }

            // cubic-bezier(x1, y1, x2, y2) at progress p: find t where x(t) = p, return y(t). y may pass 1: that is the overshoot.
            internal static double Ease(double[] c, double p)
            {
                if (p <= 0) return 0;
                if (p >= 1) return 1;
                double lo = 0, hi = 1, t = p;
                for (int i = 0; i < 20; i++)
                {
                    double x = Bezier(c[0], c[2], t) - p;
                    if (Math.Abs(x) < 1e-5) break;
                    if (x > 0) hi = t; else lo = t;
                    t = (lo + hi) / 2;
                }
                return Bezier(c[1], c[3], t);
            }
            private static double Bezier(double a, double b, double t) { return 3 * a * t * (1 - t) * (1 - t) + 3 * b * t * t * (1 - t) + t * t * t; }
        }

        // ---- helpers ------------------------------------------------------------------------------------------
        private static Rectangle SwatchRect(int i) { return new Rectangle(163 + i * 28, 201, 21, 21); }
        private static bool Inside(Point p, Rectangle r) { float dx = p.X - (r.X + r.Width / 2f), dy = p.Y - (r.Y + r.Height / 2f); return dx * dx + dy * dy <= 13 * 13; }
        private static bool Near(Point p, PointF c) { return Math.Abs(p.X - c.X) <= 12 && Math.Abs(p.Y - c.Y) <= 12; }
        private static Color Mix(Color a, Color b, double t)
        {
            t = Math.Max(0, Math.Min(1, t));
            return Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }

        private static GraphicsPath Rounded(Rectangle r, int radius)
        {
            var path = new GraphicsPath();
            int d = radius * 2;
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }
}
