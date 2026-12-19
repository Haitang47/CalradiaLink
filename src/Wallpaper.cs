using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using static CalradiaLink.UiMetrics;

namespace CalradiaLink
{
    // Only the local launcher reads these files. They are outside the game and pack directories.
    internal sealed class Wallpaper : IDisposable
    {
        public sealed class Options
        {
            public bool Enabled { get; set; } = true;
            public int Transparency { get; set; } = 82;
        }

        readonly string configPath;
        readonly Options options;
        readonly PageTabs pages;
        readonly Bitmap source;
        Bitmap frame;
        Icon portrait;
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern void SHChangeNotify(int change, uint flags, string path, IntPtr unused);

        public static void Attach(PageTabs pages, NavBar nav, Action<Icon> setIcon)
        {
            string dir = Path.Combine(AppPaths.DataDir, "appearance");
            string file = Path.Combine(dir, "background.jpg");
            if (!File.Exists(file)) return;
            Bitmap photo;
            try
            {
                // Detach from the source file so it can be replaced while the assistant is open.
                using (var image = Image.FromFile(file)) photo = new Bitmap(image);
            }
            catch (Exception ex)
            {
                Log.Error("背景图片无法读取，使用白色背景", ex);
                return;
            }
            var wallpaper = new Wallpaper(pages, photo, Path.Combine(dir, "settings.json"));
            pages.Wallpaper = wallpaper;
            pages.Disposed += (s,e) => wallpaper.Dispose();
            wallpaper.AddOptions(nav, setIcon);
            wallpaper.ApplyIcon(setIcon);
        }

        Wallpaper(PageTabs tabs, Bitmap image, string path)
        {
            pages = tabs;
            source = image;
            configPath = path;
            options = Json.Load<Options>(path) ?? new Options();
            options.Transparency = Math.Max(65, Math.Min(95, options.Transparency));
            foreach (TabPage page in pages.TabPages) Bind(page);
            pages.ClientSizeChanged += (s,e) => Refresh();
            pages.SelectedIndexChanged += (s,e) => pages.SelectedTab?.Invalidate(true);
        }

        void Bind(Control c)
        {
            if (c is InputBox || c is ComboFrame) return;
            if (c is Label || c is CheckBox) c.BackColor = Color.Transparent;
            if (c is Panel && !(c is Card))
            {
                Theme.DoubleBuffer(c);
                c.Paint += (s,e) => Draw(c, e.Graphics);
                if (c is PageViewport viewport) viewport.Scroll += (s,e) => viewport.Invalidate(true);
            }
            if (c is Panel) c.LocationChanged += (s,e) => { if (options.Enabled) c.Invalidate(true); };
            foreach (Control child in c.Controls) Bind(child);
        }

        public bool Enabled => options.Enabled;
        public event Action Switched;

        // Render the full-colour taskbar icon separately from the translucent background.
        void ApplyIcon(Action<Icon> setIcon)
        {
            string path = Path.Combine(Path.GetDirectoryName(configPath), "taskbar.ico");
            string temp = path + ".tmp";
            try
            {
                Theme.WriteIco(temp, options.Enabled ? source : null);
                byte[] bytes = File.ReadAllBytes(temp);
                if (options.Enabled && portrait == null)
                {
                    // .NET Framework can misread PNG data when resizing a stream-backed Icon.
                    using (var stream = new MemoryStream(bytes))
                    using (var ico = new Icon(stream, 64, 64))
                    using (var handleIcon = Icon.FromHandle(ico.Handle))
                        portrait = (Icon)handleIcon.Clone();
                }
                setIcon(options.Enabled ? portrait : Theme.AppIcon);
                if (!File.Exists(path)) File.Move(temp, path);
                else if (!File.ReadAllBytes(path).SequenceEqual(bytes)) File.Replace(temp, path, null);
                else { File.Delete(temp); return; }
                SHChangeNotify(0x2000, 0x0005, path, IntPtr.Zero); // SHCNE_UPDATEITEM, SHCNF_PATHW
            }
            catch (Exception ex) { Log.Error("任务栏图标更新失败", ex); }
        }

