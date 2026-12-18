using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using static CalradiaLink.UiMetrics;

namespace CalradiaLink
{
    // 保留系统的可调整窗口样式、任务栏与贴靠行为，标题栏由应用绘制。
    public class WindowFrame : Form
    {
        const int NcCalcSize = 0x83, NcHitTest = 0x84, NcLeftDown = 0xA1, NcRightUp = 0xA5;
        const int Caption = 2, LeftEdge = 10, RightEdge = 11, TopEdge = 12, BottomEdge = 15;
        [StructLayout(LayoutKind.Sequential)]
        struct Margins { public int Left, Right, Top, Bottom; }
        [StructLayout(LayoutKind.Sequential)]
        struct Rect { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] static extern bool ReleaseCapture();
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wp, IntPtr lp);
        [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr hwnd);
        [DllImport("dwmapi.dll")] static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref Margins margins);
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
        Button zoom;
        Control rail;
        public WindowFrame() { FormBorderStyle = FormBorderStyle.None; }

        protected override CreateParams CreateParams
        {
            get
            {
                var p = base.CreateParams;
                // WS_THICKFRAME | WS_SYSMENU | WS_MINIMIZEBOX | WS_MAXIMIZEBOX
                p.Style |= 0x000F0000;
                return p;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (Environment.OSVersion.Version.Major < 6) return;
            try
            {
                var m = new Margins { Left = 1, Right = 1, Top = 1, Bottom = 1 };
                DwmExtendFrameIntoClientArea(Handle, ref m);
                int round = 2, line = 0xDADADA;
                DwmSetWindowAttribute(Handle, 33, ref round, sizeof(int));
                DwmSetWindowAttribute(Handle, 34, ref line, sizeof(int));
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == NcCalcSize && m.LParam != IntPtr.Zero)
            {
                if (IsZoomed(m.HWnd))
                {
                    var box = (Rect)Marshal.PtrToStructure(m.LParam, typeof(Rect));
                    var work = Screen.FromRectangle(Rectangle.FromLTRB(box.Left, box.Top, box.Right, box.Bottom)).WorkingArea;
                    var r = new Rect { Left=work.Left, Top=work.Top, Right=work.Right, Bottom=work.Bottom };
                    Marshal.StructureToPtr(r, m.LParam, false);
                }
                m.Result = IntPtr.Zero;
                return;
            }
            if (m.Msg == NcHitTest)
            {
                Point pt = PointToClient(new Point(unchecked((int)m.LParam.ToInt64())));
                int grip = Padding.Left;
                bool l = pt.X < grip, r = pt.X >= ClientSize.Width - grip;
                bool t = pt.Y < grip, b = pt.Y >= ClientSize.Height - grip;
                int edge = t ? TopEdge + (l ? 1 : r ? 2 : 0) : b ? BottomEdge + (l ? 1 : r ? 2 : 0)
                    : l ? LeftEdge : r ? RightEdge : 1;
                m.Result = (IntPtr)(WindowState == FormWindowState.Normal ? edge : 1);
                return;
            }
            base.WndProc(ref m);
        }

        void ToggleWindow() => WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;

        protected Control WindowButtons(Control sidebar, params Control[] dragAreas)
        {
            rail = sidebar;
            Padding = Gap(5);
            DoubleBuffered = true;
            ResizeRedraw = true;
            var controls = new FlowLayoutPanel { AutoSize = true, WrapContents = false,
                Anchor = AnchorStyles.Right, Margin = Gap(18, 0, 0, 0) };
            Button Command(string name, string glyph, Action action, bool close = false)
            {
                var b = new Button { Text = glyph, AccessibleName = name, FlatStyle = FlatStyle.Flat, Size = ScaledSize(39, 34),
                    Margin = Padding.Empty, ForeColor = Theme.Text, Font = UiType("Segoe MDL2 Assets",10f) };
                b.FlatAppearance.BorderSize = 0;
                b.FlatAppearance.MouseOverBackColor = close ? Color.FromArgb(198, 43, 28) : Theme.Hover;
                b.FlatAppearance.MouseDownBackColor = close ? Theme.Danger : Theme.Pressed;
                if (close)
                {
                    b.MouseEnter += (s,e) => b.ForeColor = Color.White;
                    b.MouseLeave += (s,e) => b.ForeColor = Theme.Text;
                }
                b.Click += (s,e) => action();
                controls.Controls.Add(b);
                return b;
            }
            Command("最小化", "\uE921", () => WindowState = FormWindowState.Minimized);
            zoom = Command("最大化", "\uE922", ToggleWindow);
            Command("关闭", "\uE8BB", Close, true);
            foreach (var c in dragAreas)
            {
                c.MouseDown += (s,e) =>
                {
                    if (e.Button == MouseButtons.Left && e.Clicks == 2) { ToggleWindow(); return; }
                    if (e.Button != MouseButtons.Left && e.Button != MouseButtons.Right) return;
                    ReleaseCapture();
                    var pt = c.PointToScreen(e.Location);
                    SendMessage(Handle, e.Button == MouseButtons.Left ? NcLeftDown : NcRightUp, (IntPtr)Caption,
                        (IntPtr)((pt.X & 0xffff) | (pt.Y << 16)));
                };
            }
            return controls;
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (zoom == null || WindowState == FormWindowState.Minimized) return;
            bool large = WindowState == FormWindowState.Maximized;
            zoom.Text = large ? "\uE923" : "\uE922";
            zoom.AccessibleName = large ? "还原" : "最大化";
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (rail == null) return;
            using (var bg = new SolidBrush(Theme.Rail))
                e.Graphics.FillRectangle(bg, 0, 0, rail.Right, ClientSize.Height);
            using (var pen = new Pen(Theme.Border))
            {
                e.Graphics.DrawLine(pen, rail.Right - 1, 0, rail.Right - 1, ClientSize.Height);
                if (WindowState == FormWindowState.Normal)
                    e.Graphics.DrawRectangle(pen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
            }
        }
    }
}
