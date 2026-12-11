using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Gdi = System.Drawing;
using WF = System.Windows.Forms;

namespace VietDang.VTool.Wpf
{
    // One AI agent whose plan limits are watched: what was last read, and whether it is switched on.
    internal sealed class Agent
    {
        internal readonly AgentKind Kind;
        internal readonly string Name;
        internal UsageReport Report;     // the last good one; kept through a passing failure, for an hour
        internal UsageException Problem; // of the last try
        internal bool Enabled { get; private set; }
        internal bool Reading { get; private set; }
        internal event Action Changed;
        private DateTime _tried = DateTime.MinValue;
        private bool _again; // asked for while reading

        internal Agent(AgentKind kind, string name)
        {
            Kind = kind;
            Name = name;
            Enabled = AppSetting.Get("Usage" + kind, 0) == 1;
        }

        internal double? Used { get { return Report == null ? (double?)null : 1 - Report.Remaining; } }

        internal void Enable(bool on, Dispatcher dispatcher)
        {
            Enabled = on;
            AppSetting.Set("Usage" + Kind, on ? 1 : 0);
            Changed();
            Refresh(dispatcher);
        }

        // Time for another read: the interval is over, or a limit was reset since the last one.
        internal bool Due(int minutes)
        {
            if (!Enabled || Reading) return false;
            DateTime now = DateTime.Now;
            if (now - _tried >= TimeSpan.FromMinutes(minutes)) return true;
            if (Report == null || now - _tried < TimeSpan.FromMinutes(1)) return false;
            foreach (UsageGroup group in Report.Groups) foreach (UsageLimit limit in group.Limits) if (limit.Reset > _tried && limit.Reset <= now) return true;
            return false;
        }

        internal void Refresh(Dispatcher dispatcher)
        {
            if (!Enabled) return;
            if (Reading) { _again = true; return; } // the read under way may predate what this one was asked for, such as a sign-in
            Reading = true;
            Changed();
            new Thread(() =>
            {
                UsageReport report = null;
                UsageException problem = null;
                try { report = AgentUsage.Read(Kind); }
                catch (UsageException ex) { problem = ex; }
                catch (Exception ex) { problem = new UsageException(UsageProblem.Failed, ex.Message); }
                dispatcher.BeginInvoke(new Action(() =>
                {
                    Reading = false;
                    _tried = DateTime.Now;
                    Problem = problem;
                    if (report != null) Report = report;
                    else if (problem.Problem != UsageProblem.Failed || Report != null && DateTime.Now - Report.Time > TimeSpan.FromHours(1)) Report = null;
                    Changed();
                    if (_again) { _again = false; Refresh(dispatcher); }
                }));
            }) { IsBackground = true, Name = "Read " + Name + " limits" }.Start();
        }

        // One-colour line icon for the given size in pixels: an asterisk, an "A" that is also an arrow up, a ">_" window.
        // Built anew for each size with its points on whole pixels and an even stroke, so straight edges stay sharp at 16.
        internal DrawingImage Logo(int size, Brush brush)
        {
            Func<double, double> at = v => Math.Round(v * size / 16);
            double stroke = 2 * Math.Max(1, Math.Round(size / 24.0)), middle = size / 2.0;
            var pen = new Pen(brush, stroke) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            var drawing = new DrawingGroup();
            using (DrawingContext dc = drawing.Open())
            {
                dc.DrawRectangle(Brushes.Transparent, null, new System.Windows.Rect(0, 0, size, size)); // keeps the margins
                if (Kind == AgentKind.Claude)
                {
                    double arm = middle - 1 - stroke / 2, x = arm * Math.Sqrt(3) / 2, y = arm / 2;
                    dc.DrawLine(pen, new Point(middle, middle - arm), new Point(middle, middle + arm));
                    dc.DrawLine(pen, new Point(middle - x, middle - y), new Point(middle + x, middle + y));
                    dc.DrawLine(pen, new Point(middle - x, middle + y), new Point(middle + x, middle - y));
                }
                else if (Kind == AgentKind.Antigravity)
                {
                    dc.DrawLine(pen, new Point(at(2), at(14)), new Point(middle, at(2)));
                    dc.DrawLine(pen, new Point(middle, at(2)), new Point(at(14), at(14)));
                    dc.DrawLine(pen, new Point(at(2), at(14)), new Point(middle, at(10)));
                    dc.DrawLine(pen, new Point(middle, at(10)), new Point(at(14), at(14)));
                }
                else
                {
                    dc.DrawRoundedRectangle(null, pen, new System.Windows.Rect(new Point(at(1), at(2)), new Point(at(15), at(14))), at(2), at(2));
                    dc.DrawLine(pen, new Point(at(4), at(5)), new Point(at(7), at(8)));
                    dc.DrawLine(pen, new Point(at(7), at(8)), new Point(at(4), at(11)));
                    dc.DrawLine(pen, new Point(at(9), at(11)), new Point(at(12), at(11)));
                }
            }
            return new DrawingImage(drawing);
        }
    }
    // Every agent switched on gets a tray icon: a ring around the percentage used (no "%": there is no room) in the colour
    // of how full it is, with the agent's mark in its own colour. Pointing at it shows every limit; clicking does nothing.
    internal sealed class UsageTray : IDisposable
    {
        private readonly Agent[] _agents;
        private readonly WF.NotifyIcon[] _icons;
        private readonly Window _panel;
        private readonly Border _panelBody;
        private readonly DispatcherTimer _hover = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        private Agent _shown;       // whose limits the panel shows
        private Gdi.Point _hoverAt; // last mouse position over its icons

