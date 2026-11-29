using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Forms;

// Full-screen region picker over a frozen screenshot. The region can be moved and resized with its handles.
// Capture mode: a drawing toolbar (pen, line, arrow, box, highlighter, text, mosaic, eraser, colours, size slider,
// rounded corners, undo, save, copy). Record mode: a bar with full screen, cursor, microphone, system sound and Start.
// Plain GDI+ in one WinForms window: pixel-exact on every DPI and quick to open.
namespace VietDang.VTool.Wpf
{
    internal enum DrawTool { Pen, Line, Arrow, Box, Marker, Text, Mosaic, Eraser }

    internal sealed class Mark
    {
        internal DrawTool Tool;
        internal Color Color;
        internal int Size;   // stroke width, text height or mosaic block, in pixels
        internal readonly List<Point> Points = new List<Point>();
        internal string Text = "";
    }

    internal sealed class CaptureOverlay : Form
    {
        private const int MinSize = 1, MaxSize = 80;
        private static readonly Color Accent = Color.FromArgb(59, 130, 246), BarColor = Color.FromArgb(40, 40, 44), ButtonHover = Color.FromArgb(64, 64, 70);
        private const int EdgeL = 1, EdgeT = 2, EdgeR = 4, EdgeB = 8, SliderWidth = 150;

        private enum Drag { None, New, Move, Resize, Draw, Slider }

        private sealed class ToolButton
        {
            internal Rectangle Bounds;
            internal string Tip;
            internal Action Click;
            internal Func<bool> Active;
            internal Action<Graphics, Rectangle> Icon;
            internal Func<int> Get;          // set for a slider: its value, range and setter
            internal Action<int> Set;
            internal int Min, Max;
            internal bool Slider { get { return Get != null; } }
        }

        private readonly bool _record;
        private readonly Bitmap _screen, _dimmed;
        private readonly Point _origin;
        private readonly Font _iconFont, _labelFont;
        private readonly Dictionary<int, Font> _textFonts = new Dictionary<int, Font>();
        private readonly List<Mark> _marks = new List<Mark>();
        private readonly Stack<KeyValuePair<int, Mark>> _undo = new Stack<KeyValuePair<int, Mark>>(); // index -1 = added, else removed at index
        private readonly List<ToolButton> _buttons = new List<ToolButton>();
        private Rectangle _sel, _bar, _dragSel, _beforeFull;
        private bool _adjusting, _typing;
        private Drag _drag;
        private int _edges;
        private Point _down;
        private DrawTool? _tool;
        private int _size = 4;   // one size for every tool, in pixels
        private Color _color = Color.FromArgb(229, 57, 53);
        private ColorPicker _picker;
        private int _pickerClosedAt;
        private Mark _active;
        private ToolButton _hover, _sliding;
        private Rectangle _tipRect;
        private readonly Cursor _crosshair, _eraser;
        private readonly IntPtr _crosshairIcon, _eraserIcon;

        // Kept between captures by the tab (saved in the registry).
        internal Color PenColor { get { return _color; } set { _color = value; } }
        internal int PenSize { get { return _size; } set { _size = Math.Max(MinSize, Math.Min(MaxSize, value)); } }
        internal int ToolIndex
        {
            get { return _tool.HasValue ? (int)_tool.Value : -1; }
            set { _tool = value >= 0 && value <= (int)DrawTool.Eraser ? (DrawTool?)value : null; }
        }

        internal int CornerRadius = 16;
        internal bool Rounded;                 // capture: round the corners of the image (the user can toggle it)
        internal string SaveFolder;            // capture: where the Save dialog opens
        internal RecordOptions Options;        // record: toggled from the bar
        internal Rectangle Selected { get; private set; }  // record: chosen region in screen coordinates
        internal string SavedPath { get; private set; }

        internal CaptureOverlay(bool record)
        {
            _record = record;
            Rectangle screen = SystemInformation.VirtualScreen;
            _origin = screen.Location;
            _screen = new Bitmap(screen.Width, screen.Height, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(_screen)) g.CopyFromScreen(screen.Location, Point.Empty, screen.Size, CopyPixelOperation.SourceCopy);
            _dimmed = _screen.Clone(new Rectangle(Point.Empty, screen.Size), PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(_dimmed))
            using (var shade = new SolidBrush(Color.FromArgb(120, 0, 0, 0))) g.FillRectangle(shade, 0, 0, screen.Width, screen.Height);

            _iconFont = IconFont();
            _labelFont = new Font("Segoe UI", 12f, GraphicsUnit.Pixel);

            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            Bounds = screen;
            TopMost = true;
            ShowInTaskbar = false;
            KeyPreview = true;
            _crosshair = MakeCrosshair(out _crosshairIcon);
            _eraser = MakeEraser(out _eraserIcon);
            Cursor = _crosshair;
            Text = "V-TOOL chụp màn hình";
            // Browsers and Electron apps (Meet, Zoom web, Teams) stop drawing a window another opaque window fully
            // covers, then flash black when it is uncovered. They skip covering windows whose shape is not a plain
            // rectangle, so a 1-pixel notch in the bottom-right corner keeps their video running under the overlay.
            // (A see-through layered window did the same, but made the whole screen flicker as it opened.)
            var shape = new Region(new Rectangle(0, 0, screen.Width, screen.Height));
            shape.Exclude(new Rectangle(screen.Width - 1, screen.Height - 1, 1, 1));
            Region = shape;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Opaque, true);
        }

