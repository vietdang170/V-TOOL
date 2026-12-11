using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

// Full-screen QR scanner over a frozen screenshot, in the look of a banking app: a frame with a light sweeping through it.
// The whole screen is read at once; the frame then flies to the code it found. Several codes: click the one wanted. None:
// drag around the code, which reads just that part, enlarged.
namespace VietDang.VTool.Wpf
{
    internal sealed class QrScanner : Form
    {
        private static readonly Color Searching = Color.FromArgb(56, 189, 248), Line = Color.FromArgb(2, 132, 199), Found = Color.FromArgb(34, 197, 94);
        private readonly Bitmap _screen, _dimmed;
        private readonly Point _origin;
        private readonly float _ui;
        private readonly Font _hintFont;
        private readonly Timer _timer = new Timer { Interval = 15 };
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private double _last, _chosenAt;
        private RectangleF _frame;
        private Rectangle _painted;      // what the last picture of the frame and its hint covered
        private Point _pointer, _down;
        private bool _reading, _dragging;
        private string _hint = "Đang tìm mã QR…";
        private List<QrCode> _codes = new List<QrCode>();
        private QrCode _chosen;

        internal string Result { get; private set; } // null when closed without reading a code

        internal QrScanner()
        {
            Rectangle screen = SystemInformation.VirtualScreen;
            _origin = screen.Location;
            _screen = new Bitmap(screen.Width, screen.Height, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(_screen)) g.CopyFromScreen(screen.Location, Point.Empty, screen.Size, CopyPixelOperation.SourceCopy);
            _dimmed = _screen.Clone(new Rectangle(Point.Empty, screen.Size), PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(_dimmed))
            using (var shade = new SolidBrush(Color.FromArgb(150, 0, 0, 0))) g.FillRectangle(shade, 0, 0, screen.Width, screen.Height);
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) _ui = Math.Max(1f, g.DpiX / 96f);
            _hintFont = new Font("Segoe UI Semibold", 14f * _ui, GraphicsUnit.Pixel);

            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            Bounds = screen;
            TopMost = true;
            ShowInTaskbar = false;
            KeyPreview = true;
            Cursor = Cursors.Cross;
            Text = "V-TOOL quét mã QR";
            // Not a plain rectangle, so browsers below keep drawing their video: see CaptureOverlay.
            var shape = new Region(new Rectangle(0, 0, screen.Width, screen.Height));
            shape.Exclude(new Rectangle(screen.Width - 1, screen.Height - 1, 1, 1));
            Region = shape;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Opaque, true);