        internal UsageTray(Agent[] agents)
        {
            _agents = agents;
            _icons = new WF.NotifyIcon[agents.Length];
            // Always created, in this order: Windows remembers which icons were pulled out of the overflow by a number
            // WinForms hands out in creation order.
            for (int i = 0; i < agents.Length; i++)
            {
                Agent agent = agents[i];
                _icons[i] = new WF.NotifyIcon();
                _icons[i].MouseMove += (s, e) => ShowPanel(agent);
            }
            _panelBody = new Border { Background = Ui.Surface, BorderBrush = Ui.Strong, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(16, 13, 16, 13) };
            _panel = new Window
            {
                Title = Program.AppName + " · hạn mức", Content = _panelBody, WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent,
                ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false, Topmost = true, Focusable = false, Width = 330, SizeToContent = SizeToContent.Height,
                FontFamily = Ui.Sans, FontSize = 12.5, Foreground = Ui.Text, UseLayoutRounding = true
            };
            TextOptions.SetTextFormattingMode(_panel, TextFormattingMode.Display);
            _hover.Tick += (s, e) => { if (!StillOver()) HidePanel(); };
        }

        public void Dispose()
        {
            _hover.Stop();
            _panel.Close();
            foreach (WF.NotifyIcon icon in _icons) Remove(icon);
        }

        // Call when an agent's numbers or switch change, or the taskbar turned light or dark.
        internal void Update()
        {
            int size = Ui.SmallIconSize;
            bool light = LightTaskbar();
            for (int i = 0; i < _agents.Length; i++)
            {
                Agent agent = _agents[i];
                if (!agent.Enabled)
                {
                    _icons[i].Visible = false;
                    if (_shown == agent) HidePanel();
                    continue;
                }
                using (Gdi.Bitmap ring = DrawRing(size, agent.Kind, agent.Used, light)) Show(_icons[i], ring, agent.Name);
            }
            if (_shown != null) _panelBody.Child = BuildPanel(_shown);
        }

        private static void Remove(WF.NotifyIcon icon)
        {
            Gdi.Icon old = icon.Icon;
            icon.Dispose();
            if (old != null) old.Dispose();
        }

        private static void Show(WF.NotifyIcon icon, Gdi.Bitmap picture, string name)
        {
            Gdi.Icon old = icon.Icon;
            icon.Icon = Ui.ToIcon(picture);
            if (old != null) old.Dispose();
            if (icon.Visible) return;
            // Named while it is added, so Windows lists it by name in its taskbar settings; then nameless, as a tooltip
            // would cover the panel.
            icon.Text = Program.AppName + " · hạn mức " + name;
            icon.Visible = true;
            icon.Text = "";
        }

        // 0 = fine, 1 = getting full, 2 = nearly or all used up; by the whole percentage shown.
        internal static int Severity(double used)
        {
            double percent = Math.Round(used * 100);
            return percent >= 95 ? 2 : percent >= 75 ? 1 : 0;
        }

