using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using static CalradiaLink.UiMetrics;

namespace CalradiaLink
{
    /// <summary>白色主题：颜色、字体和几个自己画的控件（圆角按钮、卡片、导航栏、提示条）。</summary>
    public static class Theme
    {
        static Theme() { }
        public static readonly Color Rail = Color.FromArgb(249, 249, 249);
        public static readonly Color Page = Color.FromArgb(255, 255, 255);
        public static readonly Color Surface = Color.White;
        public static readonly Color Border = Color.FromArgb(230, 230, 230);
        public static readonly Color BorderStrong = Color.FromArgb(208, 208, 208);
        public static readonly Color Text = Color.FromArgb(27, 27, 27);
        public static readonly Color TextMuted = Color.FromArgb(103, 103, 103);
        public static readonly Color Accent = Color.FromArgb(30, 30, 30);
        public static readonly Color AccentHover = Color.FromArgb(55, 55, 55);
        public static readonly Color AccentPressed = Color.FromArgb(3, 3, 3);
        public static readonly Color AccentSoft = Color.FromArgb(242, 245, 244);
        public static readonly Color Hover = Color.FromArgb(245, 245, 245);
        public static readonly Color Pressed = Color.FromArgb(230, 230, 230);
        public static readonly Color Success = Color.FromArgb(11, 126, 94);
        public static readonly Color Warning = Color.FromArgb(169, 98, 23);
        public static readonly Color Danger = Color.FromArgb(185, 57, 44);
        public static readonly Color Disabled = Color.FromArgb(151, 151, 151);

