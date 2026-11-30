using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

// The emoji picker that opens from the toolbar: every emoji Windows' own Segoe UI Emoji font has (about 1,400),
// grouped in tabs like Facebook's, plus the recently used ones. The list is read from the font at run time, so the
// app carries no emoji data. Click one, or move with the arrow keys and press Enter; Esc or a click elsewhere closes.
namespace VietDang.VTool.Wpf
{
    internal sealed class EmojiPicker : Form
    {
        // Useful annotation emoji, shown under "Recent" until the user has picked some.
        internal static readonly string[] Starter =
        {
            "✅", "❌", "⚠️", "❗", "❓", "💡", "📌", "🎯",
            "👉", "👈", "👆", "👇", "👍", "👎", "👏", "🙏",
            "⭐", "🔥", "❤️", "💯", "😊", "😂", "🤔", "👀"
        };

        private sealed class Group
        {
            internal string Name, Icon;
            internal int[] Ranges;              // pairs of first, last code point
            internal List<string> Items;
        }

        // Tabs in Facebook's order, each a set of Unicode blocks (the font decides which code points really exist).
        private static readonly Group[] Groups =
        {
            new Group { Name = "Gần đây", Icon = "🕒" },
            new Group { Name = "Mặt cười", Icon = "😀", Ranges = new[] { 0x1F600, 0x1F64F, 0x1F910, 0x1F92F, 0x1F970, 0x1F97F, 0x1F9D0, 0x1F9D0, 0x1FAE0, 0x1FAEF } },
            new Group { Name = "Người & cử chỉ", Icon = "👋", Ranges = new[] { 0x261D, 0x261D, 0x270A, 0x270D, 0x1F440, 0x1F4AA, 0x1F930, 0x1F93E, 0x1F9B5, 0x1F9BB, 0x1F9D1, 0x1F9DF, 0x1FAC3, 0x1FAC5, 0x1FAF0, 0x1FAF8 } },
            new Group { Name = "Động vật & thiên nhiên", Icon = "🐱", Ranges = new[] { 0x1F330, 0x1F344, 0x1F400, 0x1F43F, 0x1F490, 0x1F490, 0x1F980, 0x1F9AE, 0x1FAB0, 0x1FABF, 0x1FAD0, 0x1FAD0 } },
            new Group { Name = "Đồ ăn & uống", Icon = "🍔", Ranges = new[] { 0x1F345, 0x1F37F, 0x1F950, 0x1F96F, 0x1F9C0, 0x1F9CF, 0x1FAD1, 0x1FADF } },
            new Group { Name = "Hoạt động & du lịch", Icon = "⚽", Ranges = new[] { 0x1F380, 0x1F3FA, 0x1F680, 0x1F6FF, 0x26BD, 0x26FF, 0x1F93F, 0x1F94F } },
            new Group { Name = "Đồ vật", Icon = "💡", Ranges = new[] { 0x231A, 0x23FF, 0x1F4AB, 0x1F4FF, 0x1F500, 0x1F5FF, 0x1F9E0, 0x1F9FF, 0x1FA70, 0x1FAAF } },
            new Group { Name = "Biểu tượng", Icon = "❤️", Ranges = new[] { 0x203C, 0x2049, 0x2122, 0x21AA, 0x2600, 0x26BC, 0x2700, 0x27BF, 0x2934, 0x2935, 0x2B05, 0x2BFF, 0x3030, 0x3299, 0x1F170, 0x1F251, 0x1F300, 0x1F32F } },
        };

        private static readonly List<string> RecentList = new List<string>();
        private const int Columns = 9, Cell = 36, Pad = 8, TabHeight = 36, Rows = 7;
        private static readonly Color Surface = Color.FromArgb(40, 40, 44), Hover = Color.FromArgb(64, 64, 70), Accent = Color.FromArgb(59, 130, 246);
        private readonly string _current;
        private readonly Font _labelFont = new Font("Segoe UI", 11f, GraphicsUnit.Pixel);
        private int _group, _hover = -1, _hoverTab = -1, _focus, _scroll;
        private bool _keyboard;

        internal event Action<string> Picked;

