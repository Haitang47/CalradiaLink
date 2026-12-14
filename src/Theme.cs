using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace CalradiaLink
{
    /// <summary>白色主题：颜色、字体和几个自己画的控件（圆角按钮、卡片、导航栏、提示条）。</summary>
    public static class Theme
    {
        public static readonly Color Page = Color.FromArgb(246, 247, 249);
        public static readonly Color Surface = Color.White;
        public static readonly Color Border = Color.FromArgb(226, 229, 234);
        public static readonly Color BorderStrong = Color.FromArgb(203, 208, 216);
        public static readonly Color Text = Color.FromArgb(28, 32, 38);
        public static readonly Color TextMuted = Color.FromArgb(104, 112, 124);
        public static readonly Color Accent = Color.FromArgb(37, 99, 235);
        public static readonly Color AccentHover = Color.FromArgb(29, 78, 216);
        public static readonly Color AccentPressed = Color.FromArgb(30, 64, 175);
        public static readonly Color AccentSoft = Color.FromArgb(239, 245, 255);
        public static readonly Color Hover = Color.FromArgb(243, 245, 248);
        public static readonly Color Pressed = Color.FromArgb(232, 236, 241);
        public static readonly Color Success = Color.FromArgb(22, 128, 61);
        public static readonly Color Warning = Color.FromArgb(180, 83, 9);
        public static readonly Color Danger = Color.FromArgb(200, 38, 38);
        public static readonly Color Disabled = Color.FromArgb(160, 166, 176);

        public const string FontName = "Microsoft YaHei UI";
        public static readonly Font Body = new Font(FontName, 9F);
        public static readonly Font Bold = new Font(FontName, 9F, FontStyle.Bold);
        public static readonly Font Small = new Font(FontName, 8.25F);
        public static readonly Font CardTitle = new Font(FontName, 10F, FontStyle.Bold);
        public static readonly Font Big = new Font(FontName, 11F, FontStyle.Bold);
        public static readonly Font Title = new Font(FontName, 14F, FontStyle.Bold);
        public static readonly Font Nav = new Font(FontName, 10F);
        public static readonly Font NavActive = new Font(FontName, 10F, FontStyle.Bold);
        public static readonly Font Mono = new Font("Consolas", 9F);

        public static GraphicsPath RoundRect(RectangleF r, float radius)
        {
            var p = new GraphicsPath();
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            if (d <= 0.5f) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        /// <summary>控件实际显示出来的背景色（父控件的颜色会往下继承）。</summary>
        public static Color BackOf(Control c) => c?.Parent?.BackColor ?? Surface;

        public static void Muted(Label l) => l.ForeColor = TextMuted;

        // ---------------- 列表 ----------------
        public static void StyleList(ListView lv, int rowHeight = 26)
        {
            lv.BorderStyle = BorderStyle.None;
            lv.BackColor = Surface;
            lv.ForeColor = Text;
            lv.GridLines = false;
            lv.OwnerDraw = true;
            // 用一个空图片列表把行撑高
            lv.SmallImageList = new ImageList { ImageSize = new Size(1, rowHeight) };
            lv.DrawColumnHeader += (s, e) =>
            {
                using (var bg = new SolidBrush(Page)) e.Graphics.FillRectangle(bg, e.Bounds);
                using (var pen = new Pen(Border)) e.Graphics.DrawLine(pen, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
                var r = new Rectangle(e.Bounds.X + 8, e.Bounds.Y, e.Bounds.Width - 10, e.Bounds.Height);
                TextRenderer.DrawText(e.Graphics, e.Header.Text, Bold, r, TextMuted, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
            };
            lv.DrawItem += (s, e) => e.DrawDefault = true;
            lv.DrawSubItem += (s, e) => e.DrawDefault = true;
            DoubleBuffer(lv);
            // 最后一列占满剩下的宽度（不然右边会露出系统画的表头）
            int lastMin = -1;
            void Fill()
            {
                if (lv.Columns.Count == 0) return;
                var last = lv.Columns[lv.Columns.Count - 1];
                if (lastMin < 0) lastMin = last.Width;
                int others = 0;
                for (int i = 0; i < lv.Columns.Count - 1; i++) others += lv.Columns[i].Width;
                int w = Math.Max(lastMin, lv.ClientSize.Width - others - 1);
                if (last.Width != w) last.Width = w;
            }
            lv.ClientSizeChanged += (s, e) => Fill();
            lv.ColumnWidthChanged += (s, e) => { if (e.ColumnIndex != lv.Columns.Count - 1) Fill(); };
            lv.HandleCreated += (s, e) => Fill();
        }

        /// <summary>文字为空时整行收起来（不留空行）。</summary>
        public static void CollapseWhenEmpty(Label l)
        {
            l.Visible = !string.IsNullOrEmpty(l.Text);
            l.TextChanged += (s, e) => l.Visible = !string.IsNullOrEmpty(l.Text);
        }

        public static void DoubleBuffer(Control c)
        {
            try
            {
                typeof(Control).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                    ?.SetValue(c, true, null);
            }
            catch { }
        }

        // ---------------- 图标 ----------------
        /// <summary>画一个盾牌图标（窗口、托盘用）。</summary>
        public static Bitmap DrawLogo(int size)
        {
            var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                float s = size;
                using (var path = new GraphicsPath())
                {
                    // 盾牌：上边平、两侧往下收成尖
                    float l = s * 0.12f, r = s * 0.88f, t = s * 0.06f, b = s * 0.96f, mid = s * 0.5f;
                    path.AddLine(l, t + s * 0.08f, mid, t);
                    path.AddLine(mid, t, r, t + s * 0.08f);
                    path.AddBezier(r, t + s * 0.08f, r, s * 0.55f, s * 0.75f, s * 0.8f, mid, b);
                    path.AddBezier(mid, b, s * 0.25f, s * 0.8f, l, s * 0.55f, l, t + s * 0.08f);
                    path.CloseFigure();
                    using (var br = new LinearGradientBrush(new RectangleF(0, 0, s, s), Color.FromArgb(59, 130, 246), Color.FromArgb(29, 78, 216), 90f))
                        g.FillPath(br, path);
                }
                // 两把交叉的剑
                float w = Math.Max(1.2f, s / 14f);
                using (var pen = new Pen(Color.White, w) { StartCap = LineCap.Round, EndCap = LineCap.Triangle })
                {
                    g.DrawLine(pen, s * 0.32f, s * 0.70f, s * 0.68f, s * 0.24f);
                    g.DrawLine(pen, s * 0.68f, s * 0.70f, s * 0.32f, s * 0.24f);
                }
                using (var pen = new Pen(Color.White, w) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    g.DrawLine(pen, s * 0.27f, s * 0.58f, s * 0.43f, s * 0.70f);
                    g.DrawLine(pen, s * 0.73f, s * 0.58f, s * 0.57f, s * 0.70f);
                }
            }
            return bmp;
        }

        static Icon appIcon;
        public static Icon AppIcon
        {
            get
            {
                if (appIcon != null) return appIcon;
                try { appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
                if (appIcon == null || appIcon.Width < 16)
                    using (var bmp = DrawLogo(32)) appIcon = Icon.FromHandle(bmp.GetHicon());
                return appIcon;
            }
        }

        /// <summary>生成多尺寸 .ico（PNG 压缩，Vista 以后都认）。构建时用。</summary>
        public static void WriteIco(string path)
        {
            var sizes = new[] { 16, 24, 32, 48, 64, 128, 256 };
            var pngs = sizes.Select(sz =>
            {
                using (var b = DrawLogo(sz)) using (var ms = new MemoryStream()) { b.Save(ms, ImageFormat.Png); return ms.ToArray(); }
            }).ToList();
            using (var fs = File.Create(path))
            using (var w = new BinaryWriter(fs))
            {
                w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
                int offset = 6 + 16 * sizes.Length;
                for (int i = 0; i < sizes.Length; i++)
                {
                    w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i])); w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                    w.Write((byte)0); w.Write((byte)0); w.Write((short)1); w.Write((short)32);
                    w.Write(pngs[i].Length); w.Write(offset);
                    offset += pngs[i].Length;
                }
                foreach (var p in pngs) w.Write(p);
            }
        }

        [DllImport("user32.dll")] static extern bool FlashWindowEx(ref FLASHWINFO pwfi);
        [StructLayout(LayoutKind.Sequential)]
        struct FLASHWINFO { public uint cbSize; public IntPtr hwnd; public uint dwFlags; public uint uCount; public uint dwTimeout; }

        /// <summary>任务栏图标闪烁，直到窗口被切到前台。</summary>
        public static void Flash(Form f)
        {
            try
            {
                var fi = new FLASHWINFO { hwnd = f.Handle, dwFlags = 3 | 12, uCount = uint.MaxValue }; // FLASHW_ALL | FLASHW_TIMERNOFG
                fi.cbSize = (uint)Marshal.SizeOf(fi);
                FlashWindowEx(ref fi);
            }
            catch { }
        }
    }

    public enum ButtonKind { Secondary, Primary, Ghost, Danger }

    /// <summary>圆角按钮。</summary>
    public class UiButton : Button
    {
        ButtonKind kind;
        bool hover, down;

        public UiButton(ButtonKind kind = ButtonKind.Secondary)
        {
            this.kind = kind;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Padding = new Padding(10, 4, 10, 4);
            Margin = new Padding(0, 3, 8, 3);
            MinimumSize = new Size(0, 32);
            Cursor = Cursors.Hand;
            if (kind == ButtonKind.Primary) Font = Theme.Bold;
        }

        public ButtonKind Kind { get => kind; set { kind = value; Invalidate(); } }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { down = true; Invalidate(); } base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.BackOf(this));
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color fill, border, fore;
            switch (kind)
            {
                case ButtonKind.Primary:
                    fill = !Enabled ? Color.FromArgb(166, 190, 240) : down ? Theme.AccentPressed : hover ? Theme.AccentHover : Theme.Accent;
                    border = fill; fore = Color.White; break;
                case ButtonKind.Danger:
                    fill = !Enabled ? Theme.Surface : down ? Color.FromArgb(254, 226, 226) : hover ? Color.FromArgb(254, 242, 242) : Theme.Surface;
                    border = Enabled ? Color.FromArgb(252, 165, 165) : Theme.Border; fore = Enabled ? Theme.Danger : Theme.Disabled; break;
                case ButtonKind.Ghost:
                    fill = !Enabled ? Theme.BackOf(this) : down ? Theme.Pressed : hover ? Theme.Hover : Theme.BackOf(this);
                    border = fill; fore = Enabled ? Theme.Accent : Theme.Disabled; break;
                default:
                    fill = !Enabled ? Color.FromArgb(249, 250, 251) : down ? Theme.Pressed : hover ? Theme.Hover : Theme.Surface;
                    border = Enabled && (hover || Focused && ShowFocusCues) ? Theme.BorderStrong : Theme.Border;
                    fore = Enabled ? Theme.Text : Theme.Disabled; break;
            }
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (var path = Theme.RoundRect(r, 6))
            {
                using (var br = new SolidBrush(fill)) g.FillPath(br, path);
                using (var pen = new Pen(border)) g.DrawPath(pen, path);
            }
            TextRenderer.DrawText(g, Text, Font, ClientRectangle, fore,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        }
    }

    /// <summary>分段切换按钮（一组里只能选一个），选中时蓝底白字。</summary>
    public class UiToggle : RadioButton
    {
        bool hover;

        public UiToggle()
        {
            Appearance = Appearance.Button;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            AutoSize = true;
            TextAlign = ContentAlignment.MiddleCenter;
            Padding = new Padding(14, 4, 14, 4);
            Margin = new Padding(0, 3, 6, 3);
            MinimumSize = new Size(0, 32);
            Cursor = Cursors.Hand;
            Font = Theme.Bold;
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnCheckedChanged(EventArgs e) { Invalidate(); base.OnCheckedChanged(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.BackOf(this));
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color fill, border, fore;
            if (Checked)
            {
                fill = Enabled ? Theme.Accent : Color.FromArgb(166, 190, 240); border = fill; fore = Color.White;
            }
            else
            {
                fill = Enabled && hover ? Theme.Hover : Theme.Surface;
                border = Enabled && hover ? Theme.BorderStrong : Theme.Border;
                fore = Enabled ? Theme.Text : Theme.Disabled;
            }
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (var path = Theme.RoundRect(r, 6))
            {
                using (var br = new SolidBrush(fill)) g.FillPath(br, path);
                using (var pen = new Pen(border)) g.DrawPath(pen, path);
            }
            TextRenderer.DrawText(g, Text, Font, ClientRectangle, fore,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        }
    }

    /// <summary>白底圆角卡片，左上角有标题。内容放在 Content 里。</summary>
    public class Card : Panel
    {
        public string Title { get; }
        public Label TitleRight { get; } = new Label { AutoSize = true };
        const int Radius = 10;

        public Card(string title, Control content)
        {
            Title = title;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
            BackColor = Theme.Surface;
            Margin = new Padding(0, 0, 0, 12);
            int top = string.IsNullOrEmpty(title) ? 12 : 40;
            Padding = new Padding(14, top, 14, 12);
            if (content != null)
            {
                content.Dock = DockStyle.Fill;
                Controls.Add(content);
            }
        }

        public override Size GetPreferredSize(Size proposed)
        {
            // AutoSize 行里用：标题 + 内容的高度
            int w = proposed.Width > 0 && proposed.Width < 100000 ? proposed.Width : Width;
            int inner = Math.Max(10, w - Padding.Horizontal);
            int h = 0;
            foreach (Control c in Controls)
                if (c.Visible) h = Math.Max(h, c.GetPreferredSize(new Size(inner, 0)).Height);
            return new Size(w, h + Padding.Vertical);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.BackOf(this));
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (var path = Theme.RoundRect(r, Radius))
            {
                using (var br = new SolidBrush(Theme.Surface)) g.FillPath(br, path);
                using (var pen = new Pen(Theme.Border)) g.DrawPath(pen, path);
            }
            if (!string.IsNullOrEmpty(Title))
                TextRenderer.DrawText(g, Title, Theme.CardTitle, new Point(14, 12), Theme.Text, TextFormatFlags.NoPrefix);
        }
    }

    /// <summary>不显示标签头的 TabControl：切页交给上面的 NavBar。</summary>
    public class PageTabs : TabControl
    {
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x1328 && !DesignMode) { m.Result = (IntPtr)1; return; } // TCM_ADJUSTRECT：内容占满，不留标签头
            base.WndProc(ref m);
        }
    }

    /// <summary>顶部导航：文字 + 选中下划线。</summary>
    public class NavBar : Control
    {
        readonly TabControl tabs;
        readonly List<Rectangle> hit = new List<Rectangle>();
        int hover = -1;
        public Func<int, string> Badge;   // 页名后面的小红点文字（比如「有更新」）

        public NavBar(TabControl tabs)
        {
            this.tabs = tabs;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
            BackColor = Theme.Surface;
            Height = 44;
            Dock = DockStyle.Top;
            Cursor = Cursors.Hand;
            tabs.SelectedIndexChanged += (s, e) => Invalidate();
            tabs.ControlAdded += (s, e) => Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Surface);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            hit.Clear();
            int x = 16;
            for (int i = 0; i < tabs.TabCount; i++)
            {
                bool sel = i == tabs.SelectedIndex;
                var font = sel ? Theme.NavActive : Theme.Nav;
                string text = tabs.TabPages[i].Text;
                var sz = TextRenderer.MeasureText(g, text, font, Size.Empty, TextFormatFlags.NoPadding);
                string badge = Badge?.Invoke(i);
                int bw = string.IsNullOrEmpty(badge) ? 0 : TextRenderer.MeasureText(g, badge, Theme.Small, Size.Empty, TextFormatFlags.NoPadding).Width + 12;
                var r = new Rectangle(x, 0, sz.Width + 24 + (bw > 0 ? bw + 4 : 0), Height);
                hit.Add(r);
                if (i == hover && !sel)
                    using (var path = Theme.RoundRect(new RectangleF(r.X + 2, 6, r.Width - 4, Height - 14), 6))
                    using (var br = new SolidBrush(Theme.Hover)) g.FillPath(br, path);
                TextRenderer.DrawText(g, text, font, new Rectangle(r.X + 12, 0, sz.Width + 4, Height - 3), sel ? Theme.Accent : Theme.TextMuted,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                if (bw > 0)
                {
                    var br2 = new RectangleF(r.X + 12 + sz.Width + 6, Height / 2f - 10, bw, 18);
                    using (var path = Theme.RoundRect(br2, 9))
                    using (var b = new SolidBrush(Theme.Danger)) g.FillPath(b, path);
                    TextRenderer.DrawText(g, badge, Theme.Small, Rectangle.Round(br2), Color.White,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                }
                if (sel)
                    using (var path = Theme.RoundRect(new RectangleF(r.X + 10, Height - 4, r.Width - 20, 4), 2))
                    using (var br = new SolidBrush(Theme.Accent)) g.FillPath(br, path);
                x = r.Right + 4;
            }
            using (var pen = new Pen(Theme.Border)) g.DrawLine(pen, 0, Height - 1, Width, Height - 1);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int h = hit.FindIndex(r => r.Contains(e.Location));
            if (h != hover) { hover = h; Invalidate(); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e) { hover = -1; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            int h = hit.FindIndex(r => r.Contains(e.Location));
            if (h >= 0) tabs.SelectedIndex = h;
            base.OnMouseClick(e);
        }
    }

    /// <summary>带圆角边框的输入框（里面是普通 TextBox）。</summary>
    public class InputBox : Panel
    {
        public TextBox Box { get; }
        bool focused;

        public InputBox(TextBox box)
        {
            Box = box;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
            BackColor = Theme.Surface;
            Margin = box.Margin;
            box.Margin = new Padding(0);
            box.BorderStyle = BorderStyle.None;
            box.Dock = DockStyle.Fill;
            box.BackColor = Theme.Surface;
            Padding = new Padding(9, 7, 9, 5);
            Height = 32;
            Controls.Add(box);
            box.GotFocus += (s, e) => { focused = true; Invalidate(); };
            box.LostFocus += (s, e) => { focused = false; Invalidate(); };
            box.EnabledChanged += (s, e) => { box.BackColor = BackColor = box.Enabled ? Theme.Surface : Color.FromArgb(249, 250, 251); Invalidate(); };
            Cursor = Cursors.IBeam;
            Click += (s, e) => box.Focus();
        }

        public override Size GetPreferredSize(Size proposed) => new Size(Width, 32);

        protected override void OnLayout(LayoutEventArgs e)
        {
            int top = Math.Max(2, (Height - Box.PreferredHeight) / 2);
            if (Padding.Top != top) Padding = new Padding(9, top, 9, 0);
            base.OnLayout(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.BackOf(this));
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (var path = Theme.RoundRect(r, 6))
            {
                using (var br = new SolidBrush(BackColor)) g.FillPath(br, path);
                using (var pen = new Pen(focused ? Theme.Accent : Theme.BorderStrong, focused ? 1.6f : 1f)) g.DrawPath(pen, path);
            }
        }
    }

    public enum BannerKind { Info, Success, Warning }

    /// <summary>窗口顶部的提示条：一句话 + 几个按钮 + 关闭。</summary>
    public class Banner : Panel
    {
        readonly Label text = new Label { AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
        readonly FlowLayoutPanel actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Right, WrapContents = false, Padding = new Padding(0) };
        readonly Label close = new Label { Text = "✕", AutoSize = false, Width = 30, Dock = DockStyle.Right, TextAlign = ContentAlignment.MiddleCenter, Cursor = Cursors.Hand };
        BannerKind kind;
        public string Tag2 { get; private set; }   // 这条提示是什么事（同一件事不重复弹）

        public Banner()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
            Dock = DockStyle.Top;
            Visible = false;
            Padding = new Padding(16, 4, 10, 4);
            text.Padding = new Padding(22, 0, 8, 0);
            close.Click += (s, e) => HideBanner();
            Controls.Add(text);
            Controls.Add(actions);
            Controls.Add(close);
        }

        public string Message => Visible ? text.Text : "";

        public void ShowBanner(BannerKind kind, string tag, string message, params (string label, Action act)[] buttons)
        {
            this.kind = kind;
            Tag2 = tag;
            text.Text = message;
            text.Font = Theme.Body;
            actions.Controls.Clear();
            foreach (var (label, act) in buttons)
            {
                var b = new UiButton(actions.Controls.Count == 0 ? ButtonKind.Primary : ButtonKind.Secondary) { Text = label, MinimumSize = new Size(0, 30), Margin = new Padding(0, 0, 8, 0) };
                b.Click += (s, e) => act();
                actions.Controls.Add(b);
            }
            Color fore = kind == BannerKind.Success ? Color.FromArgb(20, 83, 45) : kind == BannerKind.Warning ? Color.FromArgb(120, 53, 15) : Color.FromArgb(30, 58, 138);
            text.ForeColor = fore;
            close.ForeColor = fore;
            using (var g = CreateGraphics())
            {
                int avail = Math.Max(200, (Parent?.ClientSize.Width ?? Width) - actions.GetPreferredSize(Size.Empty).Width - 90);
                int h = TextRenderer.MeasureText(g, message, Theme.Body, new Size(avail, 0), TextFormatFlags.WordBreak).Height;
                Height = Math.Max(54, h + 28);
            }
            Visible = true;
            Invalidate();
        }

        public void HideBanner() { Visible = false; Tag2 = null; }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Page);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color fill = kind == BannerKind.Success ? Color.FromArgb(240, 253, 244) : kind == BannerKind.Warning ? Color.FromArgb(255, 251, 235) : Theme.AccentSoft;
            Color border = kind == BannerKind.Success ? Color.FromArgb(187, 247, 208) : kind == BannerKind.Warning ? Color.FromArgb(253, 230, 138) : Color.FromArgb(191, 219, 254);
            Color dot = kind == BannerKind.Success ? Theme.Success : kind == BannerKind.Warning ? Color.FromArgb(217, 119, 6) : Theme.Accent;
            var r = new RectangleF(12.5f, 6.5f, Width - 25f, Height - 9f);
            using (var path = Theme.RoundRect(r, 8))
            {
                using (var br = new SolidBrush(fill)) g.FillPath(br, path);
                using (var pen = new Pen(border)) g.DrawPath(pen, path);
            }
            using (var br = new SolidBrush(dot)) g.FillEllipse(br, 26, Height / 2f - 3, 8, 8);
            text.BackColor = fill;
            actions.BackColor = fill;
            close.BackColor = fill;
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            // 内容放在圆角框里面，按钮上下居中
            int inner = Height - 14;
            int bh = 0;
            foreach (Control c in actions.Controls) bh = Math.Max(bh, c.Height);
            int top = 9 + Math.Max(0, (inner - 4 - bh) / 2);
            if (actions.Padding.Top != top - 9) actions.Padding = new Padding(0, top - 9, 0, 0);
            if (Padding.Top != 9) Padding = new Padding(18, 9, 18, 5);
            base.OnLayout(e);
        }
    }
}