        public const string FontName = "Microsoft YaHei UI";
        public static readonly Font Body = UiType(FontName, 9.75F);
        public static readonly Font Bold = UiType(FontName, 9.75F, FontStyle.Bold);
        public static readonly Font Small = UiType(FontName, 8.25F);
        public static readonly Font CardTitle = UiType(FontName, 10.5F, FontStyle.Bold);
        public static readonly Font Big = UiType(FontName, 11F, FontStyle.Bold);
        public static readonly Font Title = UiType(FontName, 16F, FontStyle.Bold);
        public static readonly Font Nav = UiType(FontName, 10F);
        public static readonly Font NavActive = UiType(FontName, 10.5F, FontStyle.Bold);
        public static readonly Font Mono = UiType("Consolas", 9F);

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
        public static void StyleList(ListView lv, int rowHeight = 32, bool fillLast = true)
        {
            foreach (ColumnHeader column in lv.Columns)
                column.Width = Math.Max(Px(column.Width), TextRenderer.MeasureText(column.Text, Bold).Width + Px(12));
            lv.BorderStyle = BorderStyle.None;
            lv.BackColor = Surface;
            lv.ForeColor = Text;
            lv.GridLines = false;
            lv.OwnerDraw = true;
            // 用一个空图片列表把行撑高
            lv.SmallImageList = new ImageList { ImageSize = new Size(1, Math.Max(Px(rowHeight), Body.Height + Px(6))) };
            lv.DrawColumnHeader += (s, e) =>
            {
                using (var bg = new SolidBrush(Rail)) e.Graphics.FillRectangle(bg, e.Bounds);
                using (var pen = new Pen(Border)) e.Graphics.DrawLine(pen, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
                var r = new Rectangle(e.Bounds.X + Px(6), e.Bounds.Y, e.Bounds.Width - Px(8), e.Bounds.Height);
                TextRenderer.DrawText(e.Graphics, e.Header.Text, Bold, r, TextMuted, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
            };
            lv.DrawItem += (s, e) => e.DrawDefault = true;
            lv.DrawSubItem += (s, e) => e.DrawDefault = true;
            DoubleBuffer(lv);
            if (!fillLast) return;
            // 最后一列占满剩下的宽度（不然右边会露出系统画的表头）
            int lastMin = lv.Columns.Count == 0 ? 0 : lv.Columns[lv.Columns.Count-1].Width;
            void Fill()
            {
                if (lv.Columns.Count == 0) return;
                var last = lv.Columns[lv.Columns.Count - 1];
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
                    using (var br = new SolidBrush(Accent))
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
        public static void WriteIco(string path, Image portrait = null)
        {
            var sizes = new[] { 16, 24, 32, 48, 64, 128, 256 };
            var pngs = sizes.Select(sz =>
            {
                using (var b = portrait == null ? DrawLogo(sz) : new Bitmap(sz, sz))
                using (var ms = new MemoryStream())
                {
                    if (portrait != null)
                    {
                        using (var g = Graphics.FromImage(b))
                        {
                            g.Clear(Color.White);
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            int side = Math.Min(portrait.Width, portrait.Height);
                            g.DrawImage(portrait, new Rectangle(0,0,sz,sz),
                                (portrait.Width-side)/2, (portrait.Height-side)/2, side, side, GraphicsUnit.Pixel);
                        }
                    }
                    b.Save(ms, ImageFormat.Png);
                    return ms.ToArray();
                }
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
        public string Glyph;
        public Func<bool> Active;
        public Func<string> Badge;
        public override Size GetPreferredSize(Size proposed)
        {
            var size = base.GetPreferredSize(proposed);
            if (Glyph != null) size.Width += Px(25);
            return size;
        }

        public UiButton(ButtonKind kind = ButtonKind.Secondary)
        {
            this.kind = kind;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Padding = Gap(10, 4, 10, 4);
            Margin = Gap(0, 3, 8, 3);
            MinimumSize = ScaledSize(0, 32);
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
            if (!Wallpaper.Draw(this, g)) g.Clear(Theme.BackOf(this));
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (Glyph != null)
            {
                bool current = Active?.Invoke() == true;
                Color ink = Enabled ? Theme.Text : Theme.Disabled;
                if (current || hover || down || Focused && ShowFocusCues)
                    using (var path = Theme.RoundRect(new RectangleF(1, 1, Width - 2, Height - 2), Height * .26f))
                    using (var br = new SolidBrush(current || down ? Color.FromArgb(232,232,232) : Color.FromArgb(239,239,239)))
                        g.FillPath(br, path);
                if (Width < Px(130))
                {
                    var face = current ? Theme.NavActive : Font;
                    if (TextRenderer.MeasureText(Text, face).Width > Width - Px(4)) face = Theme.Small;
                    TextRenderer.DrawText(g, Text, face, ClientRectangle, ink, TextFormatFlags.HorizontalCenter |
                        TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
                    if (!string.IsNullOrEmpty(Badge?.Invoke()))
                        using (var dot = new SolidBrush(Theme.Success))
                            g.FillEllipse(dot, Width-Px(10), Px(5), Px(5), Px(5));
                    return;
                }
                float d = Dpi / 96f;
                using (var icon = UiType("Segoe MDL2 Assets", 12f))
                    TextRenderer.DrawText(g, Glyph, icon, new Rectangle(0,0,(int)(44*d),Height), ink,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                var extra = Badge?.Invoke();
                int start = (int)(43*d);
                TextRenderer.DrawText(g, Text, current ? Theme.NavActive : Font,
                    new Rectangle(start,0,Width-start-(int)((extra == null ? 2 : 54)*d),Height),ink,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
                if (!string.IsNullOrEmpty(extra))
                    TextRenderer.DrawText(g, extra, Theme.Small, new Rectangle(0,0,Width-(int)(11*d),Height),Theme.Success,
                        TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
                return;
            }
            Color fill, border, fore;
            switch (kind)
            {
                case ButtonKind.Primary:
                    fill = !Enabled ? Theme.Disabled : down ? Theme.AccentPressed : hover ? Theme.AccentHover : Theme.Accent;
                    border = fill; fore = Color.White; break;
                case ButtonKind.Danger:
                    fill = !Enabled ? Theme.Surface : down ? Color.FromArgb(254, 226, 226) : hover ? Color.FromArgb(254, 242, 242) : Theme.Surface;
                    border = Enabled ? Color.FromArgb(252, 165, 165) : Theme.Border; fore = Enabled ? Theme.Danger : Theme.Disabled; break;
                case ButtonKind.Ghost:
                    fill = !Enabled ? Theme.BackOf(this) : down ? Theme.Pressed : hover ? Theme.Hover : Theme.BackOf(this);
                    border = fill; fore = Enabled ? Theme.Accent : Theme.Disabled; break;
                default:
                    fill = !Enabled ? Theme.Rail : down ? Theme.Pressed : hover ? Theme.Hover : Theme.Surface;
                    border = Enabled && (hover || Focused && ShowFocusCues) ? Theme.BorderStrong : Theme.Border;
                    fore = Enabled ? Theme.Text : Theme.Disabled; break;
            }
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (var path = Theme.RoundRect(r, Height / 2f))
            {
                using (var br = new SolidBrush(fill)) g.FillPath(br, path);
                using (var pen = new Pen(border)) g.DrawPath(pen, path);
            }
            TextRenderer.DrawText(g, Text, Font, ClientRectangle, fore,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        }
    }

    /// <summary>分段切换按钮（一组里只能选一个），选中时深色底白字。</summary>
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
            Padding = Gap(14, 4, 14, 4);
            Margin = Gap(0, 3, 6, 3);
            MinimumSize = ScaledSize(0, 32);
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
            if (!Wallpaper.Draw(this, g)) g.Clear(Theme.BackOf(this));
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color fill, border, fore;
            if (Checked)
            {
                fill = Theme.Accent; border = fill; fore = Color.White;
            }
            else
            {
                fill = Enabled && hover ? Theme.Hover : Theme.Surface;
                border = Enabled && hover ? Theme.BorderStrong : Theme.Border;
                fore = Enabled ? Theme.Text : Theme.Disabled;
            }
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (var path = Theme.RoundRect(r, Height / 2f))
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
        const int Radius = 16;

        public Card(string title, Control content)
        {
            Title = title;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
            BackColor = Theme.Surface;
            Margin = Gap(0, 0, 0, 12);
            int top = string.IsNullOrEmpty(title) ? 15 : 45;
            Padding = Gap(18, top, 18, 15);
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
            bool photo = Wallpaper.Draw(this, g);
            if (!photo) g.Clear(Theme.BackOf(this));
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (var path = Theme.RoundRect(r, Px(Radius)))
            {
                if (!photo) using (var br = new SolidBrush(Theme.Surface)) g.FillPath(br, path);
                using (var pen = new Pen(photo ? Color.FromArgb(29, Color.Black) : Theme.Border)) g.DrawPath(pen, path);
            }
            if (!string.IsNullOrEmpty(Title))
                TextRenderer.DrawText(g, Title, Theme.CardTitle, new Point(Padding.Left - 2, Padding.Bottom - 2), Theme.Text, TextFormatFlags.NoPrefix);
        }
    }

    /// <summary>不显示标签头的 TabControl：切页交给上面的 NavBar。</summary>
    public class PageTabs : TabControl
    {
        internal Wallpaper Wallpaper { get; set; }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x1328 && !DesignMode) { m.Result = (IntPtr)1; return; } // TCM_ADJUSTRECT：内容占满，不留标签头
            base.WndProc(ref m);
        }
    }

    /// <summary>侧边栏。每个入口都是可聚焦的原生按钮，选中项跟随当前页和快捷键。</summary>
    public class NavBar : Panel
    {
        public Func<int, string> Badge;
        public static readonly string[] Titles = { "联机房间", "整合包", "启动游戏", "运行日志" };

        readonly PictureBox logo;
        readonly Label title, version, label;
        internal Panel AppearancePanel { get; set; }
        bool shortRail;
        public void Compact(bool compact, bool shortHeight)
        {
            int w = Px(compact ? 106 : 204);
            if (Width == w && shortRail == shortHeight) return;
            SuspendLayout();
            shortRail = shortHeight;
            Width = w;
            title.Visible = version.Visible = !compact;
            logo.Left = compact ? (w - logo.Width) / 2 : Px(17);
            label.Left = compact ? (w - label.PreferredWidth) / 2 : Px(24);
            label.Top = Px(shortRail ? 238 : 308);
            int i = 0;
            foreach (UiButton item in Controls.OfType<UiButton>())
            {
                int side = Px(compact ? 6 : 12);
                int y = shortRail ? (i < 4 ? 74+i*38 : 261+(i-4)*38)
                                  : (i < 4 ? 94+i*46 : 336+(i-4)*46);
                item.SetBounds(side, Px(y), w-2*side, Px(shortRail ? 35 : 41));
                i++;
            }
            if (AppearancePanel != null) AppearancePanel.Top = Px(shortRail ? 378 : 482);
            ResumeLayout();
            Invalidate();
        }

        public NavBar(TabControl pages, Button download, Button folder, Button update)
        {
            Dock = DockStyle.Left;
            Width = Px(204);
            BackColor = Theme.Rail;
            Padding = Gap(12, 0, 12, 14);
            DoubleBuffered = true;
            logo = new PictureBox { Image = Theme.DrawLogo(Px(36)), Location = ScaledPoint(17, 23), Size = ScaledSize(36, 36), SizeMode = PictureBoxSizeMode.Zoom };
            title = new Label { AutoSize = true, Location = ScaledPoint(57, 21), Text = "卡拉迪亚", Font = Theme.Big };
            version = new Label { AutoSize = true, Location = ScaledPoint(58, 43), Text = "联机助手  v" + AppInfo.Version, Font = Theme.Small, ForeColor = Theme.TextMuted };
            Controls.AddRange(new Control[] { logo, title, version });
            string[] icons = { "\uE716", "\uE7B8", "\uE768", "\uE9F9" };
            void Row(Button b, string icon, int y)
            {
                var item = (UiButton)b;
                item.AutoSize = false;
                item.Glyph = icon;
                item.Font = Theme.Nav;
                item.SetBounds(Px(12), Px(y), Width-Px(24), Px(41));
                item.Anchor = AnchorStyles.Left | AnchorStyles.Top;
                Controls.Add(item);
            }
            for (int index = 0; index < pages.TabCount; index++)
            {
                int i = index;
                var item = new UiButton(ButtonKind.Ghost) { Text = Titles[i], Active = () => pages.SelectedIndex == i, Badge = () => Badge?.Invoke(i) };
                item.Click += (sender,e) => pages.SelectedIndex = i;
                Row(item, icons[i], 94 + i * 46);
                pages.SelectedIndexChanged += (sender,e) => item.Invalidate();
            }
            label = new Label { ForeColor = Theme.TextMuted, Text = "工具", AutoSize = true, Location = ScaledPoint(24, 308), Font = Theme.Small };
            Controls.Add(label);
            Row(download, "\uE896", 336);
            Row(folder, "\uE8B7", 382);
            Row(update, "\uE72C", 428);
            Invalidated += (o,e) => { foreach (Control child in Controls) if (child is UiButton) child.Invalidate(); };
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (var p = new Pen(Theme.Border))
            {
                e.Graphics.DrawLine(p, Width-1,0,Width-1,Height);
                int y = Px(shortRail ? 230 : 288);
                e.Graphics.DrawLine(p,Padding.Left+Px(8),y,Width-Padding.Right-Px(8),y);
            }
        }
    }

    /// <summary>保留原生下拉框的键盘、输入和列表行为，把焦点边框与文本框统一。</summary>
    public sealed class ComboFrame : Panel
    {
        readonly ComboBox box;
        public ComboFrame(ComboBox input)
        {
            box = input;
            Margin = box.Margin;
            Anchor = AnchorStyles.Left | AnchorStyles.Right;
            Height = Px(36);
            DoubleBuffered = true;
            ResizeRedraw = true;
            BackColor = Theme.Surface;
            box.Anchor = AnchorStyles.Left | AnchorStyles.Top;
            box.FlatStyle = FlatStyle.Flat;
            box.BackColor = Theme.Surface;
            Controls.Add(box);
            box.GotFocus += (s,e) => Invalidate();
            box.LostFocus += (s,e) => Invalidate();
            Click += (s,e) => { if (box.Enabled) { box.Focus(); box.DroppedDown = true; } };
        }
        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (box != null) box.SetBounds(Px(8), (Height - box.PreferredHeight)/2, Math.Max(1, Width-Px(16)), box.PreferredHeight);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Theme.RoundRect(new RectangleF(.5f,.5f,Width-1.5f,Height-1.5f),Px(10)))
            using (var pen = new Pen(box.Focused ? Theme.Accent : Theme.BorderStrong, box.Focused ? 1.6f : 1f))
                g.DrawPath(pen, path);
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
            Padding = Gap(9, 7, 9, 5);
            Height = Px(36);
            Controls.Add(box);
            box.GotFocus += (s, e) => { focused = true; Invalidate(); };
            box.LostFocus += (s, e) => { focused = false; Invalidate(); };
            box.EnabledChanged += (s, e) => { box.BackColor = BackColor = box.Enabled ? Theme.Surface : Theme.Rail; Invalidate(); };
            Cursor = Cursors.IBeam;
            Click += (s, e) => box.Focus();
        }

        public override Size GetPreferredSize(Size proposed) => new Size(Width, Height);

        protected override void OnLayout(LayoutEventArgs e)
        {
            int top = Math.Max(2, (Height - Box.PreferredHeight) / 2);
            if (Padding.Top != top) Padding = new Padding(Px(9), top, Px(9), 0);
            base.OnLayout(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            if (!Wallpaper.Draw(this, g)) g.Clear(Theme.BackOf(this));
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (var path = Theme.RoundRect(r, Px(10)))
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
        readonly Label text = new Label { AutoSize = false, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
        readonly FlowLayoutPanel actions = new FlowLayoutPanel { AutoSize = false, WrapContents = false, Padding = new Padding(0) };
        readonly Label close = new Label { Text = "✕", AutoSize = false, Width = Px(30), TextAlign = ContentAlignment.MiddleCenter, Cursor = Cursors.Hand };
        BannerKind kind;
        public string Tag2 { get; private set; }   // 这条提示是什么事（同一件事不重复弹）

        public Banner()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
            Dock = DockStyle.Top;
            Visible = false;
            Margin = Padding.Empty;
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
            while (actions.Controls.Count > 0) actions.Controls[0].Dispose();
            foreach (var (label, act) in buttons)
            {
                var b = new UiButton(actions.Controls.Count == 0 ? ButtonKind.Primary : ButtonKind.Secondary) { Text = label, MinimumSize = ScaledSize(0, 30), Margin = Gap(0, 0, 8, 0) };
                b.Click += (s, e) => act();
                actions.Controls.Add(b);
            }
            Color fore = kind == BannerKind.Success ? Color.FromArgb(20, 83, 45) : kind == BannerKind.Warning ? Color.FromArgb(120, 53, 15) : Theme.Text;
            text.ForeColor = fore;
            close.ForeColor = fore;
            Visible = true;
            PerformLayout();
            Invalidate();
        }

        public void HideBanner() { Visible = false; Tag2 = null; }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Page);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color fill = kind == BannerKind.Success ? Color.FromArgb(242, 250, 246) : kind == BannerKind.Warning ? Color.FromArgb(255, 251, 235) : Theme.AccentSoft;
            Color border = kind == BannerKind.Success ? Color.FromArgb(217, 236, 225) : kind == BannerKind.Warning ? Color.FromArgb(253, 230, 138) : Theme.Border;
            Color dot = kind == BannerKind.Success ? Theme.Success : kind == BannerKind.Warning ? Color.FromArgb(217, 119, 6) : Theme.Accent;
            var r = new RectangleF(Px(12)+.5f, Px(4)+.5f, Width - Px(24)-1, Height - Px(8)-1);
            using (var path = Theme.RoundRect(r, Px(8)))
            {
                using (var br = new SolidBrush(fill)) g.FillPath(br, path);
                using (var pen = new Pen(border)) g.DrawPath(pen, path);
            }
            using (var br = new SolidBrush(dot)) g.FillEllipse(br, Px(25), text.Top + (text.Height-Px(7))/2, Px(7), Px(7));
            text.BackColor = fill;
            actions.BackColor = fill;
            close.BackColor = fill;
        }

        bool measuring;
        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (measuring || text == null || actions == null || close == null || Width < Px(100)) return;
            measuring = true;
            try
            {
                Size buttons = actions.Controls.Count == 0 ? Size.Empty : actions.GetPreferredSize(Size.Empty);
                int left = Px(39), right = Width - Px(52);
                bool stack = buttons.Width > 0 && right - left - buttons.Width < Px(255);
                int textWidth = Math.Max(1, right-left-(stack ? 0 : buttons.Width));
                int lines = TextRenderer.MeasureText(text.Text, Theme.Body, new Size(textWidth,0),
                    TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
                int row = Math.Max(Math.Min(lines+Px(3), Px(84)), stack ? Px(24) : Math.Max(Px(32), buttons.Height));
                Height = Px(24) + row + (stack ? buttons.Height+Px(6) : 0);
                text.SetBounds(left, Px(12), textWidth, row);
                close.SetBounds(right, Px(12), Px(30), row);
                actions.SetBounds(stack ? left : right-buttons.Width,
                    stack ? text.Bottom+Px(6) : Px(12)+(row-buttons.Height)/2, buttons.Width, buttons.Height);
            }
            finally { measuring = false; }
        }
    }
}