            _pointer = new Point(Cursor.Position.X - _origin.X, Cursor.Position.Y - _origin.Y);
            _frame = Target();
            _timer.Tick += (s, e) => Advance();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Activate();
            _clock.Restart();
            Look(new Rectangle(Point.Empty, _screen.Size), false);
            _timer.Start();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { _timer.Dispose(); _screen.Dispose(); _dimmed.Dispose(); _hintFont.Dispose(); }
            base.Dispose(disposing);
        }

        private double Now { get { return _clock.Elapsed.TotalSeconds; } }
        private int U(float value) { return (int)Math.Round(value * _ui); }

        // Reads a part of the screen on another thread, from a copy of its own.
        private void Look(Rectangle area, bool closely)
        {
            _reading = true;
            Bitmap copy = _screen.Clone(area, PixelFormat.Format32bppRgb);
            Task.Factory.StartNew(() => { using (copy) return QrReader.ReadClosely(copy); }).ContinueWith(task =>
            {
                if (IsDisposed) return;
                _reading = false;
                List<QrCode> codes = task.IsFaulted ? new List<QrCode>() : task.Result;
                foreach (QrCode code in codes) for (int i = 0; i < 4; i++) code.Corners[i] = new PointF(code.Corners[i].X + area.X, code.Corners[i].Y + area.Y);
                _codes = codes;
                _hint = codes.Count > 1 ? "Thấy " + codes.Count + " mã QR, bấm vào mã cần đọc" : codes.Count == 1 ? "Đã thấy mã QR"
                    : closely ? "Không đọc được mã trong khung. Hãy phóng to mã trên màn hình rồi quét lại · Esc để thoát" : "Chưa thấy mã QR. Kéo chuột khoanh quanh mã để quét kỹ hơn · Esc để thoát";
                Invalidate();
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        private static RectangleF Around(QrCode code, float margin)
        {
            float left = float.MaxValue, top = float.MaxValue, right = float.MinValue, bottom = float.MinValue;
            foreach (PointF p in code.Corners) { left = Math.Min(left, p.X); top = Math.Min(top, p.Y); right = Math.Max(right, p.X); bottom = Math.Max(bottom, p.Y); }
            return RectangleF.FromLTRB(left - margin, top - margin, right + margin, bottom + margin);
        }

        private QrCode CodeAt(Point at) { return _codes.Find(code => Around(code, U(12)).Contains(at)); }

        private Rectangle Dragged { get { return Rectangle.Intersect(new Rectangle(Point.Empty, _screen.Size), Rectangle.FromLTRB(Math.Min(_down.X, _pointer.X), Math.Min(_down.Y, _pointer.Y), Math.Max(_down.X, _pointer.X), Math.Max(_down.Y, _pointer.Y))); } }

        // Where the frame wants to be.
        private RectangleF Target()
        {
            QrCode code = _chosen ?? CodeAt(_pointer);
            if (code != null && (_chosen != null || _codes.Count > 1)) return Around(code, U(14));
            if (_dragging) return Dragged;
            return new RectangleF(_pointer.X - U(120), _pointer.Y - U(120), U(240), U(240));
        }

        private void Advance()
        {
            double now = Now, passed = now - _last;
            _last = now;
            if (_chosen == null && _codes.Count == 1 && now > 0.6) Choose(_codes[0]); // long enough to see that it scans
            RectangleF to = Target();
            float part = !Ui.Motion || _dragging ? 1 : (float)(1 - Math.Exp(-passed * 13));
            _frame = new RectangleF(_frame.X + (to.X - _frame.X) * part, _frame.Y + (to.Y - _frame.Y) * part, _frame.Width + (to.Width - _frame.Width) * part, _frame.Height + (to.Height - _frame.Height) * part);
            if (_chosen != null && now - _chosenAt > (Ui.Motion ? 1.9 : 0.6)) { _timer.Stop(); Result = _chosen.Text; Close(); return; }
            Rectangle area = Rectangle.Union(Rectangle.Inflate(Rectangle.Round(_frame), U(8), U(8)), HintBounds());
            Invalidate(Rectangle.Union(area, _painted.IsEmpty ? area : _painted));
            _painted = area;
        }

        private void Choose(QrCode code)
        {
            _chosen = code;
            _chosenAt = Now;
            _dragging = false;
            _hint = "Đang đọc mã…";
        }

        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); _pointer = e.Location; }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Right) { Close(); return; }
            if (e.Button != MouseButtons.Left || _chosen != null || _reading) return;
            QrCode code = CodeAt(e.Location);
            if (code != null) { Choose(code); return; }
            _down = _pointer = e.Location;
            _dragging = true;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!_dragging) return;
            _dragging = false;
            Rectangle area = Dragged;
            if (area.Width < 20 || area.Height < 20) return;
            _codes = new List<QrCode>();
            _hint = "Đang đọc vùng vừa khoanh…";
            Invalidate();
            Look(area, true);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape) Close();
        }

        // ---------- Drawing ----------

        private bool Locked { get { return _chosen != null && Now - _chosenAt > (Ui.Motion ? 1.3 : 0); } }

        private Rectangle HintBounds()
        {
            Size text = TextRenderer.MeasureText(Locked ? "Đã đọc xong" : _hint, _hintFont, Size.Empty, TextFormatFlags.NoPadding);
            int width = text.Width + U(28), height = text.Height + U(14);
            Rectangle monitor = Screen.FromPoint(new Point((int)(_frame.X + _frame.Width / 2) + _origin.X, (int)(_frame.Y + _frame.Height / 2) + _origin.Y)).Bounds;
            monitor.Offset(-_origin.X, -_origin.Y);
            int x = Math.Max(monitor.Left + U(8), Math.Min(monitor.Right - width - U(8), (int)(_frame.X + _frame.Width / 2 - width / 2f))), y = (int)_frame.Bottom + U(18);
            if (y + height > monitor.Bottom - U(8)) y = (int)_frame.Top - U(18) - height;
            return new Rectangle(x, Math.Max(monitor.Top + U(8), y), width, height);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.CompositingMode = CompositingMode.SourceCopy;
            g.DrawImage(_dimmed, e.ClipRectangle, e.ClipRectangle, GraphicsUnit.Pixel);
            g.CompositingMode = CompositingMode.SourceOver;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle frame = Rectangle.Round(_frame);
            float round = Math.Min(U(16), Math.Min(frame.Width, frame.Height) / 4f);
            Color tone = Locked ? Found : Searching;
            if (round >= 1)
            {
                // All that is inside keeps to the rounded shape the corners follow; their line covers the jagged edge of the clip.
                GraphicsState plain = g.Save();
                using (GraphicsPath shape = Rounded(frame, round)) g.SetClip(shape, CombineMode.Intersect);
                g.DrawImage(_screen, frame, frame, GraphicsUnit.Pixel);
                g.PixelOffsetMode = PixelOffsetMode.Half;
                if (Locked) DrawTick(g, frame);
                else if (Ui.Motion) DrawSweep(g, frame, tone);
                g.Restore(plain);
            }
            g.PixelOffsetMode = PixelOffsetMode.Half;

            if (_codes.Count > 1 && _chosen == null)
                using (var pen = new Pen(Searching, U(3)) { LineJoin = LineJoin.Round })
                    foreach (QrCode code in _codes) g.DrawPolygon(pen, code.Corners);

            if (round >= 1) DrawCorners(g, frame, round, tone);

            Rectangle hint = HintBounds();
            using (GraphicsPath pill = Rounded(hint, hint.Height / 2f))
            using (var back = new SolidBrush(Color.FromArgb(235, 24, 24, 27))) g.FillPath(back, pill);
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using (var centre = new StringFormat(StringFormatFlags.NoWrap) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                g.DrawString(Locked ? "Đã đọc xong" : _hint, _hintFont, Brushes.White, hint, centre);
        }

        // The light goes down and up, slowing at both ends, with its glow behind it.
        private void DrawSweep(Graphics g, Rectangle frame, Color tone)
        {
            double turn = Now / 1.7 * 2 * Math.PI;
            float at = frame.Top + frame.Height * (float)(0.5 - 0.46 * Math.Cos(turn)), glow = Math.Max(U(10), frame.Height * 0.3f);
            bool down = Math.Sin(turn) > 0;
            var trail = new RectangleF(frame.Left, down ? at - glow : at, frame.Width, glow);
            // One pixel larger than what it fills: a gradient repeats its first line at the far edge.
            using (var fade = new LinearGradientBrush(RectangleF.Inflate(trail, 0, 1), Color.FromArgb(down ? 0 : 160, tone), Color.FromArgb(down ? 160 : 0, tone), 90f)) g.FillRectangle(fade, trail);
            using (var line = new LinearGradientBrush(new RectangleF(frame.Left - 1, at - 1, frame.Width + 2, 2), tone, tone, 0f))
            {
                line.InterpolationColors = new ColorBlend { Colors = new[] { Color.FromArgb(0, Line), Line, Line, Color.FromArgb(0, Line) }, Positions = new[] { 0f, 0.1f, 0.9f, 1f } };
                g.FillRectangle(line, frame.Left, at - U(3) / 2f, frame.Width, U(3));
            }
        }

        private void DrawCorners(Graphics g, Rectangle frame, float round, Color tone)
        {
            float arm = Math.Min(U(30), Math.Min(frame.Width, frame.Height) / 3f);
            using (var pen = new Pen(tone, U(4)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                for (int i = 0; i < 4; i++)
                {
                    bool right = i == 1 || i == 2, bottom = i >= 2;
                    float x = right ? frame.Right : frame.Left, y = bottom ? frame.Bottom : frame.Top, sx = right ? -1 : 1, sy = bottom ? -1 : 1;
                    using (var path = new GraphicsPath())
                    {
                        path.AddLine(x + sx * arm, y, x + sx * round, y);
                        path.AddBezier(x + sx * round, y, x + sx * round * 0.45f, y, x, y + sy * round * 0.45f, x, y + sy * round);
                        path.AddLine(x, y + sy * round, x, y + sy * arm);
                        g.DrawPath(pen, path);
                    }
                }
        }

        private void DrawTick(Graphics g, Rectangle frame)
        {
            float part = Ui.Motion ? (float)Math.Min(1, (Now - _chosenAt - 1.3) / 0.18) : 1, size = Math.Min(U(64), Math.Min(frame.Width, frame.Height) * 0.5f) * (0.6f + 0.4f * part);
            float x = frame.Left + frame.Width / 2f, y = frame.Top + frame.Height / 2f;
            using (var wash = new SolidBrush(Color.FromArgb((int)(70 * part), Found))) g.FillRectangle(wash, frame);
            using (var disc = new SolidBrush(Found)) g.FillEllipse(disc, x - size / 2, y - size / 2, size, size);
            using (var pen = new Pen(Color.White, size * 0.1f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                g.DrawLines(pen, new[] { new PointF(x - size * 0.21f, y + size * 0.01f), new PointF(x - size * 0.05f, y + size * 0.17f), new PointF(x + size * 0.22f, y - size * 0.14f) });
        }

        private static GraphicsPath Rounded(RectangleF r, float radius)
        {
            var path = new GraphicsPath();
            float d = radius * 2;
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }
}
