using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace TRL1v2Guard;

public static class TrayIconFactory
{
    public static Icon CreateStatusIcon(bool connected, bool lampOn)
    {
        const int size = 32;
        using var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        // 外圆深色底板，深浅任务栏下都有清晰对比度
        using (var bgBrush = new SolidBrush(Color.FromArgb(24, 28, 36)))
        using (var borderPen = new Pen(lampOn && connected ? Color.FromArgb(0, 239, 243) : Color.FromArgb(80, 90, 108), 1.6f))
        {
            g.FillEllipse(bgBrush, 1.5f, 1.5f, size - 3f, size - 3f);
            g.DrawEllipse(borderPen, 1.5f, 1.5f, size - 3f, size - 3f);
        }

        if (connected && lampOn)
        {
            // 暖金色光晕 + 屏幕挂灯发光条
            using var glow = new SolidBrush(Color.FromArgb(75, 255, 212, 92));
            g.FillPolygon(glow, new[]
            {
                new PointF(7, 13),
                new PointF(25, 13),
                new PointF(28, 25),
                new PointF(4, 25)
            });

            using var barBrush = new SolidBrush(Color.FromArgb(255, 216, 102));
            g.FillRectangle(barBrush, 6, 10, 20, 4);

            using var accent = new SolidBrush(Color.FromArgb(0, 239, 243));
            g.FillRectangle(accent, 11, 8, 10, 2.2f);
        }
        else
        {
            // 熄灭态灰色灯条
            using var barBrush = new SolidBrush(Color.FromArgb(128, 138, 156));
            g.FillRectangle(barBrush, 6, 11, 20, 4);
            g.FillRectangle(barBrush, 11, 9, 10, 2);

            if (!connected)
            {
                // 离线小红点
                using var red = new SolidBrush(Color.FromArgb(239, 83, 80));
                g.FillEllipse(red, 21, 20, 9, 9);
            }
        }

        IntPtr hIcon = bmp.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(hIcon);
            return (Icon)temp.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);
}