        // Recently used emoji as one string ("✅ 👉 …"), for the tab to save between sessions.
        internal static string RecentText { get { return string.Join(" ", RecentList); } }
        internal static void LoadRecent(string text)
        {
            RecentList.Clear();
            foreach (string e in (text ?? "").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)) if (RecentList.Count < 36) RecentList.Add(e);
        }
        // Starts drawing what the picker shows first, so it is ready by the time the emoji button is clicked.
        internal static void Warm()
        {
            var first = new List<string>(RecentList);
            first.AddRange(Starter);
            foreach (Group group in Groups) first.Add(group.Icon);
            EmojiRenderer.Request(first, 32, null);
        }

        internal static string LastUsed { get { return RecentList.Count > 0 ? RecentList[0] : Starter[0]; } }

        internal EmojiPicker(string current)
        {
            _current = current;
            Groups[0].Items = RecentList.Count > 0 ? new List<string>(RecentList.Concat(Starter.Where(s => !RecentList.Contains(s)))) : new List<string>(Starter);
            _focus = Math.Max(0, Items.IndexOf(current));
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            ShowInTaskbar = false;
            TopMost = true;
            KeyPreview = true;
            BackColor = Surface;
            ClientSize = new Size(Pad * 2 + Columns * Cell, Pad + TabHeight + 22 + Rows * Cell + Pad);
            Text = "Chọn emoji";
            AccessibleName = "Chọn emoji";
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);

        }

        private List<string> Items
        {
            get
            {
                Group group = Groups[_group];
                if (group.Items == null)
                {
                    // Skin-tone modifiers and flag letters are only parts of other emoji.
                    group.Items = EmojiRenderer.Available(group.Ranges, cp => (cp >= 0x1F3FB && cp <= 0x1F3FF) || (cp >= 0x1F1E6 && cp <= 0x1F1FF));
                }
                return group.Items;
            }
        }

        private static void Remember(string emoji)
        {
            RecentList.Remove(emoji);
            RecentList.Insert(0, emoji);
            if (RecentList.Count > 36) RecentList.RemoveAt(RecentList.Count - 1);
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); WindowCorners.Round(this, 14); }
        protected override void OnShown(EventArgs e) { base.OnShown(e); Activate(); }
        protected override void OnDeactivate(EventArgs e) { base.OnDeactivate(e); Close(); }
        protected override void Dispose(bool disposing) { if (disposing) _labelFont.Dispose(); base.Dispose(disposing); }

        // ---- layout --------------------------------------------------------------------------------------------
        private Rectangle TabRect(int i) { return new Rectangle(Pad + i * Cell, Pad, Cell, TabHeight - 4); }
        private Rectangle Grid { get { return new Rectangle(Pad, Pad + TabHeight + 22, Columns * Cell, Rows * Cell); } }
        private int TotalRows { get { return (Items.Count + Columns - 1) / Columns; } }
        private int MaxScroll { get { return Math.Max(0, TotalRows * Cell - Grid.Height); } }
        private Rectangle CellRect(int i) { return new Rectangle(Grid.X + i % Columns * Cell, Grid.Y + i / Columns * Cell - _scroll, Cell, Cell); }

        private int CellAt(Point p)
        {
            if (!Grid.Contains(p)) return -1;
            int i = (p.Y - Grid.Y + _scroll) / Cell * Columns + (p.X - Grid.X) / Cell;
            return i < Items.Count ? i : -1;
        }

        private int TabAt(Point p)
        {
            for (int i = 0; i < Groups.Length; i++) if (TabRect(i).Contains(p)) return i;
            return -1;
        }

        private void ShowGroup(int group)
        {
            _group = group;
            _scroll = 0;
            _focus = 0;
            _hover = -1;
            Invalidate();
        }

        // ---- input ---------------------------------------------------------------------------------------------
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int hover = CellAt(e.Location), tab = TabAt(e.Location);
            if (hover != _hover || tab != _hoverTab) { _hover = hover; _hoverTab = tab; _keyboard = false; Invalidate(); }
            Cursor = hover >= 0 || tab >= 0 ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = _hoverTab = -1; Invalidate(); }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            int tab = TabAt(e.Location);
            if (tab >= 0) { ShowGroup(tab); return; }
            int i = CellAt(e.Location);
            if (i >= 0) Pick(i);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            _scroll = Math.Max(0, Math.Min(MaxScroll, _scroll - Math.Sign(e.Delta) * Cell * 2));
            _hover = CellAt(PointToClient(Cursor.Position));
            Invalidate();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            switch (keyData)
            {
                case Keys.Escape: Close(); return true;
                case Keys.Enter: case Keys.Space: if (_focus < Items.Count) Pick(_focus); return true;
                case Keys.Left: Step(-1); return true;
                case Keys.Right: Step(1); return true;
                case Keys.Up: Step(-Columns); return true;
                case Keys.Down: Step(Columns); return true;
                case Keys.PageUp: Step(-Columns * Rows); return true;
                case Keys.PageDown: Step(Columns * Rows); return true;
                case Keys.Tab: ShowGroup((_group + 1) % Groups.Length); return true;
                case Keys.Tab | Keys.Shift: ShowGroup((_group + Groups.Length - 1) % Groups.Length); return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void Step(int step)
        {
            if (Items.Count == 0) return;
            _focus = Math.Max(0, Math.Min(Items.Count - 1, _focus + step));
            int top = _focus / Columns * Cell;
            if (top < _scroll) _scroll = top;
            else if (top + Cell > _scroll + Grid.Height) _scroll = top + Cell - Grid.Height;
            _keyboard = true;
            Invalidate();
        }

        private void Pick(int i)
        {
            string emoji = Items[i];
            Remember(emoji);
            if (Picked != null) Picked(emoji);
            Close();
        }

        // ---- painting ------------------------------------------------------------------------------------------
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;


            for (int i = 0; i < Groups.Length; i++)
            {
                Rectangle r = TabRect(i);
                if (i == _hoverTab && i != _group) using (GraphicsPath bg = Rounded(Rectangle.Inflate(r, -2, -2), 8)) using (var fill = new SolidBrush(Hover)) g.FillPath(fill, bg);
                Bitmap icon;
                if (EmojiRenderer.TryGet(Groups[i].Icon, 32, out icon)) g.DrawImage(icon, Rectangle.Inflate(r, -7, -5));
                if (i == _group) using (var line = new SolidBrush(Accent)) g.FillRectangle(line, r.X + 6, r.Bottom, r.Width - 12, 3);
            }
            TextRenderer.DrawText(g, Groups[_group].Name, _labelFont, new Rectangle(Pad + 2, Pad + TabHeight, 200, 20), Color.FromArgb(170, 255, 255, 255), TextFormatFlags.VerticalCenter);

            Region clip = g.Clip;
            g.SetClip(Grid);
            int first = _scroll / Cell * Columns, last = Math.Min(Items.Count, (_scroll + Grid.Height) / Cell * Columns + Columns);
            // What is not drawn yet is drawn in the background; the grid repaints as it arrives.
            var visible = new List<string>(Items.GetRange(first, last - first));
            foreach (Group group in Groups) visible.Add(group.Icon);
            EmojiRenderer.Request(visible, 32, () => { try { if (!IsDisposed) BeginInvoke(new Action(Invalidate)); } catch (Exception) { } });
            for (int i = first; i < last; i++)
            {
                Rectangle r = CellRect(i);
                bool current = Items[i] == _current, hover = i == _hover, focus = _keyboard && i == _focus;
                if (current || hover || focus)
                    using (GraphicsPath bg = Rounded(Rectangle.Inflate(r, -2, -2), 8))
                    {
                        using (var fill = new SolidBrush(current ? Color.FromArgb(60, Accent) : Hover)) g.FillPath(fill, bg);
                        if (focus) using (var ring = new Pen(Accent, 2)) g.DrawPath(ring, bg);
                    }
                Bitmap image;
                if (EmojiRenderer.TryGet(Items[i], 32, out image)) g.DrawImage(image, new Rectangle(r.X + 4, r.Y + 4, 28, 28));
            }
            g.Clip = clip;
            if (MaxScroll > 0)
            {
                // A thin scroll indicator on the right edge.
                Rectangle grid = Grid;
                int height = Math.Max(24, grid.Height * grid.Height / (TotalRows * Cell));
                int top = grid.Y + (grid.Height - height) * _scroll / MaxScroll;
                using (var thumb = new SolidBrush(Color.FromArgb(90, 255, 255, 255))) g.FillRectangle(thumb, ClientSize.Width - 5, top, 3, height);
            }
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