        // Windows' own cross cursor is thin and black, so it vanishes on the dimmed screen; this one is white with a black edge.
        private static Cursor MakeCrosshair(out IntPtr icon)
        {
            int size = Math.Max(32, SystemInformation.CursorSize.Width), c = size / 2;
            using (var image = new Bitmap(size, size, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(image))
                {
                    using (var edge = new Pen(Color.Black, 3)) { g.DrawLine(edge, c, 0, c, size - 1); g.DrawLine(edge, 0, c, size - 1, c); }
                    using (var line = new Pen(Color.White, 1)) { g.DrawLine(line, c, 1, c, size - 2); g.DrawLine(line, 1, c, size - 2, c); }
                }
                icon = image.GetHicon(); // an icon's hotspot is its centre
                return new Cursor(icon);
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool GetIconInfo(IntPtr icon, out IconInfo info);
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr CreateIconIndirect(ref IconInfo info);
        [System.Runtime.InteropServices.DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr handle);
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct IconInfo { public bool IsIcon; public int HotX, HotY; public IntPtr Mask, Color; }

        // The eraser tool shows an eraser (white with a dark edge, like the crosshair), hotspot at its tip.
        private static Cursor MakeEraser(out IntPtr cursor)
        {
            int size = Math.Max(32, SystemInformation.CursorSize.Width);
            using (var image = new Bitmap(size, size, PixelFormat.Format32bppArgb))
            using (Font font = IconFont(size * 0.72f))
            {
                using (Graphics g = Graphics.FromImage(image))
                {
                    var box = new Rectangle(0, 0, size, size);
                    const TextFormatFlags centre = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding;
                    for (int dx = -1; dx <= 1; dx++)
                        for (int dy = -1; dy <= 1; dy++)
                            if (dx != 0 || dy != 0) { Rectangle edge = box; edge.Offset(dx, dy); TextRenderer.DrawText(g, "", font, edge, Color.Black, centre); }
                    TextRenderer.DrawText(g, "", font, box, Color.White, centre);
                }
                IntPtr icon = image.GetHicon();
                IconInfo info;
                GetIconInfo(icon, out info);
                DestroyIcon(icon);
                info.IsIcon = false;
                info.HotX = size * 22 / 100; // the eraser glyph's rubbing edge, bottom left
                info.HotY = size * 80 / 100;
                cursor = CreateIconIndirect(ref info);
                DeleteObject(info.Mask);
                DeleteObject(info.Color);
                return new Cursor(cursor);
            }
        }

        private static Font IconFont(float size = 14f)
        {
            foreach (string name in new[] { "Segoe Fluent Icons", "Segoe MDL2 Assets" })
            {
                var font = new Font(name, size, GraphicsUnit.Pixel);
                if (font.Name == name) return font;
                font.Dispose();
            }
            return new Font("Segoe UI Symbol", size, GraphicsUnit.Pixel);
        }

        private Font TextFont(int size)
        {
            Font font;
            if (!_textFonts.TryGetValue(size, out font)) _textFonts[size] = font = new Font("Segoe UI", size, FontStyle.Bold, GraphicsUnit.Pixel);
            return font;
        }

        protected override CreateParams CreateParams
        {
            get { CreateParams p = base.CreateParams; p.ExStyle |= 0x80; return p; } // tool window: not an app window to the shell or occlusion checks
        }
        protected override void OnShown(EventArgs e) { base.OnShown(e); Activate(); }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _screen.Dispose(); _dimmed.Dispose(); _iconFont.Dispose(); _labelFont.Dispose();
                foreach (Font f in _textFonts.Values) f.Dispose();
                if (_picker != null) _picker.Close();
                _crosshair.Dispose();
                DestroyIcon(_crosshairIcon);
                _eraser.Dispose();
                DestroyIcon(_eraserIcon);
            }
            base.Dispose(disposing);
        }

