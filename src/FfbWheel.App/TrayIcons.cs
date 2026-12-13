using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace FfbWheel.App;

/// <summary>Draws a small steering wheel icon in the status color.</summary>
internal static class TrayIcons
{
    public static Icon Create(Color color)
    {
        using var bitmap = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using var pen = new Pen(color, 4);
            g.DrawEllipse(pen, 3, 3, 26, 26);
            g.DrawLine(pen, 4, 16, 28, 16);
            g.DrawLine(pen, 16, 16, 16, 28);
            using var hub = new SolidBrush(color);
            g.FillEllipse(hub, 11, 11, 10, 10);
        }

        var handle = bitmap.GetHicon();
        try
        {
            return (Icon)Icon.FromHandle(handle).Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr handle);
}
