using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace SignPdf.Tests;

static class TestSignature
{
    /// <summary>Вигаданий підпис 400×160: рамка на весь розмір і крива на прозорому тлі.</summary>
    public static Signature Create(string name = "test")
    {
        var image = new Bitmap(400, 160, PixelFormat.Format32bppArgb);
        using var graphics = Graphics.FromImage(image);
        using var pen = new Pen(Color.Navy, 9);
        graphics.DrawRectangle(pen, 5, 5, 389, 149);
        graphics.DrawBezier(pen, 10, 140, 120, -60, 220, 240, 390, 20);
        return new Signature { Path = $"{name}.png", Image = image, WidthMm = 40 };
    }

    public static Stamp Stamp(int page = 0, float x = 100, float y = 120, float angle = 0) =>
        new() { Page = page, Signature = Create(), Rect = new RectangleF(x, y, 113, 45.2f), Angle = angle };

    /// <summary>Файл із «фотографією» підпису: синій еліпс на білому, непрозорому тлі.</summary>
    public static string OpaqueFile(string name, bool blank = false)
    {
        string path = Path.Combine(TestSetup.Folder, $"{name}.png");
        using var image = new Bitmap(300, 150, PixelFormat.Format24bppRgb);
        using (var graphics = Graphics.FromImage(image))
        using (var pen = new Pen(Color.FromArgb(30, 60, 190), 8))
        {
            graphics.Clear(Color.White);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            if (!blank) graphics.DrawEllipse(pen, 50, 30, 150, 70);
        }
        image.Save(path, ImageFormat.Png);
        return path;
    }
}
