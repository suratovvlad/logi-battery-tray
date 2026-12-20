using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace LogiBatteryWinUI;

internal static class TrayGlyph
{
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr handle);

    internal static Icon Create(BatteryDevice mouse, BatteryDevice keyboard)
    {
        bool light = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
            "SystemUsesLightTheme", 0) is int theme && theme == 1;
        Color ink = light ? Color.FromArgb(29, 29, 29) : Color.FromArgb(245, 245, 245);
        using var image = new Bitmap(32, 32);
        using Graphics canvas = Graphics.FromImage(image);
        canvas.SmoothingMode = SmoothingMode.AntiAlias;
        for (int row = 0; row < 2; row++)
        {
            BatteryDevice device = row == 0 ? mouse : keyboard;
            Color signal = device?.Reading?.IsLow == true
                ? (light ? Color.Firebrick : Color.Salmon) : ink;
            using var outline = new Pen(signal, 2);
            using var terminal = new SolidBrush(signal);
            float y = row == 0 ? 3.5f : 19;
            using GraphicsPath body = Round(new RectangleF(2.5f, y, 24.5f, 9.5f), 3);
            canvas.DrawPath(outline, body);
            using GraphicsPath tip = Round(new RectangleF(28, y + 2.5f, 2.5f, 4.5f), 1.5f);
            canvas.FillPath(terminal, tip);

            if (device?.Reading?.IconFill is int percent)
            {
                Color fill = device.IsLastKnown ? Color.FromArgb(136, signal) : signal;
                float width = 19.5f * percent / 100;
                if (width > 0)
                {
                    using GraphicsPath charge = Round(new RectangleF(5, y + 2.5f, width, 4.5f), Math.Min(1.7f, width));
                    using var brush = new SolidBrush(fill);
                    canvas.FillPath(brush, charge);
                }
            }
            else
            {
                canvas.DrawLine(outline, 12, y + 4.75f, 17, y + 4.75f);
            }
        }

        IntPtr handle = image.GetHicon();
        try
        {
            using Icon borrowed = Icon.FromHandle(handle);
            return (Icon)borrowed.Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    private static GraphicsPath Round(RectangleF rect, float diameter)
    {
        var path = new GraphicsPath();
        path.AddArc(rect.Left, rect.Top, diameter, diameter, 180, 90);
        path.AddArc(rect.Right - diameter, rect.Top, diameter, diameter, 270, 90);
        path.AddArc(rect.Right - diameter, rect.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(rect.Left, rect.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }
}
