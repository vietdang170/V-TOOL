using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Forms;

// Full-screen region picker over a frozen screenshot. The region can be moved and resized with its handles.
// Capture mode: a drawing toolbar (pen, line, arrow, box, highlighter, text, mosaic, eraser, colours, size slider,
// rounded corners, undo, save, copy). Record mode: a bar with full screen, cursor, microphone, system sound and Start.
// Plain GDI+ in one WinForms window: pixel-exact on every DPI and quick to open.
namespace VietDang.VTool.Wpf
{
    internal enum DrawTool { Pen, Line, Arrow, Box, Marker, Text, Mosaic, Eraser, Emoji, Number }

    internal sealed class Mark
    {
        internal DrawTool Tool;
        internal Color Color;
        internal int Size;   // stroke width, text height or mosaic block, in pixels
        internal readonly List<Point> Points = new List<Point>();
        internal string Text = "";   // text, or the emoji
        internal float Angle;        // emoji rotation in degrees, around Points[0] (its centre)
        internal Mark Origin;        // undo entries only: the mark this snapshot restores

        internal Mark Snapshot()
        {
            var copy = new Mark { Tool = Tool, Color = Color, Size = Size, Text = Text, Angle = Angle, Origin = this };
            copy.Points.AddRange(Points);
            return copy;
        }
    }

    internal sealed class CaptureOverlay : Form
    {
        private const int MinSize = 1, MaxSize = 80;
        private static readonly Color Accent = Color.FromArgb(59, 130, 246), BarColor = Color.FromArgb(40, 40, 44), ButtonHover = Color.FromArgb(64, 64, 70);
        private const int EdgeL = 1, EdgeT = 2, EdgeR = 4, EdgeB = 8, SliderWidth = 150;

        private enum Drag { None, New, Move, Resize, Draw, Slider, Emoji, Place }
        private enum Part { None, Body, Corner, Rotate }

        private sealed class ToolButton
        {
            internal Rectangle Bounds;   // on screen (scaled for DPI)
            internal Size Logical;        // the size the icon is drawn at, before DPI scaling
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
        private readonly Font _iconFont, _labelFont, _barFont; // _labelFont is DPI-scaled; the others are drawn under the toolbar's scale transform
        private readonly float _ui;                             // DPI scale of the toolbar and labels (1 at 96 DPI)
        private int U(float value) { return (int)Math.Round(value * _ui); }
        private readonly Dictionary<int, Font> _textFonts = new Dictionary<int, Font>();
        private readonly List<Mark> _marks = new List<Mark>();
        private readonly Stack<KeyValuePair<int, Mark>> _undo = new Stack<KeyValuePair<int, Mark>>(); // index -1 = added, -2 = changed (value = snapshot), else removed at index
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
        private EmojiPicker _emojiPicker;
        private int _emojiPickerClosedAt;
        private string _emoji = EmojiPicker.LastUsed;
        private Cursor _emojiCursor;       // the chosen emoji as the pointer while placing it
        private IntPtr _emojiCursorIcon;
        private string _emojiCursorFor;
        private Mark _picked, _before;     // the emoji being edited, and how it was when the drag began
        private Part _part;
        private PointF _grab;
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
        internal Bitmap OcrImage { get; private set; }   // capture: set when the user asked for the text in the region
        internal bool OcrDone { get; private set; }      // capture: the text was read before the overlay closed (not cancelled with Esc)
        internal string OcrText { get; private set; }
        internal string OcrLanguage { get; private set; }
        internal Exception OcrError { get; private set; }
        private volatile int _ocrProgress;              // 0–100, or -1 when the engine cannot tell; written by the OCR thread
        private float _ocrShown;                        // what the bar shows, easing towards _ocrProgress
        private Timer _ocrTimer;                        // non-null while reading: the region stays up with a progress bar
        private int _ocrTick;

        // Live (live = the area being recorded, in screen pixels): drawing on top of a recording in progress. The overlay
        // turns see-through and holds only the toolbar, left out of the video; the marks go to a click-through ink window
        // over the area, which the recording picks up. With no tool chosen, clicks pass through to the apps below.
        private readonly bool _live;
        private InkWindow _ink;
        private Surface _surface, _inkSurface;
        private bool _presentQueued;

        internal CaptureOverlay(bool record, Rectangle live = default(Rectangle))
        {
            _record = record;
            _live = !live.IsEmpty;
            Rectangle screen = SystemInformation.VirtualScreen;
            _origin = screen.Location;
            _screen = new Bitmap(screen.Width, screen.Height, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(_screen)) g.CopyFromScreen(screen.Location, Point.Empty, screen.Size, CopyPixelOperation.SourceCopy);
            _dimmed = _screen.Clone(new Rectangle(Point.Empty, screen.Size), PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(_dimmed))
            using (var shade = new SolidBrush(Color.FromArgb(120, 0, 0, 0))) g.FillRectangle(shade, 0, 0, screen.Width, screen.Height);

            _iconFont = IconFont();
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) _ui = Math.Max(1f, g.DpiX / 96f);
            _labelFont = new Font("Segoe UI", 13f * _ui, FontStyle.Bold, GraphicsUnit.Pixel);
            _sizeIcon = IconFont(12f * _ui);
            _barFont = new Font("Segoe UI", 13f, FontStyle.Bold, GraphicsUnit.Pixel);

            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            Bounds = screen;
            TopMost = true;
            ShowInTaskbar = false;
            KeyPreview = true;
            _crosshair = MakeCrosshair(out _crosshairIcon);
            if (!record) EmojiPicker.Warm();
            _eraser = MakeEraser(out _eraserIcon);
            Cursor = _crosshair;
            Text = "V-TOOL chụp màn hình";
            // Browsers and Electron apps (Meet, Zoom web, Teams) stop drawing a window another opaque window fully
            // covers, then flash black when it is uncovered. They skip covering windows whose shape is not a plain
            // rectangle, so a 1-pixel notch in the bottom-right corner keeps their video running under the overlay.
            // (A see-through layered window did the same, but made the whole screen flicker as it opened.)
            var shape = new Region(new Rectangle(0, 0, screen.Width, screen.Height));
            shape.Exclude(new Rectangle(screen.Width - 1, screen.Height - 1, 1, 1));
            if (!_live) Region = shape;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Opaque, true);
            if (!_live) return;
            Text = "V-TOOL vẽ khi ghi hình";
            _sel = new Rectangle(live.X - _origin.X, live.Y - _origin.Y, live.Width, live.Height);
            _ink = new InkWindow { Bounds = live };
            StartAdjusting();
        }

