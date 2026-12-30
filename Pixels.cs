using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace SignPdf;

/// <summary>Одиниці виміру: пункти PDF, міліметри, пікселі екрана.</summary>
static class Units
{
    public const int PointsPerInch = 72;
    public const int ScreenDpi = 96;          // масштаб Windows 100 %
    public const float MmPerInch = 25.4f;
    public const float PointsPerMm = PointsPerInch / MmPerInch;
}

/// <summary>Пікселі зображення як масив: 4 байти B,G,R,A (або x) на піксель, без вирівнювання рядків.</summary>
static class Pixels
{
    public static byte[] Read(Bitmap bmp, PixelFormat format = PixelFormat.Format32bppArgb)
    {
        BitmapData data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, format);
        var px = new byte[bmp.Width * 4 * bmp.Height];
        Marshal.Copy(data.Scan0, px, 0, px.Length);
        bmp.UnlockBits(data);
        return px;
    }

    public static void Write(Bitmap bmp, byte[] px)
    {
        BitmapData data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        Marshal.Copy(px, 0, data.Scan0, px.Length);
        bmp.UnlockBits(data);
    }
}
