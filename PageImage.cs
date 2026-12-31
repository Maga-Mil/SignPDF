using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;

namespace SignPdf;

/// <summary>Кладе растр сторінки в PDF найвигіднішим способом: без втрат (текст) або JPEG (скани, фото).</summary>
static class PageImage
{
    public static bool Load(IntPtr obj, Bitmap bmp)
    {
        int width = bmp.Width, height = bmp.Height;     // виклик GDI+, у циклі по пікселях задорогий
        byte[] px = Pixels.Read(bmp, PixelFormat.Format32bppRgb);
        bool gray = true;
        for (int i = 0; i < px.Length && gray; i += 4)
            gray = Math.Abs(px[i] - px[i + 1]) < GrayTolerance && Math.Abs(px[i + 1] - px[i + 2]) < GrayTolerance;

        // Дані без втрат: 1 байт на піксель для сірих сторінок, 3 — для кольорових.
        int bpp = gray ? 1 : 3, stride = (width * bpp + 3) / 4 * 4;
        var raw = new byte[stride * height];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int src = (y * width + x) * 4, dst = y * stride + x * bpp;
                if (gray) raw[dst] = px[src + 1];
                else
                {
                    raw[dst] = px[src];
                    raw[dst + 1] = px[src + 1];
                    raw[dst + 2] = px[src + 2];
                }
            }

        byte[] jpeg = Jpeg(bmp, JpegQuality);
        if (Deflated(raw) > jpeg.Length * JpegAdvantage) return LoadJpeg(obj, jpeg);

        GCHandle pin = GCHandle.Alloc(raw, GCHandleType.Pinned);
        try
        {
            return SetBitmap(obj, bmp.Width, bmp.Height, gray ? Native.BitmapFormat.Gray : Native.BitmapFormat.Bgr, pin.AddrOfPinnedObject(), stride);
        }
        finally { pin.Free(); }
    }

    /// <summary>Передає пікселі в об'єкт-зображення. PDFium копіює їх, тому пам'ять потрібна лише на час виклику.</summary>
    public static bool SetBitmap(IntPtr obj, int width, int height, Native.BitmapFormat format, IntPtr scan0, int stride)
    {
        IntPtr bitmap = Native.FPDFBitmap_CreateEx(width, height, format, scan0, stride);
        int ok = Native.FPDFImageObj_SetBitmap(IntPtr.Zero, 0, obj, bitmap);
        Native.FPDFBitmap_Destroy(bitmap);
        return ok != 0;
    }

    private const int GrayTolerance = 6;            // менша різниця каналів — піксель вважаємо сірим
    private const int JpegQuality = 88;
    private const double JpegAdvantage = 1.3;       // JPEG беремо, лише якщо він помітно менший

    private static bool LoadJpeg(IntPtr obj, byte[] jpeg)
    {
        var access = new Native.FileAccess
        {
            Length = (uint)jpeg.Length,
            Read = (param, position, buffer, size) =>
            {
                if ((long)position + size > jpeg.Length) return 0;
                Marshal.Copy(jpeg, (int)position, buffer, (int)size);
                return 1;
            }
        };
        int ok = Native.FPDFImageObj_LoadJpegFileInline(IntPtr.Zero, 0, obj, ref access);
        GC.KeepAlive(access.Read);
        return ok != 0;
    }

    private static byte[] Jpeg(Bitmap bmp, long quality)
    {
        ImageCodecInfo codec = Array.Find(ImageCodecInfo.GetImageEncoders(), encoder => encoder.FormatID == ImageFormat.Jpeg.Guid)!;     // є в кожній Windows
        using var parameters = new EncoderParameters(1);
        using var ms = new MemoryStream();
        parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
        bmp.Save(ms, codec, parameters);
        return ms.ToArray();
    }

    private static long Deflated(byte[] data)
    {
        using var ms = new MemoryStream();
        using (var deflate = new DeflateStream(ms, CompressionLevel.Optimal, true)) deflate.Write(data, 0, data.Length);
        return ms.Length;
    }
}