        // ---- mouse ----------------------------------------------------------------------------------------
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Right) { Reselect(); return; }
            if (e.Button != MouseButtons.Left) return;
            _down = e.Location;
            _dragSel = _sel;
            if (_adjusting)
            {
                foreach (ToolButton b in _buttons)
                {
                    if (!b.Bounds.Contains(e.Location)) continue;
                    if (b.Slider) { _drag = Drag.Slider; _sliding = b; Slide(b, e.X); }
                    else { b.Click(); LayoutToolbar(); Invalidate(); }
                    return;
                }
                if (_typing) CommitText();
                _edges = EdgesAt(e.Location);
                if (_edges != 0) { _drag = Drag.Resize; return; }
                if (_sel.Contains(e.Location))
                {
                    if (_tool == null || _record) { _drag = Drag.Move; return; }
                    if (_tool == DrawTool.Eraser) { EraseAt(e.Location); return; }
                    _active = new Mark { Tool = _tool.Value, Color = _color, Size = _size };
                    _active.Points.Add(e.Location);
                    if (_tool == DrawTool.Text) { _typing = true; InvalidateSelection(); return; }
                    _active.Points.Add(e.Location);
                    _drag = Drag.Draw;
                    return;
                }
                if (_marks.Count > 0) return; // keep annotated regions; a fresh region would orphan the drawings
                _adjusting = false;
                _bar = Rectangle.Empty;
                Invalidate();
            }
            _drag = Drag.New;
            Change(new Rectangle(e.Location, Size.Empty));
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int dx = e.X - _down.X, dy = e.Y - _down.Y;
            switch (_drag)
            {
                case Drag.New: Change(Normalize(_down, e.Location)); return;
                case Drag.Move:
                    var moved = new Rectangle(_dragSel.X + dx, _dragSel.Y + dy, _dragSel.Width, _dragSel.Height);
                    moved.X = Math.Max(0, Math.Min(ClientSize.Width - moved.Width, moved.X));
                    moved.Y = Math.Max(0, Math.Min(ClientSize.Height - moved.Height, moved.Y));
                    Change(moved);
                    return;
                case Drag.Resize:
                    int l = _dragSel.Left, t = _dragSel.Top, r = _dragSel.Right, b = _dragSel.Bottom;
                    if ((_edges & EdgeL) != 0) l += dx;
                    if ((_edges & EdgeR) != 0) r += dx;
                    if ((_edges & EdgeT) != 0) t += dy;
                    if ((_edges & EdgeB) != 0) b += dy;
                    Change(Rectangle.FromLTRB(Math.Min(l, r), Math.Min(t, b), Math.Max(l, r), Math.Max(t, b)));
                    return;
                case Drag.Slider: Slide(_sliding, e.X); return;
                case Drag.Draw:
                    Point p = Clamp(e.Location, _sel);
                    if (_active.Tool == DrawTool.Pen || _active.Tool == DrawTool.Marker)
                    {
                        // Points closer than 3 px only add jitter, which the curve would turn into kinks.
                        Point last = _active.Points[_active.Points.Count - 1];
                        if (Math.Abs(p.X - last.X) + Math.Abs(p.Y - last.Y) >= 3) _active.Points.Add(p);
                    }
                    else _active.Points[1] = p;
                    InvalidateSelection();
                    return;
            }
            if (!_adjusting) return;
            ToolButton hover = null;
            foreach (ToolButton b in _buttons) if (b.Bounds.Contains(e.Location)) hover = b;
            if (hover != _hover)
            {
                Rectangle old = _tipRect;
                _hover = hover;
                _tipRect = hover == null ? Rectangle.Empty : TipBounds(hover);
                Invalidate(Join(Join(old, _tipRect), Rectangle.Inflate(_bar, 2, 2)));
            }
            Cursor = hover != null ? Cursors.Hand : CursorAt(e.Location);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            Drag drag = _drag;
            _drag = Drag.None;
            if (drag == Drag.New)
            {
                // A plain click selects nothing; a double click takes the whole monitor (OnMouseDoubleClick).
                if (_sel.Width < 5 || _sel.Height < 5) { Change(Rectangle.Empty); return; }
                StartAdjusting();
            }
            else if (drag == Drag.Move || drag == Drag.Resize)
            {
                if (_sel.Width < 5 || _sel.Height < 5) Change(_dragSel);
            }
            else if (drag == Drag.Draw)
            {
                Mark done = _active;
                _active = null;
                Point a = done.Points[0], b = done.Points[done.Points.Count - 1];
                if (done.Points.Count > 2 || Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y) > 2) Add(done);
                InvalidateSelection();
            }
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button != MouseButtons.Left) return;
            if (!_adjusting)
            {
                // Runs between the second button-down and its button-up, so that button-up must not start anything.
                _drag = Drag.None;
                Change(MonitorAt(e.Location));
                StartAdjusting();
                return;
            }
            if (_typing || !_sel.Contains(e.Location) || _tool == DrawTool.Text) return;
            foreach (ToolButton b in _buttons) if (b.Bounds.Contains(e.Location)) return;
            Finish();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (_adjusting && !_record) SetSize(_size + (e.Delta > 0 ? 1 : -1));
        }

        private Rectangle MonitorAt(Point client)
        {
            Rectangle monitor = Screen.FromPoint(new Point(client.X + _origin.X, client.Y + _origin.Y)).Bounds;
            monitor.Offset(-_origin.X, -_origin.Y);
            return monitor;
        }

        private void StartAdjusting()
        {
            _adjusting = true;
            LayoutToolbar();
            Invalidate();
        }

        // Right click: drop the region and choose again (Esc closes). Drawings are never thrown away this way.
        private void Reselect()
        {
            if (_typing) { _active = null; _typing = false; InvalidateSelection(); return; }
            if (_marks.Count > 0 || _sel.IsEmpty) return;
            _drag = Drag.None;
            _adjusting = false;
            _bar = _tipRect = Rectangle.Empty;
            _hover = null;
            Cursor = _crosshair;
            Change(Rectangle.Empty);
        }

        // ---- keyboard -------------------------------------------------------------------------------------
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (_typing)
            {
                if (e.KeyCode == Keys.Escape) { _active = null; _typing = false; }
                else if (e.KeyCode == Keys.Enter && e.Shift) _active.Text += "\n";
                else if (e.KeyCode == Keys.Enter) CommitText();
                else if (e.KeyCode == Keys.Back && _active.Text.Length > 0) _active.Text = _active.Text.Substring(0, _active.Text.Length - 1);
                else if (e.Control && e.KeyCode == Keys.V && Clipboard.ContainsText()) _active.Text += Clipboard.GetText();
                else return;
                e.Handled = true;
                InvalidateSelection();
                return;
            }
            if (e.KeyCode == Keys.Escape) Close();
            else if (!_adjusting) return;
            else if (e.KeyCode == Keys.Enter) Finish();
            else if (_record) return;
            else if (e.Control && e.KeyCode == Keys.Z) Undo();
            else if (e.Control && e.KeyCode == Keys.C) CopyAndClose();
            else if (e.Control && e.KeyCode == Keys.S) SaveAndClose();
        }

        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            base.OnKeyPress(e);
            if (!_typing || char.IsControl(e.KeyChar)) return;
            _active.Text += e.KeyChar;
            InvalidateSelection();
        }

        // ---- selection ------------------------------------------------------------------------------------
        private int EdgesAt(Point p)
        {
            if (_sel.IsEmpty || !Rectangle.Inflate(_sel, 6, 6).Contains(p)) return 0;
            int edges = 0;
            if (Math.Abs(p.X - _sel.Left) <= 6) edges |= EdgeL; else if (Math.Abs(p.X - _sel.Right) <= 6) edges |= EdgeR;
            if (Math.Abs(p.Y - _sel.Top) <= 6) edges |= EdgeT; else if (Math.Abs(p.Y - _sel.Bottom) <= 6) edges |= EdgeB;
            return edges;
        }

        private Cursor CursorAt(Point p)
        {
            switch (EdgesAt(p))
            {
                case EdgeL | EdgeT: case EdgeR | EdgeB: return Cursors.SizeNWSE;
                case EdgeR | EdgeT: case EdgeL | EdgeB: return Cursors.SizeNESW;
                case EdgeL: case EdgeR: return Cursors.SizeWE;
                case EdgeT: case EdgeB: return Cursors.SizeNS;
            }
            if (_sel.Contains(p)) return _tool == null || _record ? Cursors.SizeAll : _tool == DrawTool.Text ? Cursors.IBeam : _tool == DrawTool.Eraser ? _eraser : _crosshair;
            return _marks.Count == 0 ? _crosshair : Cursors.Default;
        }

        private void Change(Rectangle next)
        {
            next = Rectangle.Intersect(next, ClientRectangle);
            Rectangle before = Chrome();
            bool hint = _sel.IsEmpty || next.IsEmpty; // the hint label sits elsewhere on the screen
            _sel = next;
            if (_adjusting) LayoutToolbar();
            Invalidate(hint ? ClientRectangle : Join(before, Chrome()));
        }

        // Everything drawn around the region: handles, size label, toolbar and its tooltip.
        private Rectangle Chrome()
        {
            Rectangle area = Rectangle.Inflate(_sel, 8, 32);
            if (_bar.IsEmpty || !_adjusting) return area;
            return Join(Join(area, Rectangle.Inflate(_bar, 4, 4)), _tipRect);
        }

        // Rectangle.Union counts an empty rectangle as the point (0,0); this one ignores it.
        private static Rectangle Join(Rectangle a, Rectangle b) { return a.IsEmpty ? b : b.IsEmpty ? a : Rectangle.Union(a, b); }

        private void Finish()
        {
            if (!_record) { CopyAndClose(); return; }
            Selected = new Rectangle(_sel.X + _origin.X, _sel.Y + _origin.Y, _sel.Width, _sel.Height);
            DialogResult = DialogResult.OK;
            Close();
        }

        // ---- editing --------------------------------------------------------------------------------------
        private void Add(Mark mark) { _marks.Add(mark); _undo.Push(new KeyValuePair<int, Mark>(-1, mark)); }

        private void CommitText()
        {
            Mark text = _active;
            _active = null;
            _typing = false;
            if (text != null && text.Text.Trim().Length > 0) Add(text);
            InvalidateSelection();
        }

        private void Undo()
        {
            if (_undo.Count == 0) return;
            KeyValuePair<int, Mark> step = _undo.Pop();
            if (step.Key < 0) _marks.Remove(step.Value);
            else _marks.Insert(Math.Min(step.Key, _marks.Count), step.Value);
            InvalidateSelection();
        }

        private void EraseAt(Point p)
        {
            for (int i = _marks.Count - 1; i >= 0; i--)
            {
                if (!Rectangle.Inflate(BoundsOf(_marks[i]), 4, 4).Contains(p)) continue;
                _undo.Push(new KeyValuePair<int, Mark>(i, _marks[i]));
                _marks.RemoveAt(i);
                InvalidateSelection();
                return;
            }
        }

        private Rectangle BoundsOf(Mark m)
        {
            if (m.Tool == DrawTool.Text) return new Rectangle(m.Points[0], TextRenderer.MeasureText(m.Text, TextFont(Effective(m))));
            int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
            foreach (Point p in m.Points) { minX = Math.Min(minX, p.X); minY = Math.Min(minY, p.Y); maxX = Math.Max(maxX, p.X); maxY = Math.Max(maxY, p.Y); }
            int pad = Effective(m) / 2 + 1;
            return Rectangle.FromLTRB(minX - pad, minY - pad, maxX + pad, maxY + pad);
        }

        // The one size applies to every tool; text, highlighter and mosaic get a floor where tiny would be useless.
        private static int Effective(Mark m)
        {
            switch (m.Tool)
            {
                case DrawTool.Text: return Math.Max(12, m.Size);
                case DrawTool.Marker: return Math.Max(10, m.Size);
                case DrawTool.Mosaic: return Math.Max(4, m.Size);
                default: return m.Size;
            }
        }

        private void SetSize(int value)
        {
            _size = Math.Max(MinSize, Math.Min(MaxSize, value));
            if (_typing && _active != null) { _active.Size = _size; InvalidateSelection(); }
            Invalidate(Rectangle.Inflate(_bar, 2, 2));
        }

        private void Slide(ToolButton b, int x)
        {
            double f = Math.Max(0, Math.Min(1, (x - (b.Bounds.X + 8)) / (double)(b.Bounds.Width - 48)));
            b.Set(b.Min + (int)Math.Round(f * (b.Max - b.Min)));
            Invalidate(Rectangle.Inflate(_bar, 2, 2));
        }

        // The colour button opens the HSV picker just above the bar (below when there is no room); colours apply live.
        private void ToggleColorPicker()
        {
            if (_picker != null) { _picker.Close(); return; }
            // The click that closed the picker (it closes when it loses focus) must not open it again at once.
            if (unchecked(Environment.TickCount - _pickerClosedAt) < 300) return;
            Rectangle button = _hover != null ? _hover.Bounds : _bar;
            Rectangle area = Screen.FromRectangle(RectangleToScreen(_bar)).Bounds;
            _picker = new ColorPicker(_color) { Owner = this };
            Point at = PointToScreen(new Point(button.X + button.Width / 2 - _picker.Width / 2, _bar.Y - _picker.Height - 8));
            if (at.Y < area.Top) at.Y = PointToScreen(new Point(0, _bar.Bottom + 8)).Y;
            at.X = Math.Max(area.Left + 4, Math.Min(area.Right - _picker.Width - 4, at.X));
            _picker.Location = at;
            _picker.Picked += c => { _color = c; Invalidate(Rectangle.Inflate(_bar, 2, 2)); };
            _picker.FormClosed += (s, e) => { _picker = null; _pickerClosedAt = Environment.TickCount; Invalidate(Rectangle.Inflate(_bar, 2, 2)); };
            _picker.Show();
        }

        // Microphone / speaker choice, opened from the small arrow next to each button on the record bar.
        private void PickDevice(bool speakers)
        {
            Point at = _hover != null ? new Point(_hover.Bounds.X, _bar.Bottom + 2) : PointToClient(Cursor.Position);
            var devices = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>(AudioSource.DefaultDevice, "Mặc định của Windows") };
            try { devices.AddRange(AudioSource.Devices(speakers)); } catch (Exception) { }
            string current = speakers ? Options.SpeakerId : Options.MicId;
            var menu = new ContextMenuStrip();
            foreach (KeyValuePair<string, string> device in devices)
            {
                string id = device.Key;
                var item = new ToolStripMenuItem(device.Value) { Checked = id == current };
                item.Click += (s, e) =>
                {
                    if (speakers) { Options.SpeakerId = id; Options.Speaker = true; }
                    else { Options.MicId = id; Options.Mic = true; }
                    Invalidate(Rectangle.Inflate(_bar, 2, 2));
                };
                menu.Items.Add(item);
            }
            menu.Closed += (s, e) => BeginInvoke(new Action(menu.Dispose));
            menu.Show(this, at);
        }

        // ---- output ---------------------------------------------------------------------------------------
        private int Radius { get { return Math.Max(0, Math.Min(CornerRadius, Math.Min(_sel.Width, _sel.Height) / 2)); } }

        private Bitmap Render()
        {
            var content = new Bitmap(_sel.Width, _sel.Height, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(content))
            {
                g.DrawImage(_screen, new Rectangle(0, 0, _sel.Width, _sel.Height), _sel, GraphicsUnit.Pixel);
                g.TranslateTransform(-_sel.X, -_sel.Y);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                foreach (Mark m in _marks) Draw(g, m, false);
            }
            if (!Rounded || Radius == 0) return content;
            // Fill a smoothed rounded shape with the picture, so the corners are transparent and not jagged.
            var rounded = new Bitmap(_sel.Width, _sel.Height, PixelFormat.Format32bppArgb);
            using (content)
            using (Graphics g = Graphics.FromImage(rounded))
            using (var brush = new TextureBrush(content))
            using (GraphicsPath path = RoundedPath(new Rectangle(0, 0, _sel.Width, _sel.Height), Radius))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.FillPath(brush, path);
            }
            return rounded;
        }

        // Apps that ignore transparency (Paint, old Office) get the image on white instead of black corners.
        private static Bitmap OnWhite(Bitmap image)
        {
            var flat = new Bitmap(image.Width, image.Height, PixelFormat.Format24bppRgb);
            using (Graphics g = Graphics.FromImage(flat)) { g.Clear(Color.White); g.DrawImage(image, 0, 0, image.Width, image.Height); }
            return flat;
        }

        private void CopyAndClose()
        {
            if (_typing) CommitText();
            using (Bitmap image = Render())
            using (Bitmap flat = OnWhite(image))
            using (var png = new MemoryStream())
            {
                image.Save(png, ImageFormat.Png);
                var data = new DataObject();
                data.SetData(DataFormats.Bitmap, true, flat);
                data.SetData("PNG", false, png); // keeps the rounded corners transparent in Office, browsers, chat apps
                Clipboard.SetDataObject(data, true);
            }
            Close();
        }

        private void SaveAndClose()
        {
            if (_typing) CommitText();
            string folder = SaveFolder ?? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            using (var dialog = new SaveFileDialog
            {
                Title = "Lưu ảnh chụp",
                Filter = "Ảnh PNG (*.png)|*.png|Ảnh JPEG (*.jpg)|*.jpg",
                InitialDirectory = Directory.Exists(folder) ? folder : Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                FileName = "Anh " + DateTime.Now.ToString("yyyy-MM-dd HHmmss")
            })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                using (Bitmap image = Render())
                {
                    if (dialog.FilterIndex == 2) using (Bitmap flat = OnWhite(image)) flat.Save(dialog.FileName, ImageFormat.Jpeg);
                    else image.Save(dialog.FileName, ImageFormat.Png);
                }
                SavedPath = dialog.FileName;
            }
            Close();
        }

        // ---- painting -------------------------------------------------------------------------------------
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Rectangle clip = e.ClipRectangle;
            g.DrawImage(_dimmed, clip, clip, GraphicsUnit.Pixel);
            if (_sel.Width <= 0 || _sel.Height <= 0)
            {
                Rectangle area = Screen.FromPoint(Cursor.Position).Bounds;
                string hint = (_record ? "Kéo chuột chọn vùng cần ghi hình" : "Kéo chuột chọn vùng cần chụp") + "  ·  Nháy đúp để chọn cả màn hình  ·  Esc để thoát";
                Size size = TextRenderer.MeasureText(hint, _labelFont);
                DrawLabel(g, hint, new Point(area.X - _origin.X + (area.Width - size.Width) / 2, area.Y - _origin.Y + 24));
                return;
            }
            Rectangle inner = Rectangle.Intersect(clip, _sel);
            if (!inner.IsEmpty) g.DrawImage(_screen, inner, inner, GraphicsUnit.Pixel);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            using (GraphicsPath shape = Rounded && !_record && Radius > 0 ? RoundedPath(_sel, Radius) : null)
            {
                if (shape != null)
                {
                    // Corners outside the rounded shape look dimmed, as they will be cut away.
                    using (var corners = new Region(_sel))
                    {
                        corners.Exclude(shape);
                        g.SetClip(corners, CombineMode.Replace);
                        g.DrawImage(_dimmed, _sel, _sel, GraphicsUnit.Pixel);
                    }
                    g.SetClip(shape);
                }
                else g.SetClip(_sel);
                foreach (Mark m in _marks) Draw(g, m, false);
                if (_active != null) Draw(g, _active, _typing);
                g.ResetClip();
            }
            g.SmoothingMode = SmoothingMode.None;
            using (var border = new Pen(Accent)) g.DrawRectangle(border, _sel.X, _sel.Y, _sel.Width - 1, _sel.Height - 1);
            DrawLabel(g, _sel.Width + " × " + _sel.Height, new Point(_sel.X, _sel.Y >= 26 ? _sel.Y - 24 : _sel.Y + 4));
            if (!_adjusting) return;
            foreach (Point h in new[]
            {
                new Point(_sel.Left, _sel.Top), new Point(_sel.Left + _sel.Width / 2, _sel.Top), new Point(_sel.Right - 1, _sel.Top),
                new Point(_sel.Left, _sel.Top + _sel.Height / 2), new Point(_sel.Right - 1, _sel.Top + _sel.Height / 2),
                new Point(_sel.Left, _sel.Bottom - 1), new Point(_sel.Left + _sel.Width / 2, _sel.Bottom - 1), new Point(_sel.Right - 1, _sel.Bottom - 1)
            })
            {
                g.FillRectangle(Brushes.White, h.X - 3, h.Y - 3, 7, 7);
                using (var edge = new Pen(Accent)) g.DrawRectangle(edge, h.X - 3, h.Y - 3, 6, 6);
            }
            DrawToolbar(g);
        }

        private void DrawLabel(Graphics g, string text, Point at)
        {
            Size size = TextRenderer.MeasureText(text, _labelFont);
            var box = new Rectangle(at.X, at.Y, size.Width + 12, size.Height + 6);
            using (var back = new SolidBrush(Color.FromArgb(220, 30, 30, 34))) g.FillRectangle(back, box);
            TextRenderer.DrawText(g, text, _labelFont, box, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        private void Draw(Graphics g, Mark m, bool caret)
        {
            List<Point> pts = m.Points;
            switch (m.Tool)
            {
                case DrawTool.Text:
                    // DrawString, not TextRenderer: GDI text ignores the transform that Render() uses to crop.
                    using (var brush = new SolidBrush(m.Color)) g.DrawString(m.Text + (caret ? "|" : ""), TextFont(Effective(m)), brush, pts[0]);
                    return;
                case DrawTool.Mosaic:
                    Rectangle r = Rectangle.Intersect(Normalize(pts[0], pts[1]), _sel);
                    if (r.Width < 2 || r.Height < 2) return;
                    if (ReferenceEquals(m, _active))
                    {
                        // While dragging only the frame shows, so it is clear where the blur goes; it blurs on release.
                        using (var veil = new SolidBrush(Color.FromArgb(40, 255, 255, 255))) g.FillRectangle(veil, r);
                        using (var edge = new Pen(Color.FromArgb(160, 0, 0, 0), 3)) g.DrawRectangle(edge, r);
                        using (var dash = new Pen(Color.White, 1.5f) { DashPattern = new[] { 4f, 3f } }) g.DrawRectangle(dash, r);
                        return;
                    }
                    using (var small = new Bitmap(Math.Max(1, r.Width / Effective(m)), Math.Max(1, r.Height / Effective(m))))
                    {
                        using (Graphics sg = Graphics.FromImage(small)) sg.DrawImage(_screen, new Rectangle(0, 0, small.Width, small.Height), r, GraphicsUnit.Pixel);
                        InterpolationMode mode = g.InterpolationMode;
                        PixelOffsetMode offset = g.PixelOffsetMode;
                        g.InterpolationMode = InterpolationMode.NearestNeighbor;
                        g.PixelOffsetMode = PixelOffsetMode.Half;
                        g.DrawImage(small, r);
                        g.InterpolationMode = mode;
                        g.PixelOffsetMode = offset;
                    }
                    return;
            }
            bool marker = m.Tool == DrawTool.Marker;
            using (var pen = new Pen(marker ? Color.FromArgb(110, m.Color) : m.Color, Effective(m)))
            {
                pen.StartCap = pen.EndCap = marker ? LineCap.Square : LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                switch (m.Tool)
                {
                    case DrawTool.Pen:
                    case DrawTool.Marker:
                        // A cardinal spline through the samples: one smooth curve instead of straight segments with corners.
                        if (pts.Count > 2) g.DrawCurve(pen, pts.ToArray(), 0.5f);
                        else if (pts.Count == 2) g.DrawLines(pen, pts.ToArray());
                        break;
                    case DrawTool.Line:
                        g.DrawLine(pen, pts[0], pts[1]);
                        break;
                    case DrawTool.Arrow:
                        float cap = Math.Max(2.5f, 10f / m.Size + 2f); // head size relative to the stroke: thin arrows get a bigger head
                        using (var head = new AdjustableArrowCap(cap, cap, true)) { pen.CustomEndCap = head; g.DrawLine(pen, pts[0], pts[1]); }
                        break;
                    case DrawTool.Box:
                        g.DrawRectangle(pen, Normalize(pts[0], pts[1]));
                        break;
                }
            }
        }

        // ---- toolbar --------------------------------------------------------------------------------------
        private void LayoutToolbar()
        {
            _buttons.Clear();
            _hover = null;
            _tipRect = Rectangle.Empty;
            const int Btn = 28, Gap = 2, Sep = 9, Pad = 6;
            int x = Pad;
            Action<int, string, Action, Func<bool>, Action<Graphics, Rectangle>> add = (w, tip, click, active, icon) =>
            {
                _buttons.Add(new ToolButton { Bounds = new Rectangle(x, Pad, w, Btn), Tip = tip, Click = click, Active = active, Icon = icon });
                x += w + Gap;
            };
            Action<string, Action, Func<bool>, Action<Graphics, Rectangle>> button = (tip, click, active, icon) => add(Btn, tip, click, active, icon);
            Action separator = () => x += Sep - Gap;
            Action<string, bool> dropdown = (tip, speakers) => add(16, tip, () => PickDevice(speakers), () => false, (g, r) =>
            {
                int cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2;
                using (var p = new Pen(Color.White, 1.5f)) g.DrawLines(p, new[] { new Point(cx - 4, cy - 2), new Point(cx, cy + 2), new Point(cx + 4, cy - 2) });
            });
            Action<int, string, Func<int>, Action<int>, int, int, string> slider = (w, tip, get, set, min, max, unit) =>
            {
                add(w, tip, () => { }, () => false, (g, r) => DrawSlider(g, r, get(), min, max, unit));
                ToolButton s = _buttons[_buttons.Count - 1];
                s.Get = get; s.Set = set; s.Min = min; s.Max = max;
            };

            if (_record)
            {
                button("Cả màn hình / trở lại vùng trước", () =>
                {
                    Rectangle monitor = Screen.FromRectangle(new Rectangle(_sel.X + _origin.X, _sel.Y + _origin.Y, _sel.Width, _sel.Height)).Bounds;
                    monitor.Offset(-_origin.X, -_origin.Y);
                    if (_sel == monitor && !_beforeFull.IsEmpty) { Change(_beforeFull); _beforeFull = Rectangle.Empty; }
                    else { _beforeFull = _sel; Change(monitor); }
                }, () => false, (g, r) => DrawGlyph(g, "", r));
                separator();
                button("Ghi con trỏ chuột", () => Options.Cursor = !Options.Cursor, () => Options.Cursor, (g, r) => DrawGlyph(g, "", r));
                button("Ghi micro", () => Options.Mic = !Options.Mic, () => Options.Mic, (g, r) => DrawGlyph(g, "", r));
                dropdown("Chọn micro", false);
                button("Ghi âm thanh hệ thống", () => Options.Speaker = !Options.Speaker, () => Options.Speaker, (g, r) => DrawGlyph(g, "", r));
                dropdown("Chọn loa", true);
                separator();
                add(92, "Bắt đầu ghi (Enter)", Finish, () => false, (g, r) =>
                {
                    using (GraphicsPath path = RoundedPath(r, 7)) using (var fill = new SolidBrush(Color.FromArgb(229, 57, 53))) g.FillPath(fill, path);
                    g.FillEllipse(Brushes.White, r.X + 10, r.Y + 9, 10, 10);
                    using (var f = new Font("Segoe UI", 12f, FontStyle.Bold, GraphicsUnit.Pixel))
                        TextRenderer.DrawText(g, "Ghi", f, new Rectangle(r.X + 24, r.Y, r.Width - 28, r.Height), Color.White, TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter);
                });
                button("Đóng (Esc)", Close, () => false, (g, r) => DrawGlyph(g, "", r));
            }
            else
            {
                Action<DrawTool, string, Action<Graphics, Rectangle>> tool = (t, tip, icon) =>
                    button(tip, () => { _tool = _tool == t ? (DrawTool?)null : t; }, () => _tool == t, icon);
                tool(DrawTool.Pen, "Bút vẽ", (g, r) => DrawGlyph(g, "", r));
                tool(DrawTool.Line, "Đường thẳng", (g, r) => { using (var p = new Pen(Color.White, 2)) g.DrawLine(p, r.X + 8, r.Bottom - 8, r.Right - 8, r.Y + 8); });
                tool(DrawTool.Arrow, "Mũi tên", (g, r) =>
                {
                    using (var p = new Pen(Color.White, 2)) using (var head = new AdjustableArrowCap(3.5f, 3.5f, true))
                    { p.CustomEndCap = head; g.DrawLine(p, r.X + 8, r.Bottom - 8, r.Right - 8, r.Y + 8); }
                });
                tool(DrawTool.Box, "Khung chữ nhật", (g, r) => { using (var p = new Pen(Color.White, 2)) g.DrawRectangle(p, r.X + 8, r.Y + 8, r.Width - 16, r.Height - 16); });
                tool(DrawTool.Marker, "Bút dạ quang", (g, r) => DrawGlyph(g, "", r));
                tool(DrawTool.Text, "Chữ", (g, r) =>
                {
                    using (var p = new Pen(Color.White, 1.5f)) g.DrawRectangle(p, r.X + 8, r.Y + 8, r.Width - 16, r.Height - 16);
                    using (var f = new Font("Segoe UI", 11f, FontStyle.Bold, GraphicsUnit.Pixel))
                        TextRenderer.DrawText(g, "T", f, r, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                });
                tool(DrawTool.Mosaic, "Làm mờ (mosaic)", (g, r) =>
                {
                    for (int i = 0; i < 3; i++) for (int j = 0; j < 3; j++)
                        using (var b = new SolidBrush((i + j) % 2 == 0 ? Color.White : Color.FromArgb(120, 255, 255, 255)))
                            g.FillRectangle(b, r.X + 6 + i * 5, r.Y + 6 + j * 5, 5, 5);
                });
                tool(DrawTool.Eraser, "Tẩy (bấm vào nét cần xóa)", (g, r) => DrawGlyph(g, "", r));
                separator();
                button("Chọn màu", ToggleColorPicker, () => _picker != null, (g, r) =>
                {
                    using (var b = new SolidBrush(_color)) g.FillEllipse(b, r.X + 6, r.Y + 6, 16, 16);
                    using (var p = new Pen(Color.White, 2)) g.DrawEllipse(p, r.X + 4, r.Y + 4, 20, 20);
                });
                separator();
                slider(104, "Độ dày nét / cỡ chữ (kéo hoặc lăn chuột)", () => _size, SetSize, MinSize, MaxSize, "px");
                separator();
                button("Bo góc ảnh", () => Rounded = !Rounded, () => Rounded, (g, r) =>
                {
                    using (GraphicsPath path = RoundedPath(new Rectangle(r.X + 8, r.Y + 8, r.Width - 16, r.Height - 16), 4))
                    using (var p = new Pen(Color.White, 2)) g.DrawPath(p, path);
                });
                slider(86, "Độ bo góc", () => CornerRadius, v => { CornerRadius = v; if (!Rounded) Rounded = true; InvalidateSelection(); }, 4, 60, "px");
                separator();
                button("Hoàn tác (Ctrl+Z)", Undo, () => false, (g, r) => DrawGlyph(g, "", r));
                button("Lưu ảnh (Ctrl+S)", SaveAndClose, () => false, (g, r) => DrawGlyph(g, "", r));
                button("Copy (Ctrl+C, Enter, nháy đúp)", CopyAndClose, () => false, (g, r) => DrawGlyph(g, "", r));
                button("Đóng (Esc)", Close, () => false, (g, r) => DrawGlyph(g, "", r));
            }

            int width = x - Gap + Pad, height = Btn + Pad * 2;
            Rectangle area = Screen.FromRectangle(new Rectangle(_sel.X + _origin.X, _sel.Y + _origin.Y, Math.Max(1, _sel.Width), Math.Max(1, _sel.Height))).Bounds;
            area.Offset(-_origin.X, -_origin.Y);
            int left = Math.Max(area.X + 4, Math.Min(_sel.Right - width, area.Right - width - 4));
            int top = _sel.Bottom + 8 + height <= area.Bottom ? _sel.Bottom + 8
                : _sel.Y - 8 - height >= area.Y ? _sel.Y - 8 - height
                : _sel.Bottom - height - 8;
            _bar = new Rectangle(left, top, width, height);
            foreach (ToolButton b in _buttons) b.Bounds.Offset(left, top);
        }

        private void DrawSlider(Graphics g, Rectangle r, int value, int min, int max, string unit)
        {
            int x0 = r.X + 8, x1 = r.Right - 40, y = r.Y + r.Height / 2;
            int knob = x0 + (int)Math.Round((value - min) / (double)(max - min) * (x1 - x0));
            using (var track = new Pen(Color.FromArgb(90, 255, 255, 255), 3)) g.DrawLine(track, x0, y, x1, y);
            using (var fill = new Pen(Accent, 3)) g.DrawLine(fill, x0, y, knob, y);
            g.FillEllipse(Brushes.White, knob - 6, y - 6, 12, 12);
            TextRenderer.DrawText(g, value + unit, _labelFont, new Rectangle(x1 + 6, r.Y, r.Right - x1 - 6, r.Height),
                Color.White, TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
        }

        private void DrawGlyph(Graphics g, string glyph, Rectangle r)
        {
            TextRenderer.DrawText(g, glyph, _iconFont, r, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }

        private void DrawToolbar(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath path = RoundedPath(_bar, 10))
            using (var back = new SolidBrush(BarColor)) g.FillPath(back, path);
            ToolButton previous = null;
            foreach (ToolButton b in _buttons)
            {
                bool active = b.Active();
                if (active || (b == _hover && !b.Slider))
                    using (GraphicsPath path = RoundedPath(b.Bounds, 7))
                    using (var fill = new SolidBrush(active ? Accent : ButtonHover)) g.FillPath(fill, path);
                // A thin divider where the gap between two buttons is wider than usual.
                if (previous != null && b.Bounds.X - previous.Bounds.Right > 4)
                    using (var line = new Pen(Color.FromArgb(80, 255, 255, 255)))
                    {
                        int mid = (previous.Bounds.Right + b.Bounds.X) / 2;
                        g.DrawLine(line, mid, _bar.Y + 12, mid, _bar.Bottom - 12);
                    }
                b.Icon(g, b.Bounds);
                previous = b;
            }
            if (_hover != null) DrawLabel(g, _hover.Tip, _tipRect.Location);
        }

        // Where a button's tooltip goes: centred above the bar (below when there is no room), kept on the monitor.
        private Rectangle TipBounds(ToolButton b)
        {
            Size size = TextRenderer.MeasureText(b.Tip, _labelFont);
            int w = size.Width + 12, h = size.Height + 6;
            Rectangle area = Screen.FromRectangle(new Rectangle(_bar.X + _origin.X, _bar.Y + _origin.Y, _bar.Width, _bar.Height)).Bounds;
            area.Offset(-_origin.X, -_origin.Y);
            int x = Math.Max(area.X + 2, Math.Min(area.Right - w - 2, b.Bounds.X + (b.Bounds.Width - w) / 2));
            int y = _bar.Y - h - 6 >= area.Y ? _bar.Y - h - 6 : _bar.Bottom + 6;
            return new Rectangle(x, y, w, h);
        }

        private static GraphicsPath RoundedPath(Rectangle r, int radius)
        {
            var path = new GraphicsPath();
            int d = Math.Max(1, radius * 2);
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        // ---- helpers --------------------------------------------------------------------------------------
        private void InvalidateSelection() { Invalidate(Rectangle.Inflate(_sel, 2, 2)); }

        private static Rectangle Normalize(Point a, Point b)
        {
            return Rectangle.FromLTRB(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));
        }

        private static Point Clamp(Point p, Rectangle r)
        {
            return new Point(Math.Max(r.Left, Math.Min(r.Right - 1, p.X)), Math.Max(r.Top, Math.Min(r.Bottom - 1, p.Y)));
        }
    }
}
