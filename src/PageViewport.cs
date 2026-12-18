using System;
using System.Windows.Forms;

namespace CalradiaLink
{
    // 先按整页宽度测量，出现滚动条后再按剩余宽度计算换行高度。
    internal sealed class PageViewport : Panel
    {
        readonly Control content;
        readonly Func<int, int> measure;
        bool arranging;

        internal PageViewport(Control child, Func<int, int> requiredHeight)
        {
            Dock = DockStyle.Fill;
            Margin = Padding.Empty;
            DoubleBuffered = true;
            AutoScroll = true;
            content = child;
            measure = requiredHeight;
            content.Dock = DockStyle.Top;
            content.Margin = Padding.Empty;
            Controls.Add(child);
            VisibleChanged += (s, e) => { if (Visible) PerformLayout(); };
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            if (arranging) return;
            arranging = true;
            try
            {
                if (content != null && Visible && ClientSize.Width > 0)
                {
                    int bar = SystemInformation.VerticalScrollBarWidth;
                    int width = ClientSize.Width + (VerticalScroll.Visible ? bar : 0);
                    int height = measure(width);
                    if (height > ClientSize.Height)
                        height = measure(Math.Max(1, width - bar));
                    int wanted = Math.Max(ClientSize.Height, height);
                    if (content.Height != wanted) content.Height = wanted;
                }
                base.OnLayout(e);
            }
            finally { arranging = false; }
        }
    }
}