        void AddOptions(NavBar nav, Action<Icon> setIcon)
        {
            var panel = new Panel { BackColor = Theme.Rail, Height = Px(103), Location = ScaledPoint(10,482) };
            var toggle = new BackgroundSwitch { Name = "WallpaperEnabled", Text = "背景图片",
                AccessibleName = "背景图片", Checked = options.Enabled, Height = Px(36) };
            var slider = new TransparencySlider { Name = "WallpaperTransparency", AccessibleName = "背景透明度",
                Value = options.Transparency, Enabled = toggle.Checked, Height = Px(47) };
            void LayoutOptions()
            {
                int width = Math.Max(1, nav.ClientSize.Width - Px(20));
                panel.Width = width;
                int pad = width < Px(120) ? 0 : Px(14);
                toggle.SetBounds(pad, Px(8), Math.Max(1,width-2*pad), toggle.Height);
                slider.SetBounds(pad, Px(47), toggle.Width, slider.Height);
            }
            void Changed(object sender, EventArgs e)
            {
                options.Enabled = toggle.Checked;
                options.Transparency = slider.Value;
                if (sender == toggle)
                {
                    slider.Enabled = toggle.Checked;
                    ApplyIcon(setIcon);
                    Switched?.Invoke();
                }
                Refresh();
                try { Json.Save(configPath, options); }
                catch (Exception ex) { Log.Error("背景设置保存失败", ex); }
            }
            panel.Paint += (s,e) => { using (var p = new Pen(Theme.Border)) e.Graphics.DrawLine(p, Px(8), 0, panel.Width-Px(8), 0); };
            panel.Controls.AddRange(new Control[] { toggle, slider });
            nav.AppearancePanel = panel;
            nav.Controls.Add(panel);
            nav.ClientSizeChanged += (s,e) => LayoutOptions();
            LayoutOptions();
            toggle.CheckedChanged += Changed;
            slider.ValueChanged += Changed;
        }

        void Refresh()
        {
            frame?.Dispose();
            frame = null;
            pages.Invalidate(true);
        }

        // A single image for the visible page. Centre the portrait and fade its edges on wide windows.
        Bitmap Render(Size size)
        {
            var result = new Bitmap(size.Width, size.Height);
            using (var g = Graphics.FromImage(result))
            {
                g.Clear(Theme.Surface);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                double scale = Math.Max((double)size.Height / source.Height,
                    Math.Min(size.Width, size.Height * 1.22) / source.Width);
                int w = (int)Math.Ceiling(source.Width*scale), h = (int)Math.Ceiling(source.Height*scale);
                int x = (size.Width-w)/2, y = (int)((size.Height-h)*0.45);
                g.DrawImage(source, new Rectangle(x, y, w, h));
                if (x > 0)
                {
                    int fade = Math.Max(2, w/6);
                    Color clear = Color.FromArgb(0, Color.White);
                    using (var left = new LinearGradientBrush(new Point(x-1,0), new Point(x+fade,0), Color.White, clear))
                    using (var right = new LinearGradientBrush(new Point(x+w-fade,0), new Point(x+w+1,0), clear, Color.White))
                    {
                        g.FillRectangle(left, x, 0, fade, size.Height);
                        g.FillRectangle(right, x+w-fade, 0, fade, size.Height);
                    }
                }
                using (var veil = new SolidBrush(Color.FromArgb((int)Math.Round(2.55*options.Transparency), Color.White)))
                    g.FillRectangle(veil, 0, 0, size.Width, size.Height);
            }
            return result;
        }

        public static bool Draw(Control c, Graphics g, Rectangle? area = null)
        {
            int x = 0, y = 0;
            Control ancestor = c;
            while (ancestor != null && !(ancestor is PageTabs))
            {
                x += ancestor.Left;
                y += ancestor.Top;
                ancestor = ancestor.Parent;
            }
            var bg = (ancestor as PageTabs)?.Wallpaper;
            if (bg == null || !bg.options.Enabled) return false;
            var size = bg.pages.ClientSize;
            if (size.Width < 1 || size.Height < 1) return false;
            if (bg.frame == null) bg.frame = bg.Render(size);
            var rect = Rectangle.Intersect(area ?? c.ClientRectangle, new Rectangle(-x, -y, size.Width, size.Height));
            if (rect.Width > 0 && rect.Height > 0)
                g.DrawImage(bg.frame, rect, x+rect.X, y+rect.Y, rect.Width, rect.Height, GraphicsUnit.Pixel);
            return true;
        }

        public void Dispose()
        {
            portrait?.Dispose();
            source.Dispose();
            frame?.Dispose();
        }