        // ---- live drawing over a recording ----------------------------------------------------------------
        private sealed class InkWindow : Form
        {
            internal InkWindow()
            {
                FormBorderStyle = FormBorderStyle.None;
                StartPosition = FormStartPosition.Manual;
                AutoScaleMode = AutoScaleMode.None;
                ShowInTaskbar = false;
                TopMost = true;
            }
            protected override bool ShowWithoutActivation { get { return true; } }
            protected override CreateParams CreateParams
            {
                get { CreateParams p = base.CreateParams; p.ExStyle |= 0x80 | 0x20 | 0x80000 | 0x08000000; return p; } // tool, click-through, layered, no activate
            }
        }

        // A 32-bit premultiplied DIB that GDI+ draws into and UpdateLayeredWindow shows with per-pixel alpha.
        private sealed class Surface : IDisposable
        {
            internal readonly Bitmap Image;
            private readonly IntPtr _dc, _dib, _old;

            internal Surface(Size size)
            {
                var info = new BitmapInfo { Size = 40, Width = size.Width, Height = -size.Height, Planes = 1, BitCount = 32 }; // top-down
                IntPtr bits;
                _dc = CreateCompatibleDC(IntPtr.Zero);
                _dib = CreateDIBSection(_dc, ref info, 0, out bits, IntPtr.Zero, 0);
                if (_dib == IntPtr.Zero) { DeleteDC(_dc); throw new OutOfMemoryException("Không tạo được lớp vẽ."); }
                _old = SelectObject(_dc, _dib);
                Image = new Bitmap(size.Width, size.Height, size.Width * 4, PixelFormat.Format32bppPArgb, bits);
            }

            internal void Present(IntPtr window, Point at)
            {
                Size size = Image.Size;
                Point source = Point.Empty;
                int blend = 0x01FF0000; // AC_SRC_OVER, constant alpha 255, AC_SRC_ALPHA
                UpdateLayeredWindow(window, IntPtr.Zero, ref at, ref size, _dc, ref source, 0, ref blend, 2); // ULW_ALPHA
            }