        // The marks at 16 pixels, dot by dot: smoothed lines are only a blur at that size.
        private static readonly string[][] MarkDots =
        {
            new[] { "..#..", "#.#.#", ".###.", "#.#.#", "..#.." }, new[] { "..#..", "..#..", ".###.", ".#.#.", "#...#" }, new[] { "#....", ".#...", "..#..", ".#...", "#.###" }
        };

        private static bool LightTaskbar()
        {
            return Convert.ToInt32(Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", 1) ?? 1) != 0;
        }

        private static Gdi.Color Tint(double alpha, int rgb) { return Gdi.Color.FromArgb((int)(alpha * 255), Gdi.Color.FromArgb(rgb)); }

        private static void DrawMark(Gdi.Graphics g, int size, int agent, Gdi.SolidBrush fill, float left, float top)
        {
            if (size < 20)
            {
                for (int y = 0; y < 5; y++) for (int x = 0; x < 5; x++) if (MarkDots[agent][y][x] == '#') g.FillRectangle(fill, left + x, top + y, 1, 1);
                return;
            }
            // On a 12 by 12 grid.
            Gdi.Drawing2D.GraphicsState plain = g.Save();
            g.TranslateTransform(left, top);
            g.ScaleTransform(5.8f * size / 192, 5.8f * size / 192);
            using (var pen = new Gdi.Pen(fill.Color, 2) { StartCap = Gdi.Drawing2D.LineCap.Round, EndCap = Gdi.Drawing2D.LineCap.Round, LineJoin = Gdi.Drawing2D.LineJoin.Round })
            {
                if (agent == 0) { g.DrawLine(pen, 6, 1, 6, 11); g.DrawLine(pen, 1.7f, 3.5f, 10.3f, 8.5f); g.DrawLine(pen, 10.3f, 3.5f, 1.7f, 8.5f); }
                else if (agent == 1) g.FillPolygon(fill, new[] { new Gdi.PointF(6, 0.5f), new Gdi.PointF(11, 11), new Gdi.PointF(8, 11), new Gdi.PointF(6, 6.8f), new Gdi.PointF(4, 11), new Gdi.PointF(1, 11) });
                else { g.DrawLines(pen, new[] { new Gdi.PointF(1.5f, 2.2f), new Gdi.PointF(5.3f, 5.8f), new Gdi.PointF(1.5f, 9.4f) }); g.DrawLine(pen, 6.8f, 10, 10.8f, 10); }
            }
            g.Restore(plain);
        }

        // Scaled and placed by the ink itself, with its top and foot on whole pixels so that they stay sharp.
        private static void DrawDigits(Gdi.Graphics g, string text, Gdi.Brush brush, float middle, float foot, float high, float most)
        {
            using (var path = new Gdi.Drawing2D.GraphicsPath())
            using (var family = new Gdi.FontFamily("Segoe UI"))
            using (var fit = new Gdi.Drawing2D.Matrix())
            {
                path.AddString(text, family, (int)Gdi.FontStyle.Bold, 100, Gdi.PointF.Empty, Gdi.StringFormat.GenericTypographic);
                Gdi.RectangleF box = path.GetBounds();
                float tall = high / Math.Max(box.Height, 50), wide = Math.Min(tall * 1.25f, most / box.Width);
                fit.Translate(middle, foot - high / 2);
                fit.Scale(wide, tall);
                fit.Translate(-box.X - box.Width / 2, -box.Y - box.Height / 2);
                path.Transform(fit);
                g.FillPath(brush, path);
            }
        }

        // A ring that fills with use and turns amber, then red, with the percentage inside and the mark on its corner. It runs
        // from below the badge round to the top: behind the badge, the first quarter of it could not be seen.
        internal static Gdi.Bitmap DrawRing(int size, AgentKind kind, double? used, bool light)
        {
            int agent = kind == AgentKind.Claude ? 0 : kind == AgentKind.Antigravity ? 1 : 2;
            Gdi.Color tone = Tint(1, (light ? new[] { 0x16A34A, 0xD97706, 0xDC2626 } : new[] { 0x22C55E, 0xF59E0B, 0xEF4444 })[Severity(used ?? 0)]);
            Gdi.Color mark = Tint(1, (light ? new[] { 0xB45309, 0x2563EB, 0x059669 } : new[] { 0xF0916F, 0x60A5FA, 0x34D399 })[agent]);
            Gdi.Color ink = light ? Tint(1, 0x18181B) : Gdi.Color.White;
            float unit = size / 16f, stroke = Math.Max(1.6f, 1.5f * unit), side = size - stroke;
            var bitmap = new Gdi.Bitmap(size, size, Gdi.Imaging.PixelFormat.Format32bppArgb);
            using (Gdi.Graphics g = Gdi.Graphics.FromImage(bitmap))
            {
                g.PixelOffsetMode = Gdi.Drawing2D.PixelOffsetMode.Half;
                g.SmoothingMode = Gdi.Drawing2D.SmoothingMode.AntiAlias;
                using (var track = new Gdi.Pen(light ? Tint(0.16, 0) : Tint(0.18, 0xFFFFFF), stroke)) g.DrawArc(track, stroke / 2, stroke / 2, side, side, 0, 270);
                using (var arc = new Gdi.Pen(tone, stroke) { StartCap = Gdi.Drawing2D.LineCap.Round, EndCap = Gdi.Drawing2D.LineCap.Round })
                    if (used > 0) g.DrawArc(arc, stroke / 2, stroke / 2, side, side, 0, (float)(270 * Math.Min(1, used.Value)));

                using (var fill = new Gdi.SolidBrush(mark)) DrawMark(g, size, agent, fill, size < 20 ? size - 5 : 10.2f * unit, 0);

                string text = used == null ? "–" : Math.Round(used.Value * 100).ToString(CultureInfo.InvariantCulture);
                using (var brush = new Gdi.SolidBrush(ink)) DrawDigits(g, text, brush, size / 2f, (float)Math.Round(12 * unit), (float)Math.Round(6.6 * unit), 10.6f * unit);
            }
            return bitmap;
        }

        // ---------- Panel with every limit, by the icons pointed at ----------

        private void ShowPanel(Agent agent)
        {
            _hoverAt = WF.Cursor.Position;
            if (_shown == agent) return;
            _shown = agent;
            _panelBody.Child = BuildPanel(agent);
            _panel.Opacity = 0; // until it is in place
            _panel.Show();
            _panel.UpdateLayout();
            var source = (HwndSource)PresentationSource.FromVisual(_panel);
            double scale = source.CompositionTarget.TransformToDevice.M11;
            int width = (int)Math.Ceiling(_panel.ActualWidth * scale), height = (int)Math.Ceiling(_panel.ActualHeight * scale);
            WF.Screen screen = WF.Screen.FromPoint(_hoverAt);
            Gdi.Rectangle area = screen.WorkingArea;
            int x = Math.Max(area.Left + 8, Math.Min(area.Right - width - 8, _hoverAt.X - width / 2));
            int y = area.Bottom < screen.Bounds.Bottom ? area.Bottom - height - 8 : area.Top < screen.Bounds.Top ? area.Top + 8 : Math.Max(area.Top + 8, _hoverAt.Y - height - 16);
            // In the overflow (^) box, never over it, so its icons can still be dragged out: above it, or else beside it.
            Rect box;
            IntPtr overflow = FindWindow("TopLevelWindowForOverflowXamlIsland", null);
            if (overflow != IntPtr.Zero && IsWindowVisible(overflow) && GetWindowRect(overflow, out box) && box.Left <= _hoverAt.X && _hoverAt.X < box.Right && box.Top <= _hoverAt.Y && _hoverAt.Y < box.Bottom)
            {
                if (box.Top - height - 8 >= area.Top) y = box.Top - height - 8;
                else
                {
                    x = box.Left - width - 8 >= area.Left ? box.Left - width - 8 : Math.Min(area.Right - width - 8, box.Right + 8);
                    y = Math.Max(area.Top + 8, Math.Min(area.Bottom - height - 8, box.Bottom - height));
                }
            }
            SetWindowPos(source.Handle, new IntPtr(-1), x, y, 0, 0, 0x0001 | 0x0010); // TOPMOST; NOSIZE, NOACTIVATE
            _panel.Opacity = 1;
            _hover.Start();
        }

        // The tray says when the mouse moves over an icon, never when it leaves: near the last spot counts as still over.
        private bool StillOver()
        {
            Gdi.Point now = WF.Cursor.Position;
            if (Math.Abs(now.X - _hoverAt.X) <= Ui.SmallIconSize / 2 && Math.Abs(now.Y - _hoverAt.Y) <= Ui.SmallIconSize / 2) return true;
            Rect panel;
            return GetWindowRect(new WindowInteropHelper(_panel).Handle, out panel) && now.X >= panel.Left && now.X < panel.Right && now.Y >= panel.Top - 12 && now.Y < panel.Bottom + 12;
        }

        private void HidePanel()
        {
            _hover.Stop();
            _shown = null;
            _panel.Hide();
        }

        internal static UIElement BuildPanel(Agent agent)
        {
            var stack = new StackPanel();
            var title = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            title.Children.Add(new Image { Source = agent.Logo(18, Ui.Text), Width = 18, Height = 18, Margin = new Thickness(0, 0, 8, 0) });
            title.Children.Add(new TextBlock { Text = "Hạn mức " + agent.Name, FontWeight = FontWeights.SemiBold, FontSize = 14, Foreground = Ui.Text, VerticalAlignment = VerticalAlignment.Center });
            stack.Children.Add(title);

            UsageReport report = agent.Report;
            if (agent.Problem != null) stack.Children.Add(Line(agent.Problem.Message, Ui.Red));
            else if (report == null) stack.Children.Add(Line("Đang đọc hạn mức…", Ui.Muted));
            if (report == null) return stack;

            if (report.Account != null) stack.Children.Add(Line(report.Account + (report.Plan == null ? "" : " · gói " + CultureInfo.InvariantCulture.TextInfo.ToTitleCase(report.Plan)), Ui.Muted, 11.5));
            foreach (UsageGroup group in report.Groups)
            {
                if (group.Name != null) stack.Children.Add(new TextBlock { Text = group.Name, FontWeight = FontWeights.SemiBold, FontSize = 13, Foreground = Ui.Text, Margin = new Thickness(0, 10, 0, 0) });
                if (!string.IsNullOrEmpty(group.Note)) stack.Children.Add(Line(group.Note, Ui.Muted, 11));
                foreach (UsageLimit limit in group.Limits) stack.Children.Add(BuildLimit(limit));
            }
            TextBlock time = Line("Cập nhật lúc " + report.Time.ToString("HH:mm"), Ui.Muted, 11);
            time.Margin = new Thickness(0, 12, 0, 0);
            stack.Children.Add(time);
            return stack;
        }

        private static TextBlock Line(string text, Brush brush, double size = 12) { return new TextBlock { Text = text, FontSize = size, Foreground = brush, TextWrapping = TextWrapping.Wrap }; }

        private static UIElement BuildLimit(UsageLimit limit)
        {
            double used = 1 - limit.Remaining;
            SolidColorBrush color = Severity(used) == 0 ? Ui.GreenBright : Severity(used) == 1 ? Ui.Amber : Ui.Red;
            var top = new DockPanel { Margin = new Thickness(0, 10, 0, 5) };
            var percent = new TextBlock { Text = "Đã dùng " + Math.Round(used * 100) + "%", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = color };
            DockPanel.SetDock(percent, Dock.Right);
            top.Children.Add(percent);
            top.Children.Add(new TextBlock { Text = limit.Name, FontSize = 12, Foreground = Ui.Body });

            var row = new StackPanel();
            row.Children.Add(top);
            row.Children.Add(new ProgressBar { Height = 6, Minimum = 0, Maximum = 1, Value = used, Foreground = color, Background = Ui.Border, BorderThickness = new Thickness(0), Template = PrintPage.RoundedBar(3) });
            string reset = limit.Reset != null ? "Đặt lại " + When(limit.Reset.Value) : limit.ResetText != null ? "Đặt lại " + limit.ResetText : null;
            if (reset != null) { TextBlock note = Line(reset, Ui.Muted, 11); note.Margin = new Thickness(0, 4, 0, 0); row.Children.Add(note); }
            return row;
        }

        private static string When(DateTime time)
        {
            TimeSpan left = time - DateTime.Now;
            string at = time.ToString(time.Date == DateTime.Today ? "HH:mm" : "HH:mm dd/MM");
            if (left <= TimeSpan.Zero) return "lúc " + at;
            string wait = left.TotalDays >= 1 ? (int)left.TotalDays + " ngày " + left.Hours + " giờ"
                : left.TotalHours >= 1 ? (int)left.TotalHours + " giờ " + left.Minutes + " phút" : Math.Max(1, left.Minutes) + " phút";
            return "sau " + wait + " (" + at + ")";
        }

        [StructLayout(LayoutKind.Sequential)] private struct Rect { internal int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Rect rect);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string name, string title);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    }
}