        sealed class BackgroundSwitch : CheckBox
        {
            public BackgroundSwitch()
            {
                AutoSize = false;
                Cursor = Cursors.Hand;
                BackColor = Theme.Rail;
                UseVisualStyleBackColor = false;
                SetStyle(ControlStyles.Opaque | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer |
                    ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw, true);
            }
            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                // Owner-drawn ButtonBase may receive an uninitialised (black) buffer on focus changes.
                g.Clear(Theme.Rail);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                bool slim = Width < Px(125);
                int h = Px(19), w = Px(34), top = (Height-h)/2, left = Width-w-Px(1);
                TextRenderer.DrawText(g, slim ? "背景" : Text, slim ? Theme.Small : Theme.Body,
                    new Rectangle(0,0,Math.Max(1,left),Height), Theme.Text,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
                using (var path = Theme.RoundRect(new RectangleF(left,top,w,h), h/2f))
                using (var brush = new SolidBrush(Checked ? Theme.Success : Theme.Disabled))
                    g.FillPath(brush, path);
                int pad = Px(3);
                g.FillEllipse(Brushes.White, left+pad+(Checked ? w-h : 0), top+pad, h-2*pad, h-2*pad);
                if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, ClientRectangle);
            }
        }

        internal sealed class TransparencySlider : Control
        {
            const int Min = 65, Max = 95;
            int value = Min;
            int Edge => Px(8);
            int Span => Math.Max(1, Width-2*Edge);
            public event EventHandler ValueChanged;
            public int Value
            {
                get => value;
                set
                {
                    int next = Math.Max(Min, Math.Min(Max, value));
                    if (next == this.value) return;
                    this.value = next;
                    Invalidate();
                    ValueChanged?.Invoke(this, EventArgs.Empty);
                    if (IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.ValueChange, -1);
                }
            }

            public TransparencySlider()
            {
                SetStyle(ControlStyles.Opaque | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer |
                    ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
                AccessibleRole = AccessibleRole.Slider;
                TabStop = true;
                BackColor = Theme.Rail;
            }
            protected override AccessibleObject CreateAccessibilityInstance() => new SliderAccessible(this);
            sealed class SliderAccessible : ControlAccessibleObject
            {
                readonly TransparencySlider slider;
                public SliderAccessible(TransparencySlider control) : base(control) { slider = control; }
                public override string Value
                {
                    get => slider.Value + "%";
                    set { if (slider.Enabled && int.TryParse(value?.TrimEnd('%'), out int n)) slider.Value = n; }
                }
            }
            void Seek(int x) => Value = Min + (int)Math.Round((double)(x-Edge)*(Max-Min)/Span);
            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                if (e.Button != MouseButtons.Left || e.Y < Px(20)) { Capture = false; return; }
                Focus();
                Capture = true;
                Seek(e.X);
            }
            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                Cursor = e.Y >= Px(20) || Capture ? Cursors.Hand : Cursors.Default;
                if (Capture && e.Button == MouseButtons.Left) Seek(e.X);
            }
            protected override void OnMouseUp(MouseEventArgs e) { Capture = false; base.OnMouseUp(e); }
            protected override void OnMouseWheel(MouseEventArgs e) { if (Focused) Value += Math.Sign(e.Delta); else base.OnMouseWheel(e); }
            protected override bool IsInputKey(Keys key)
            {
                Keys k = key & Keys.KeyCode;
                return (k >= Keys.PageUp && k <= Keys.Down) || base.IsInputKey(key);
            }
            protected override void OnKeyDown(KeyEventArgs e)
            {
                switch (e.KeyCode)
                {
                    case Keys.Left: case Keys.Down: Value--; break;
                    case Keys.Right: case Keys.Up: Value++; break;
                    case Keys.Home: Value = Min; break;
                    case Keys.End: Value = Max; break;
                    case Keys.PageUp: Value += 5; break;
                    case Keys.PageDown: Value -= 5; break;
                    default: base.OnKeyDown(e); return;
                }
                e.Handled = true;
            }
            protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
            protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.Clear(Theme.Rail);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                var caption = new Rectangle(0,0,Width,Px(20));
                var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
                Color accent = Enabled ? Theme.Success : Theme.Disabled;
                TextRenderer.DrawText(g, "透明度", Theme.Small, caption, Enabled ? Theme.TextMuted : Theme.Disabled, flags);
                TextRenderer.DrawText(g, Value+"%", Theme.Small, caption, accent, flags | TextFormatFlags.Right);
                float x = Edge + Span * (Value-Min)/(float)(Max-Min), y = Px(33);
                using (var line = new Pen(Theme.BorderStrong, Px(3)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    g.DrawLine(line, Edge, y, Edge+Span, y);
                    line.Color = accent;
                    g.DrawLine(line, Edge, y, x, y);
                }
                int r = Px(7);
                g.FillEllipse(Brushes.White, x-r, y-r, r*2, r*2);
                using (var pen = new Pen(accent, Px(2))) g.DrawEllipse(pen,x-r+1,y-r+1,r*2-2,r*2-2);
                if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, ClientRectangle);
            }
        }
    }
}
