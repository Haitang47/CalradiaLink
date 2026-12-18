using System;
using System.Drawing;
using System.Windows.Forms;

namespace CalradiaLink
{
    // app.manifest 使用系统 DPI。窗口和自绘控件都从同一组 96 DPI 设计尺寸换算一次。
    internal static class UiMetrics
    {
        static int SystemDpi()
        {
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) return (int)Math.Round(g.DpiX);
        }

        internal static readonly int DesktopDpi = SystemDpi();
        internal static int Dpi { get; private set; } = DesktopDpi;

        // 仅供测试程序在首次创建控件之前调用。每个比例在独立进程中检查。
        internal static void SetTestDpi(int dpi)
        {
            if (dpi < 96 || dpi > 480) throw new ArgumentOutOfRangeException(nameof(dpi));
            Dpi = dpi;
        }

        internal static int Px(int n) => (int)Math.Round(n * Dpi / 96.0, MidpointRounding.AwayFromZero);
        internal static Size ScaledSize(int w, int h) => new Size(Px(w), Px(h));
        internal static Point ScaledPoint(int x, int y) => new Point(Px(x), Px(y));
        internal static Padding Gap(int n) => new Padding(Px(n));
        internal static Padding Gap(int l, int t, int r, int b) => new Padding(Px(l), Px(t), Px(r), Px(b));
        internal static Font UiType(string family, float points, FontStyle style = FontStyle.Regular) =>
            new Font(family, points * Dpi / 72f, style, GraphicsUnit.Pixel);

        internal static Size FitWindow(int w, int h)
        {
            var work = Screen.FromPoint(Cursor.Position).WorkingArea;
            return new Size(Math.Min(Px(w), work.Width), Math.Min(Px(h), work.Height));
        }
    }
}