            public void Dispose() { Image.Dispose(); SelectObject(_dc, _old); DeleteObject(_dib); DeleteDC(_dc); }
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct BitmapInfo { public int Size, Width, Height; public short Planes, BitCount; public int Compression, SizeImage, XPerMeter, YPerMeter, Used, Important; }
        [System.Runtime.InteropServices.DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [System.Runtime.InteropServices.DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
        [System.Runtime.InteropServices.DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [System.Runtime.InteropServices.DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfo info, int usage, out IntPtr bits, IntPtr section, int offset);
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool UpdateLayeredWindow(IntPtr window, IntPtr screen, ref Point at, ref Size size, IntPtr source, ref Point from, int key, ref int blend, int flags);
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr window, uint affinity);

        // Kept out of screen captures (Windows 10 2004+), so the toolbar and pickers never show in the video.
        private static void HideFromCapture(Form form) { SetWindowDisplayAffinity(form.Handle, 0x11); } // WDA_EXCLUDEFROMCAPTURE

        protected override bool ShowWithoutActivation { get { return _live; } } // recording goes on in the app the user was using

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            if (!_live) return;
            HideFromCapture(this);
            _ink.Show(); // shown first, so it sits under the overlay's toolbar
        }

        protected override void OnInvalidated(InvalidateEventArgs e)
        {
            base.OnInvalidated(e);
            if (!_live || _presentQueued || !IsHandleCreated) return;
            _presentQueued = true; // one redraw for a burst of invalidations
            BeginInvoke(new Action(PresentLive));
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (!_live || _hover == null) return;
            _hover = null;
            _tipRect = Rectangle.Empty;
            Invalidate();
        }

        // shortcut: redraws both layers whole on every change (the overlay spans every monitor); fine at 1–2 screens, track dirty areas if strokes lag.
        private void PresentLive()
        {
            _presentQueued = false;
            if (IsDisposed) return;
            try { if (_surface == null) { _inkSurface = new Surface(_sel.Size); _surface = new Surface(ClientSize); } }
            catch (Exception) { Close(); return; } // no memory for the layers: the recording goes on, just without drawing
            using (Graphics g = Graphics.FromImage(_inkSurface.Image))
            {
                g.Clear(Color.Transparent);
                g.TranslateTransform(-_sel.X, -_sel.Y);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                foreach (Mark m in _marks) Draw(g, m, false);
                if (_active != null) Draw(g, _active, _typing);
            }
            _inkSurface.Present(_ink.Handle, new Point(_sel.X + _origin.X, _sel.Y + _origin.Y));
            using (Graphics g = Graphics.FromImage(_surface.Image))
            {
                g.Clear(Color.Transparent);
                // Alpha 1 is invisible but, unlike 0, takes the clicks: only while a tool is chosen.
                if (_tool != null) using (var catcher = new SolidBrush(Color.FromArgb(1, 0, 0, 0))) g.FillRectangle(catcher, _sel);
                if (_picked != null && ObjectTool) DrawEmojiFrame(g, _picked);
                DrawToolbar(g);
            }
            _surface.Present(Handle, _origin);
        }

        // The mosaic blurs what is on screen now (the ink and the overlay are not in this copy).
        private void RefreshScreen()
        {
            using (Graphics g = Graphics.FromImage(_screen))
                g.CopyFromScreen(new Point(_sel.X + _origin.X, _sel.Y + _origin.Y), _sel.Location, _sel.Size, CopyPixelOperation.SourceCopy);
        }

        private void ToolOff()
        {
            _tool = null;
            if (_emojiPicker != null) _emojiPicker.Close();
            _picked = null;
            Invalidate();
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
            get { CreateParams p = base.CreateParams; p.ExStyle |= 0x80 | (_live ? 0x80000 : 0); return p; } // tool window: not an app window to the shell or occlusion checks; layered when live
        }
        protected override void OnShown(EventArgs e) { base.OnShown(e); if (_live) Invalidate(); else Activate(); }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _screen.Dispose(); _dimmed.Dispose(); _iconFont.Dispose(); _labelFont.Dispose(); _barFont.Dispose(); _sizeIcon.Dispose();
                if (_ocrTimer != null) _ocrTimer.Dispose();
                if (_ink != null) _ink.Dispose();
                if (_surface != null) { _surface.Dispose(); _inkSurface.Dispose(); }
                foreach (Font f in _textFonts.Values) f.Dispose();
                if (_picker != null) _picker.Close();
                if (_emojiPicker != null) _emojiPicker.Close();
                if (_emojiCursor != null) { _emojiCursor.Dispose(); DestroyIcon(_emojiCursorIcon); }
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
            if (_ocrTimer != null) return; // reading: only Esc does anything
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
                if (SizeLabel().Contains(e.Location)) { EditSize(); return; }
                if (!_record && (_tool == null || ObjectTool))
                {
                    Part part;
                    Mark hit = HitEmoji(e.Location, out part);
                    if (hit != null) { BeginEmojiDrag(hit, part, e.Location); return; }
                    if (ObjectTool && _sel.Contains(e.Location))
                    {
                        // A click places the emoji; a drag (more than 4 px) moves the region instead.
                        if (_picked != null) { InvalidateEmoji(_picked); _picked = null; }
                        _drag = Drag.Place;
                        return;
                    }
                    if (_picked != null) { InvalidateEmoji(_picked); _picked = null; }
                }
                _edges = EdgesAt(e.Location);
                if (_edges != 0) { _drag = Drag.Resize; return; }
                if (_sel.Contains(e.Location))
                {
                    if (_tool == null || _record) { if (!_live) _drag = Drag.Move; return; }
                    if (_live && _tool == DrawTool.Mosaic) RefreshScreen();
                    if (_tool == DrawTool.Eraser) { EraseAt(e.Location); return; }
                    _active = new Mark { Tool = _tool.Value, Color = _color, Size = _size };
                    _active.Points.Add(e.Location);
                    if (_tool == DrawTool.Text) { _typing = true; InvalidateSelection(); return; }
                    _active.Points.Add(e.Location);
                    _drag = Drag.Draw;
                    return;
                }
                if (_live || _marks.Count > 0) return; // keep annotated regions; a fresh region would orphan the drawings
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
            if (_ocrTimer != null) return;
            int dx = e.X - _down.X, dy = e.Y - _down.Y;
            switch (_drag)
            {
                case Drag.New: Change(Normalize(_down, e.Location)); MoveLens(e.Location); return;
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
                    // On the edge being moved, not the pointer: an edge can be grabbed a few pixels off.
                    MoveLens(new Point((_edges & EdgeL) != 0 ? l : (_edges & EdgeR) != 0 ? r : e.X, (_edges & EdgeT) != 0 ? t : (_edges & EdgeB) != 0 ? b : e.Y));
                    return;
                case Drag.Slider: Slide(_sliding, e.X); return;
                case Drag.Emoji: DragEmoji(e.Location); return;
                case Drag.Place:
                    if (Math.Abs(dx) + Math.Abs(dy) > 4) _drag = Drag.Move;
                    return;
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
            if (!_adjusting) { MoveLens(e.Location); return; }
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
            if (_ocrTimer != null) return;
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
                Invalidate(_lens);
                _lens = Rectangle.Empty;
            }
            else if (drag == Drag.Place)
            {
                Mark placed = _tool == DrawTool.Number
                    ? new Mark { Tool = DrawTool.Number, Text = NextNumber().ToString(), Color = _color, Size = Math.Min(200, 24 + _size * 2) }
                    : new Mark { Tool = DrawTool.Emoji, Text = _emoji, Size = Math.Min(320, 32 + _size * 2) };
                placed.Points.Add(_down);
                Add(placed);
                _picked = placed;
                InvalidateEmoji(placed);
            }
            else if (drag == Drag.Emoji)
            {
                Mark now = _picked.Snapshot();
                if (now.Size != _before.Size || now.Angle != _before.Angle || now.Points[0] != _before.Points[0])
                    _undo.Push(new KeyValuePair<int, Mark>(-2, _before));
                _before = null;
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
            if (_ocrTimer != null) return;
            if (e.Button != MouseButtons.Left) return;
            if (!_adjusting)
            {
                // Runs between the second button-down and its button-up, so that button-up must not start anything.
                _drag = Drag.None;
                Change(MonitorAt(e.Location));
                StartAdjusting();
            }
            // Once a region is chosen, a double click does nothing special: quick repeated clicks while adjusting or
            // placing must never copy, close or start recording by accident. Only the bar's buttons (or Ctrl+C) do that.
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (_ocrTimer != null) return;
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
            _lens = Rectangle.Empty;
            LayoutToolbar();
            Invalidate();
        }

        // Right click: drop the region and choose again (Esc closes). Drawings are never thrown away this way.
        private void Reselect()
        {
            if (_typing) { _active = null; _typing = false; InvalidateSelection(); return; }
            if (_live) { ToolOff(); return; } // live: back to using the apps under the area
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
            if (_ocrTimer != null) { if (e.KeyCode == Keys.Escape) Close(); return; }
            if (_sizeBox != null) return; // the size box handles its own keys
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
            if (e.KeyCode == Keys.Escape) { if (_live) ToolOff(); else Close(); }
            else if (!_adjusting) return;
            else if (_record) return;
            else if (e.Control && e.KeyCode == Keys.Z) Undo();
            else if (e.KeyCode == Keys.Delete && _picked != null)
            {
                int index = _marks.IndexOf(_picked);
                if (index >= 0) { _undo.Push(new KeyValuePair<int, Mark>(index, _picked)); _marks.RemoveAt(index); }
                InvalidateEmoji(_picked);
                _picked = null;
            }
            else if (_live) return;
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
            if (_live || _sel.IsEmpty || !Rectangle.Inflate(_sel, 6, 6).Contains(p)) return 0; // live: the area is fixed
            int edges = 0;
            if (Math.Abs(p.X - _sel.Left) <= 6) edges |= EdgeL; else if (Math.Abs(p.X - _sel.Right) <= 6) edges |= EdgeR;
            if (Math.Abs(p.Y - _sel.Top) <= 6) edges |= EdgeT; else if (Math.Abs(p.Y - _sel.Bottom) <= 6) edges |= EdgeB;
            return edges;
        }

        // ---- emoji ----------------------------------------------------------------------------------------
        // A placed emoji stays an object: click it to show its frame, drag inside to move, a corner to resize
        // (it keeps its centre and proportions), the round handle above to rotate (Shift: 15° steps), Delete to remove.
        private const int FramePad = 4, RotateGap = 22;

        // p in the emoji's own unrotated coordinates, centre at (0, 0).
        private static PointF Local(Mark m, PointF p)
        {
            double a = -m.Angle * Math.PI / 180, dx = p.X - m.Points[0].X, dy = p.Y - m.Points[0].Y;
            return new PointF((float)(dx * Math.Cos(a) - dy * Math.Sin(a)), (float)(dx * Math.Sin(a) + dy * Math.Cos(a)));
        }

        private Mark HitEmoji(Point p, out Part part)
        {
            part = Part.None;
            if (_picked != null && _marks.Contains(_picked))
            {
                PointF l = Local(_picked, p);
                float half = _picked.Size / 2f + FramePad;
                if (Math.Abs(l.X) <= 11 && Math.Abs(l.Y + half + RotateGap) <= 11) { part = Part.Rotate; return _picked; }
                if (Math.Abs(Math.Abs(l.X) - half) <= 8 && Math.Abs(Math.Abs(l.Y) - half) <= 8) { part = Part.Corner; return _picked; }
            }
            for (int i = _marks.Count - 1; i >= 0; i--)
            {
                Mark m = _marks[i];
                if (m.Tool != DrawTool.Emoji && m.Tool != DrawTool.Number) continue;
                PointF l = Local(m, p);
                if (Math.Abs(l.X) <= m.Size / 2f + FramePad && Math.Abs(l.Y) <= m.Size / 2f + FramePad) { part = Part.Body; return m; }
            }
            return null;
        }

        private void BeginEmojiDrag(Mark m, Part part, Point p)
        {
            if (_picked != null) InvalidateEmoji(_picked);
            _picked = m;
            _part = part;
            _before = m.Snapshot();
            _grab = new PointF(m.Points[0].X - p.X, m.Points[0].Y - p.Y);
            _drag = Drag.Emoji;
            InvalidateEmoji(m);
        }

        private void DragEmoji(Point p)
        {
            Mark m = _picked;
            InvalidateEmoji(m);
            if (_part == Part.Body) m.Points[0] = new Point((int)Math.Round(p.X + _grab.X), (int)Math.Round(p.Y + _grab.Y));
            else if (_part == Part.Corner)
            {
                PointF l = Local(m, p);
                m.Size = (int)Math.Max(16, Math.Min(1000, 2 * (Math.Max(Math.Abs(l.X), Math.Abs(l.Y)) - FramePad)));
            }
            else
            {
                double angle = Math.Atan2(p.Y - m.Points[0].Y, p.X - m.Points[0].X) * 180 / Math.PI + 90;
                if ((ModifierKeys & Keys.Shift) != 0) angle = Math.Round(angle / 15) * 15;
                m.Angle = (float)((angle % 360 + 360) % 360);
            }
            InvalidateEmoji(m);
        }

        // Emoji and numbered markers are objects: placed with a click, then moved, resized and rotated alike.
        private bool ObjectTool { get { return _tool == DrawTool.Emoji || _tool == DrawTool.Number; } }

        // Markers count on from the highest number on the picture, so deleting or undoing the last one reuses it.
        private int NextNumber()
        {
            int max = 0, n;
            foreach (Mark m in _marks) if (m.Tool == DrawTool.Number && int.TryParse(m.Text, out n)) max = Math.Max(max, n);
            return max + 1;
        }

        // A filled disc in the chosen colour with a white rim and the number in white (dark on light colours).
        private void DrawNumber(Graphics g, Mark m)
        {
            GraphicsState state = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TranslateTransform(m.Points[0].X, m.Points[0].Y);
            g.RotateTransform(m.Angle);
            float r = m.Size / 2f, rim = Math.Max(2f, m.Size / 14f);
            using (var shadow = new SolidBrush(Color.FromArgb(70, 0, 0, 0))) g.FillEllipse(shadow, -r, -r + rim, 2 * r, 2 * r);
            g.FillEllipse(Brushes.White, -r, -r, 2 * r, 2 * r);
            using (var fill = new SolidBrush(m.Color)) g.FillEllipse(fill, -r + rim, -r + rim, 2 * (r - rim), 2 * (r - rim));
            bool light = m.Color.R * 0.299 + m.Color.G * 0.587 + m.Color.B * 0.114 > 170;
            float fontSize = m.Size * (m.Text.Length > 2 ? 0.38f : m.Text.Length > 1 ? 0.46f : 0.56f);
            using (var font = new Font("Segoe UI", Math.Max(6f, fontSize), FontStyle.Bold, GraphicsUnit.Pixel))
            using (var text = new SolidBrush(light ? Color.FromArgb(22, 21, 27) : Color.White))
            using (var centre = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                g.DrawString(m.Text, font, text, new RectangleF(-r, -r, 2 * r, 2 * r), centre);
            g.Restore(state);
        }

        // The resize arrow points along the corner's diagonal, wherever the (rotated) corner is.
        private static Cursor CornerCursor(Mark m, Point p)
        {
            PointF l = Local(m, p);
            double angle = Math.Atan2(Math.Sign(l.Y), Math.Sign(l.X)) * 180 / Math.PI + m.Angle;
            int step = (int)Math.Round(((angle % 180) + 180) % 180 / 45) % 4; // 0 = ↔, 1 = ↘↖, 2 = ↕, 3 = ↙↗
            return step == 0 ? Cursors.SizeWE : step == 1 ? Cursors.SizeNWSE : step == 2 ? Cursors.SizeNS : Cursors.SizeNESW;
        }

        private Cursor EmojiCursor()
        {
            if (_emojiCursorFor == _emoji) return _emojiCursor;
            if (_emojiCursor != null) { _emojiCursor.Dispose(); DestroyIcon(_emojiCursorIcon); }
            int size = Math.Max(32, SystemInformation.CursorSize.Width);
            using (var image = new Bitmap(size, size, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(image))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(EmojiRenderer.Get(_emoji, 64), 0, 0, size, size);
                }
                _emojiCursorIcon = image.GetHicon(); // an icon's hotspot is its centre: the emoji lands where it shows
            }
            _emojiCursor = new Cursor(_emojiCursorIcon);
            _emojiCursorFor = _emoji;
            return _emojiCursor;
        }

        private void InvalidateEmoji(Mark m)
        {
            int r = (int)((m.Size / 2f + FramePad + RotateGap + 12) * 1.42f);
            Invalidate(new Rectangle(m.Points[0].X - r, m.Points[0].Y - r, 2 * r, 2 * r));
        }

        // Edit frame (only on screen, never in the saved image): dashed square, corner handles, rotate handle.
        private void DrawEmojiFrame(Graphics g, Mark m)
        {
            if (!_marks.Contains(m)) return;
            GraphicsState state = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TranslateTransform(m.Points[0].X, m.Points[0].Y);
            g.RotateTransform(m.Angle);
            float half = m.Size / 2f + FramePad;
            using (var dark = new Pen(Color.FromArgb(150, 0, 0, 0), 3)) g.DrawRectangle(dark, -half, -half, 2 * half, 2 * half);
            using (var dash = new Pen(Color.White, 1.5f) { DashPattern = new[] { 4f, 3f } }) g.DrawRectangle(dash, -half, -half, 2 * half, 2 * half);
            using (var line = new Pen(Accent, 1.5f)) g.DrawLine(line, 0, -half, 0, -half - RotateGap);
            foreach (PointF c in new[] { new PointF(-half, -half), new PointF(half, -half), new PointF(-half, half), new PointF(half, half) })
            {
                g.FillRectangle(Brushes.White, c.X - 4, c.Y - 4, 8, 8);
                using (var edge = new Pen(Accent)) g.DrawRectangle(edge, c.X - 4, c.Y - 4, 8, 8);
            }
            // Rotate handle: just a circular arrow (open at the lower left, head at the top pointing left),
            // drawn over a soft dark edge so it shows on light and dark pictures alike.
            float cy = -half - RotateGap;
            const float radius = 7f, start = 180f, sweep = -290f;
            double end = (start + sweep) * Math.PI / 180;
            var tip = new PointF((float)(radius * Math.Cos(end)), cy + (float)(radius * Math.Sin(end)));
            double dir = Math.Atan2(-Math.Cos(end), Math.Sin(end)); // travel direction at the end of the arc
            Func<double, PointF> barb = a => new PointF(tip.X - (float)(4.5 * Math.Cos(dir + a)), tip.Y - (float)(4.5 * Math.Sin(dir + a)));
            foreach (Pen pen in new[] { new Pen(Color.FromArgb(140, 0, 0, 0), 4f), new Pen(Color.White, 2f) })
                using (pen)
                {
                    pen.StartCap = pen.EndCap = LineCap.Round;
                    pen.LineJoin = LineJoin.Round;
                    g.DrawArc(pen, -radius, cy - radius, radius * 2, radius * 2, start, sweep);
                    g.DrawLines(pen, new[] { barb(0.75), tip, barb(-0.75) });
                }            g.Restore(state);
        }

        // The emoji button picks the tool and opens the grid above the bar; a pick also changes the selected emoji.
        private void ToggleEmojiPicker()
        {
            Rectangle button = _hover != null ? _hover.Bounds : _bar;
            Rectangle area = Screen.FromRectangle(RectangleToScreen(_bar)).Bounds;
            _emojiPicker = new EmojiPicker(_emoji) { Owner = this };
            Point at = PointToScreen(new Point(button.X + button.Width / 2 - _emojiPicker.Width / 2, _bar.Y - _emojiPicker.Height - 8));
            if (at.Y < area.Top) at.Y = PointToScreen(new Point(0, _bar.Bottom + 8)).Y;
            at.X = Math.Max(area.Left + 4, Math.Min(area.Right - _emojiPicker.Width - 4, at.X));
            _emojiPicker.Location = at;
            _emojiPicker.Picked += e =>
            {
                // A new pick is for the next emoji placed; the ones already on the picture stay as they are.
                _emoji = e;
                if (_picked != null) { InvalidateEmoji(_picked); _picked = null; }
                Invalidate(Rectangle.Inflate(_bar, 2, 2));
            };
            _emojiPicker.FormClosed += (s, e) => { _emojiPicker = null; _emojiPickerClosedAt = Environment.TickCount; Invalidate(Rectangle.Inflate(_bar, 2, 2)); };
            _emojiPicker.Show();
            if (_live) HideFromCapture(_emojiPicker);
        }

        // ---- exact size -----------------------------------------------------------------------------------
        // The "W × H" label above the region is clickable: type an exact size such as 1280 x 720, Enter to apply,
        // Esc to keep the old one. The region keeps its top-left corner unless it would leave the screen.
        private TextBox _sizeBox;

        private string SizeText() { return _sel.Width + " × " + _sel.Height; }
        private readonly Font _sizeIcon; // the pencil after the size, from the same icon font as the toolbar

        private Rectangle SizeLabel()
        {
            if (_sel.IsEmpty || _live) return Rectangle.Empty;
            Size size = TextRenderer.MeasureText(SizeText(), _labelFont);
            int h = size.Height + U(6);
            return new Rectangle(_sel.X, _sel.Y >= h + 2 ? _sel.Y - h - 2 : _sel.Y + U(4), size.Width + U(12) + (_adjusting ? U(18) : 0), h);
        }

        private void DrawSizeLabel(Graphics g)
        {
            Rectangle r = SizeLabel();
            using (var back = new SolidBrush(Color.FromArgb(220, 30, 30, 34))) g.FillRectangle(back, r);
            if (!_adjusting) { DrawText(g, SizeText(), _labelFont, r, true); return; }
            DrawText(g, SizeText(), _labelFont, new Rectangle(r.X, r.Y, r.Width - U(18), r.Height), true);
            DrawText(g, "", _sizeIcon, new Rectangle(r.Right - U(22), r.Y, U(18), r.Height), true); // Fluent "Edit"
        }

        private void EditSize()
        {
            Rectangle at = SizeLabel();
            _sizeBox = new TextBox
            {
                Text = _sel.Width + " x " + _sel.Height, Font = _labelFont, BorderStyle = BorderStyle.FixedSingle,
                BackColor = Color.FromArgb(30, 30, 34), ForeColor = Color.White, Bounds = new Rectangle(at.X, at.Y, U(110), at.Height),
                AccessibleName = "Kích thước vùng chọn (rộng x cao)"
            };
            _sizeBox.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; EndSizeEdit(true); }
                else if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; EndSizeEdit(false); }
            };
            _sizeBox.LostFocus += (s, e) => EndSizeEdit(true);
            Controls.Add(_sizeBox);
            _sizeBox.Focus();
            _sizeBox.SelectAll();
            Invalidate(Rectangle.Inflate(at, 60, 4));
        }

        private void EndSizeEdit(bool apply)
        {
            TextBox box = _sizeBox;
            if (box == null) return;
            _sizeBox = null;
            Size size;
            if (apply && TryParseSize(box.Text, out size))
            {
                var next = new Rectangle(_sel.Location, size);
                next.X = Math.Max(0, Math.Min(ClientSize.Width - next.Width, next.X));
                next.Y = Math.Max(0, Math.Min(ClientSize.Height - next.Height, next.Y));
                Change(next);
            }
            Controls.Remove(box);
            box.Dispose();
            Focus();
            Invalidate(Rectangle.Inflate(SizeLabel(), 60, 4));
        }

        // "1280 x 720", "1280×720", "1280*720", "1280,720" or "1280 720"; at least 5 px, at most the whole screen.
        internal static bool TryParseSize(string text, out Size size)
        {
            size = Size.Empty;
            Match m = Regex.Match(text ?? "", @"^\s*(\d{1,5})\s*[x×X\*,\s]\s*(\d{1,5})\s*$");
            if (!m.Success) return false;
            Rectangle screen = SystemInformation.VirtualScreen;
            size = new Size(Math.Max(5, Math.Min(screen.Width, int.Parse(m.Groups[1].Value))), Math.Max(5, Math.Min(screen.Height, int.Parse(m.Groups[2].Value))));
            return true;
        }

        private Cursor CursorAt(Point p)
        {
            if (!_record && (_tool == null || ObjectTool))
            {
                Part part;
                Mark hit = HitEmoji(p, out part);
                if (hit != null) return part == Part.Rotate ? Cursors.Hand : part == Part.Corner ? CornerCursor(hit, p) : Cursors.SizeAll;
                if (_tool == DrawTool.Emoji && _sel.Contains(p)) return EmojiCursor();
            }
            if (_adjusting && SizeLabel().Contains(p)) return Cursors.Hand;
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
            if (step.Key == -2)
            {
                Mark target = step.Value.Origin;
                InvalidateEmoji(target);
                target.Points.Clear();
                target.Points.AddRange(step.Value.Points);
                target.Size = step.Value.Size;
                target.Angle = step.Value.Angle;
                target.Text = step.Value.Text;
                InvalidateEmoji(target);
            }
            else if (step.Key < 0) _marks.Remove(step.Value);
            else _marks.Insert(Math.Min(step.Key, _marks.Count), step.Value);
            if (_picked != null && !_marks.Contains(_picked)) _picked = null;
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
            if (m.Tool == DrawTool.Emoji || m.Tool == DrawTool.Number) { int r = (int)(m.Size * 0.72f) + 2; return new Rectangle(m.Points[0].X - r, m.Points[0].Y - r, 2 * r, 2 * r); }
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
            double f = Math.Max(0, Math.Min(1, (x - (b.Bounds.X + 8 * _ui)) / (double)(b.Bounds.Width - 48 * _ui)));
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
            if (_live) HideFromCapture(_picker);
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
            if (_live) return; // drawn by PresentLive
            Graphics g = e.Graphics;
            Rectangle clip = e.ClipRectangle;
            g.DrawImage(_dimmed, clip, clip, GraphicsUnit.Pixel);
            if (_sel.Width <= 0 || _sel.Height <= 0)
            {
                Rectangle area = Screen.FromPoint(Cursor.Position).Bounds;
                string hint = (_record ? "Kéo chuột chọn vùng cần ghi hình" : "Kéo chuột chọn vùng cần chụp") + "  ·  Nháy đúp để chọn cả màn hình  ·  Esc để thoát";
                Size size = TextRenderer.MeasureText(hint, _labelFont);
                DrawLabel(g, hint, new Point(area.X - _origin.X + (area.Width - size.Width) / 2, area.Y - _origin.Y + 24));
                DrawLens(g);
                return;
            }
            Rectangle inner = Rectangle.Intersect(clip, _sel);
            if (!inner.IsEmpty) g.DrawImage(_screen, inner, inner, GraphicsUnit.Pixel);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            using (GraphicsPath shape = Rounded && !_record && Radius > 0 ? RoundedPath(_sel, Radius) : null)
            {
                g.SetClip(_sel);
                foreach (Mark m in _marks) Draw(g, m, false);
                if (_active != null) Draw(g, _active, _typing);
                g.ResetClip();
                if (shape != null)
                {
                    // Corners outside the rounded shape look dimmed, as they will be cut away. Filled (anti-aliased)
                    // rather than clipped: a clip region has hard pixel steps along the curve.
                    using (var corners = new GraphicsPath(FillMode.Alternate))
                    using (var dim = new TextureBrush(_dimmed))
                    {
                        corners.AddRectangle(_sel);
                        corners.AddPath(shape, false);
                        g.FillPath(dim, corners);
                    }
                }
                if (_picked != null && (_tool == null || ObjectTool)) DrawEmojiFrame(g, _picked);
                g.ResetClip();
            }
            g.SmoothingMode = SmoothingMode.None;
            using (var border = new Pen(Accent)) g.DrawRectangle(border, _sel.X, _sel.Y, _sel.Width - 1, _sel.Height - 1);
            if (_ocrTimer != null) { DrawReading(g); return; }
            if (_sizeBox == null) DrawSizeLabel(g);
            if (!_adjusting) { DrawLens(g); return; }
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
            DrawLens(g);
        }

        // ---- magnifier ------------------------------------------------------------------------------------
        // Shown next to the pointer while a region is drawn or resized. Its cross lies on the line between two pixels
        // where the region's edge falls, so what is in and what is out can be told to the pixel.
        private const int LensPixels = 20; // screen pixels shown across; even, so the cross falls between two
        private Rectangle _lens;           // empty = hidden
        private Point _lensAt;

        // No region chosen yet: Esc can only mean "close" (CapturePage's keyboard hook asks).
        internal bool Choosing { get { return !_adjusting; } }

        private void MoveLens(Point at)
        {
            Rectangle old = _lens, area = MonitorAt(at);
            int side = LensPixels * U(6);
            _lens = LensBounds(at, new Size(side, side + U(30)), U(20), area);
            _lensAt = at;
            if (!old.IsEmpty && !area.Contains(old)) { Invalidate(); return; } // the hint follows to the other monitor
            Invalidate(old);
            Invalidate(_lens);
        }

        // Below right of the point; on the other side where that would leave the monitor.
        internal static Rectangle LensBounds(Point at, Size size, int gap, Rectangle area)
        {
            return new Rectangle(at.X + gap + size.Width <= area.Right ? at.X + gap : at.X - gap - size.Width,
                at.Y + gap + size.Height <= area.Bottom ? at.Y + gap : at.Y - gap - size.Height, size.Width, size.Height);
        }

        private void DrawLens(Graphics g)
        {
            if (_lens.IsEmpty) return;
            int cell = _lens.Width / LensPixels, half = LensPixels / 2;
            var view = new Rectangle(_lens.X, _lens.Bottom - _lens.Width, _lens.Width, _lens.Width);
            using (var back = new SolidBrush(BarColor)) g.FillRectangle(back, _lens);
            DrawText(g, "(" + (_lensAt.X + _origin.X) + ", " + (_lensAt.Y + _origin.Y) + ")", _labelFont, new Rectangle(_lens.X + U(26), _lens.Y, _lens.Width - U(28), view.Y - _lens.Y), true);
            GraphicsState state = g.Save();
            // Drawn with lines: the icon font's magnifier breaks up at this size.
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.TranslateTransform(_lens.X + U(6), _lens.Y + U(5));
            g.ScaleTransform(_ui, _ui);
            using (var pen = new Pen(Color.White, 2) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                g.DrawEllipse(pen, 1, 1, 14, 14);
                g.DrawLine(pen, 13.5f, 13.5f, 18.5f, 18.5f);
            }
            using (var plus = new Pen(Color.White, 2)) { g.DrawLine(plus, 5, 8, 11, 8); g.DrawLine(plus, 8, 5, 8, 11); }
            g.Restore(state);
            state = g.Save();
            g.SmoothingMode = SmoothingMode.None;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            var from = new Rectangle(_lensAt.X - half, _lensAt.Y - half, LensPixels, LensPixels);
            Rectangle seen = Rectangle.Intersect(from, ClientRectangle); // nothing to show past the edge of the screen
            if (!seen.IsEmpty)
                g.DrawImage(_screen, new Rectangle(view.X + (seen.X - from.X) * cell, view.Y + (seen.Y - from.Y) * cell, seen.Width * cell, seen.Height * cell), seen, GraphicsUnit.Pixel);
            g.Restore(state);
            g.SmoothingMode = SmoothingMode.None;
            using (var line = new Pen(Accent))
            {
                g.DrawLine(line, view.X + half * cell, view.Y, view.X + half * cell, view.Bottom - 1);
                g.DrawLine(line, view.X, view.Y + half * cell, view.Right - 1, view.Y + half * cell);
                g.DrawRectangle(line, _lens.X, _lens.Y, _lens.Width - 1, _lens.Height - 1);
            }
        }

        // ---- OCR --------------------------------------------------------------------------------------------
        // The region stays on screen while the text is read, with a scan line and a progress bar; the overlay closes when done.
        private void StartOcr()
        {
            if (_typing) CommitText();
            _picked = null;
            Bitmap picture = OcrImage = Render();
            _ocrTimer = new Timer { Interval = 30 };
            _ocrTimer.Tick += (s, e) =>
            {
                _ocrTick++;
                int target = _ocrProgress;
                if (target >= 0) _ocrShown += (target - _ocrShown) * 0.25f;
                Invalidate(Rectangle.Union(Rectangle.Inflate(_sel, 2, 2), ReadingBox()));
            };
            _ocrTimer.Start();
            Cursor = Cursors.AppStarting;
            Invalidate(); // drops the toolbar and handles
            System.Threading.Tasks.Task.Factory.StartNew(() =>
            {
                try
                {
                    string language;
                    OcrText = TextRecognizer.Read(picture, out language, p => _ocrProgress = p);
                    OcrLanguage = language;
                }
                catch (Exception ex) { OcrError = ex is System.Reflection.TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex; }
                try { BeginInvoke(new Action(() => { OcrDone = true; _ocrShown = 100; Refresh(); Close(); })); }
                catch (InvalidOperationException) { } // the user already left with Esc
            });
        }

        private Rectangle ReadingBox()
        {
            var box = new Rectangle(0, 0, U(260), U(54));
            box.X = _sel.X + (_sel.Width - box.Width) / 2;
            box.Y = _sel.Y + (_sel.Height - box.Height) / 2;
            box.X = Math.Max(8, Math.Min(box.X, ClientSize.Width - box.Width - 8));
            box.Y = Math.Max(8, Math.Min(box.Y, ClientSize.Height - box.Height - 8));
            return box;
        }

        private void DrawReading(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias; // the selection border before this turns smoothing off
            // A soft band sweeping down the region, like a scanner.
            if (_sel.Height > 8)
            {
                int band = Math.Min(60, _sel.Height / 2), y = _sel.Top + (_ocrTick * 6) % (_sel.Height + band) - band;
                var glow = new Rectangle(_sel.X, y, _sel.Width, band);
                g.SetClip(_sel);
                using (var brush = new LinearGradientBrush(glow, Color.FromArgb(0, Accent), Color.FromArgb(90, Accent), LinearGradientMode.Vertical))
                    g.FillRectangle(brush, glow.X, glow.Y + 1, glow.Width, glow.Height - 1);
                using (var line = new Pen(Color.FromArgb(220, Accent), 2)) g.DrawLine(line, _sel.Left, y + band, _sel.Right, y + band);
                g.ResetClip();
            }
            Rectangle box = ReadingBox();
            using (GraphicsPath card = RoundedPath(box, U(10)))
            using (var back = new SolidBrush(Color.FromArgb(235, 30, 30, 34))) g.FillPath(back, card);
            bool known = _ocrProgress >= 0;
            string text = "Đang đọc chữ…" + (known ? "  " + (int)Math.Round(_ocrShown) + "%" : "");
            DrawText(g, text, _labelFont, new Rectangle(box.X, box.Y + U(8), box.Width, U(20)), true);
            var track = new Rectangle(box.X + U(16), box.Bottom - U(16), box.Width - U(32), U(6));
            using (GraphicsPath path = RoundedPath(track, U(3)))
            using (var back = new SolidBrush(Color.FromArgb(70, 255, 255, 255))) g.FillPath(back, path);
            // Windows OCR gives no progress: a segment slides back and forth instead.
            int width = known ? (int)(track.Width * Math.Min(100, _ocrShown) / 100) : track.Width / 3;
            int x = known ? track.X : track.X + (int)((track.Width - width) * (0.5 - 0.5 * Math.Cos(_ocrTick * 0.08)));
            if (width >= track.Height)
                using (GraphicsPath fill = RoundedPath(new Rectangle(x, track.Y, width, track.Height), track.Height / 2))
                using (var bar = new SolidBrush(Accent)) g.FillPath(bar, fill);
        }

        private void DrawLabel(Graphics g, string text, Point at)
        {
            Size size = TextRenderer.MeasureText(text, _labelFont);
            var box = new Rectangle(at.X, at.Y, size.Width + 12, size.Height + 6);
            using (var back = new SolidBrush(Color.FromArgb(220, 30, 30, 34))) g.FillRectangle(back, box);
            DrawText(g, text, _labelFont, box, true);
        }

        // GDI+ anti-aliased text: GDI (TextRenderer) text on this buffer comes out jagged and ignores the toolbar's scaling.
        private static void DrawText(Graphics g, string text, Font font, RectangleF r, bool centre)
        {
            System.Drawing.Text.TextRenderingHint hint = g.TextRenderingHint;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit; // hinted, like the WPF window's text
            using (var format = new StringFormat(StringFormatFlags.NoWrap | StringFormatFlags.NoClip) { LineAlignment = StringAlignment.Center })
            {
                if (centre) format.Alignment = StringAlignment.Center;
                g.DrawString(text, font, Brushes.White, r, format);
            }
            g.TextRenderingHint = hint;
        }

        private void Draw(Graphics g, Mark m, bool caret)
        {
            List<Point> pts = m.Points;
            switch (m.Tool)
            {
                case DrawTool.Number:
                    DrawNumber(g, m);
                    return;
                case DrawTool.Emoji:
                    GraphicsState state = g.Save();
                    g.TranslateTransform(pts[0].X, pts[0].Y);
                    g.RotateTransform(m.Angle);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(EmojiRenderer.Get(m.Text), -m.Size / 2f, -m.Size / 2f, m.Size, m.Size);
                    g.Restore(state);
                    return;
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
                add(92, "Bắt đầu ghi", Finish, () => false, (g, r) =>
                {
                    using (GraphicsPath path = RoundedPath(r, 7)) using (var fill = new SolidBrush(Color.FromArgb(229, 57, 53))) g.FillPath(fill, path);
                    g.FillEllipse(Brushes.White, r.X + 10, r.Y + 9, 10, 10);
                    using (var f = new Font("Segoe UI", 12f, FontStyle.Bold, GraphicsUnit.Pixel))
                        DrawText(g, "Ghi", f, new Rectangle(r.X + 24, r.Y, r.Width - 28, r.Height), true);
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
                        DrawText(g, "T", f, r, true);
                });
                tool(DrawTool.Number, "Đánh số ①②③: bấm vào ảnh để đặt số tiếp theo; kéo, co giãn, xoay như emoji", (g, r) =>
                {
                    using (var p = new Pen(Color.White, 1.5f)) g.DrawEllipse(p, r.X + 6, r.Y + 6, r.Width - 12, r.Height - 12);
                    using (var f = new Font("Segoe UI", 10f, FontStyle.Bold, GraphicsUnit.Pixel))
                        DrawText(g, "1", f, r, true);
                });
                button("Emoji: chọn rồi bấm vào ảnh; kéo để di chuyển, kéo góc để co giãn, nút tròn để xoay, Delete để xóa",
                    () =>
                    {
                        if (_emojiPicker != null) { _emojiPicker.Close(); return; }
                        // The click that closed the picker (it closes when it loses focus) keeps the tool on.
                        if (unchecked(Environment.TickCount - _emojiPickerClosedAt) < 300) return;
                        if (_tool == DrawTool.Emoji) { _tool = null; return; } // second click: tool off
                        _tool = DrawTool.Emoji;
                        ToggleEmojiPicker();
                    }, () => _tool == DrawTool.Emoji, (g, r) =>
                    {
                        InterpolationMode mode = g.InterpolationMode;
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.DrawImage(EmojiRenderer.Get("🙂", 64), r.X + 5, r.Y + 5, r.Width - 10, r.Height - 10);
                        g.InterpolationMode = mode;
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
                if (!_live) { // while recording: just the drawing tools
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
                button("Lấy chữ trong vùng (OCR) và copy", () => StartOcr(), () => false, (g, r) =>
                {
                    using (var p = new Pen(Color.White, 1.5f))
                    {
                        int a = r.X + 7, b = r.Y + 7, c = r.Right - 7, d = r.Bottom - 7;
                        g.DrawLines(p, new[] { new Point(a, b + 4), new Point(a, b), new Point(a + 4, b) });
                        g.DrawLines(p, new[] { new Point(c - 4, b), new Point(c, b), new Point(c, b + 4) });
                        g.DrawLines(p, new[] { new Point(a, d - 4), new Point(a, d), new Point(a + 4, d) });
                        g.DrawLines(p, new[] { new Point(c - 4, d), new Point(c, d), new Point(c, d - 4) });
                    }
                    using (var f = new Font("Segoe UI", 10f, FontStyle.Bold, GraphicsUnit.Pixel))
                        DrawText(g, "T", f, r, true);
                });
                button("Copy (Ctrl+C)", CopyAndClose, () => false, (g, r) => DrawGlyph(g, "", r));
                button("Đóng (Esc)", Close, () => false, (g, r) => DrawGlyph(g, "", r));
                }
            }

            int width = U(x - Gap + Pad), height = U(Btn + Pad * 2);
            Rectangle area = Screen.FromRectangle(new Rectangle(_sel.X + _origin.X, _sel.Y + _origin.Y, Math.Max(1, _sel.Width), Math.Max(1, _sel.Height))).Bounds;
            area.Offset(-_origin.X, -_origin.Y);
            int left = Math.Max(area.X + 4, Math.Min(_sel.Right - width, area.Right - width - 4));
            // Live: above the area, left-aligned, clear of the time/Stop bar (below, on the right); inside at the top when full screen.
            if (_live) left = Math.Max(area.X + 4, Math.Min(_sel.X, area.Right - width - 4));
            int top = _live ? (_sel.Y - 8 - height >= area.Y ? _sel.Y - 8 - height : _sel.Bottom + 8 + height <= area.Bottom ? _sel.Bottom + 8 : _sel.Y + 8)
                : _sel.Bottom + 8 + height <= area.Bottom ? _sel.Bottom + 8
                : _sel.Y - 8 - height >= area.Y ? _sel.Y - 8 - height
                : _sel.Bottom - height - 8;
            _bar = new Rectangle(left, top, width, height);
            foreach (ToolButton b in _buttons)
            {
                Rectangle r = b.Bounds;
                b.Logical = r.Size;
                b.Bounds = new Rectangle(left + U(r.X), top + U(r.Y), U(r.Width), U(r.Height));
            }
        }

        private void DrawSlider(Graphics g, Rectangle r, int value, int min, int max, string unit)
        {
            int x0 = r.X + 8, x1 = r.Right - 40, y = r.Y + r.Height / 2;
            int knob = x0 + (int)Math.Round((value - min) / (double)(max - min) * (x1 - x0));
            using (var track = new Pen(Color.FromArgb(90, 255, 255, 255), 3)) g.DrawLine(track, x0, y, x1, y);
            using (var fill = new Pen(Accent, 3)) g.DrawLine(fill, x0, y, knob, y);
            g.FillEllipse(Brushes.White, knob - 6, y - 6, 12, 12);
            DrawText(g, value + unit, _barFont, new Rectangle(x1 + 6, r.Y, r.Right - x1 - 6, r.Height), false);
        }

        private void DrawGlyph(Graphics g, string glyph, Rectangle r)
        {
            DrawText(g, glyph, _iconFont, r, true);
        }

        private void DrawToolbar(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath path = RoundedPath(_bar, U(10)))
            using (var back = new SolidBrush(BarColor)) g.FillPath(back, path);
            ToolButton previous = null;
            foreach (ToolButton b in _buttons)
            {
                bool active = b.Active();
                if (active || (b == _hover && !b.Slider))
                    using (GraphicsPath path = RoundedPath(b.Bounds, U(7)))
                    using (var fill = new SolidBrush(active ? Accent : ButtonHover)) g.FillPath(fill, path);
                // A thin divider where the gap between two buttons is wider than usual.
                if (previous != null && b.Bounds.X - previous.Bounds.Right > 4)
                    using (var line = new Pen(Color.FromArgb(80, 255, 255, 255)))
                    {
                        int mid = (previous.Bounds.Right + b.Bounds.X) / 2;
                        g.DrawLine(line, mid, _bar.Y + U(12), mid, _bar.Bottom - U(12));
                    }
                // Icons are drawn at their 96-DPI size, scaled as vectors so they stay sharp at any DPI.
                GraphicsState state = g.Save();
                g.TranslateTransform(b.Bounds.X, b.Bounds.Y);
                g.ScaleTransform(b.Bounds.Width / (float)b.Logical.Width, b.Bounds.Height / (float)b.Logical.Height);
                b.Icon(g, new Rectangle(Point.Empty, b.Logical));
                g.Restore(state);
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
