using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace SignPdf;

/// <summary>Мінімальний набір P/Invoke до pdfium.dll (x64).</summary>
static class Native
{
    /// <summary>FPDFBitmap_*</summary>
    public enum BitmapFormat { Gray = 1, Bgr = 2, Bgrx = 3, Bgra = 4 }

    /// <summary>FPDF_ANNOT_*</summary>
    public enum AnnotationType { Link = 2, Stamp = 13, Widget = 20 }

    /// <summary>FPDF_ANNOT_FLAG_*</summary>
    [Flags]
    public enum AnnotationFlags { Print = 4 }

    /// <summary>Прапорці FPDF_RenderPageBitmap: Annotations — FPDF_ANNOT.</summary>
    [Flags]
    public enum RenderFlags { Annotations = 1 }

    /// <summary>FLAT_*</summary>
    public enum FlattenMode { NormalDisplay = 0 }

    /// <summary>FPDF_ERR_*</summary>
    public enum Error : uint { Password = 4 }

    [StructLayout(LayoutKind.Sequential)]
    public struct FsSizeF { public float Width, Height; }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate int WriteBlock(IntPtr self, IntPtr data, uint size);

    [StructLayout(LayoutKind.Sequential)]
    public struct FileWrite { public int Version; public WriteBlock Write; }

    [StructLayout(LayoutKind.Sequential)]
    public struct FsRectF { public float Left, Top, Right, Bottom; }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate int GetBlock(IntPtr param, uint position, IntPtr buffer, uint size);

    [StructLayout(LayoutKind.Sequential)]
    public struct FileAccess { public uint Length; public GetBlock Read; public IntPtr Param; }

    [DllImport(Dll)] public static extern void FPDF_InitLibrary();
    [DllImport(Dll)] public static extern Error FPDF_GetLastError();
    [DllImport(Dll)] public static extern IntPtr FPDF_LoadMemDocument(IntPtr data, int size, byte[]? password);
    [DllImport(Dll)] public static extern void FPDF_CloseDocument(IntPtr doc);
    [DllImport(Dll)] public static extern int FPDF_GetPageCount(IntPtr doc);
    [DllImport(Dll)] public static extern int FPDF_GetPageSizeByIndexF(IntPtr doc, int index, out FsSizeF size);
    [DllImport(Dll)] public static extern int FPDF_GetSignatureCount(IntPtr doc);
    [DllImport(Dll)] public static extern IntPtr FPDF_LoadPage(IntPtr doc, int index);
    [DllImport(Dll)] public static extern void FPDF_ClosePage(IntPtr page);
    [DllImport(Dll)]
    public static extern int FPDF_DeviceToPage(IntPtr page, int x, int y, int w, int h, int rotate,
        int dx, int dy, out double px, out double py);
    [DllImport(Dll)] public static extern IntPtr FPDFBitmap_CreateEx(int w, int h, BitmapFormat format, IntPtr scan0, int stride);
    [DllImport(Dll)] public static extern void FPDFBitmap_Destroy(IntPtr bmp);
    [DllImport(Dll)] public static extern void FPDF_RenderPageBitmap(IntPtr bmp, IntPtr page, int x, int y, int w, int h, int rotate, RenderFlags flags);
    [DllImport(Dll)] public static extern IntPtr FPDFPageObj_NewImageObj(IntPtr doc);
    [DllImport(Dll)] public static extern int FPDFImageObj_SetBitmap(IntPtr pages, int count, IntPtr obj, IntPtr bmp);
    [DllImport(Dll)] public static extern int FPDFImageObj_SetMatrix(IntPtr obj, double a, double b, double c, double d, double e, double f);
    [DllImport(Dll)] public static extern void FPDFPage_InsertObject(IntPtr page, IntPtr obj);
    [DllImport(Dll)] public static extern int FPDFPage_GenerateContent(IntPtr page);
    [DllImport(Dll)] public static extern IntPtr FPDFPage_CreateAnnot(IntPtr page, AnnotationType subtype);
    [DllImport(Dll)] public static extern void FPDFPage_CloseAnnot(IntPtr annot);
    [DllImport(Dll)] public static extern int FPDFAnnot_SetRect(IntPtr annot, ref FsRectF rect);
    [DllImport(Dll)] public static extern int FPDFAnnot_SetFlags(IntPtr annot, AnnotationFlags flags);
    [DllImport(Dll)] public static extern int FPDFAnnot_AppendObject(IntPtr annot, IntPtr obj);
    [DllImport(Dll)] public static extern int FPDFImageObj_LoadJpegFileInline(IntPtr pages, int count, IntPtr obj, ref FileAccess file);
    [DllImport(Dll)] public static extern int FPDFPage_CountObjects(IntPtr page);
    [DllImport(Dll)] public static extern IntPtr FPDFPage_GetObject(IntPtr page, int index);
    [DllImport(Dll)] public static extern int FPDFPage_RemoveObject(IntPtr page, IntPtr obj);
    [DllImport(Dll)] public static extern void FPDFPageObj_Destroy(IntPtr obj);
    [DllImport(Dll)] public static extern int FPDFPage_GetAnnotCount(IntPtr page);
    [DllImport(Dll)] public static extern IntPtr FPDFPage_GetAnnot(IntPtr page, int index);
    [DllImport(Dll)] public static extern AnnotationType FPDFAnnot_GetSubtype(IntPtr annot);
    [DllImport(Dll)] public static extern int FPDFPage_RemoveAnnot(IntPtr page, int index);
    [DllImport(Dll)] public static extern int FPDFPage_Flatten(IntPtr page, FlattenMode mode);
    [DllImport(Dll)] public static extern int FPDF_SaveAsCopy(IntPtr doc, ref FileWrite writer, uint flags);

    private const string Dll = "pdfium";
}

class PdfPasswordException : Exception { }

/// <summary>Підпис, поставлений на сторінку. Rect (без повороту) у пунктах, початок координат — лівий верхній кут видимої сторінки.</summary>
class Stamp
{
    public int Page;
    public RectangleF Rect;
    public required Signature Signature;
    public float Angle;     // градуси за годинниковою стрілкою, навколо центра Rect

    public PointF Center => new(Rect.X + Rect.Width / 2, Rect.Y + Rect.Height / 2);

    /// <summary>Кути після повороту: лівий верхній, правий верхній, правий нижній, лівий нижній.</summary>
    public PointF[] Corners
    {
        get
        {
            PointF center = Center;
            return
            [
                Rotate(new PointF(Rect.Left, Rect.Top), center, Angle), Rotate(new PointF(Rect.Right, Rect.Top), center, Angle),
                Rotate(new PointF(Rect.Right, Rect.Bottom), center, Angle), Rotate(new PointF(Rect.Left, Rect.Bottom), center, Angle)
            ];
        }
    }

    public RectangleF Bounds
    {
        get
        {
            PointF[] corners = Corners;
            return RectangleF.FromLTRB(
                Math.Min(Math.Min(corners[0].X, corners[1].X), Math.Min(corners[2].X, corners[3].X)),
                Math.Min(Math.Min(corners[0].Y, corners[1].Y), Math.Min(corners[2].Y, corners[3].Y)),
                Math.Max(Math.Max(corners[0].X, corners[1].X), Math.Max(corners[2].X, corners[3].X)),
                Math.Max(Math.Max(corners[0].Y, corners[1].Y), Math.Max(corners[2].Y, corners[3].Y)));
        }
    }

    public static PointF Rotate(PointF point, PointF center, float degrees)
    {
        double radians = degrees * Math.PI / 180, cos = Math.Cos(radians), sin = Math.Sin(radians), x = point.X - center.X, y = point.Y - center.Y;
        return new PointF((float)(center.X + x * cos - y * sin), (float)(center.Y + x * sin + y * cos));
    }
}

/// <summary>PDF, відкритий з пам'яті: файл на диску не блокується.</summary>
class PdfDoc : IDisposable
{
    public SizeF[] PageSizes { get; private set; }

    public bool HasDigitalSignature => Native.FPDF_GetSignatureCount(_doc) > 0;

    public PdfDoc(byte[] data, string? pwd) : this(data, pwd == null ? null : Encoding.UTF8.GetBytes($"{pwd}\0")) { }

    public Bitmap Render(int index, int width, int height)
    {
        var bmp = new Bitmap(width, height, PixelFormat.Format32bppRgb);
        using (var graphics = Graphics.FromImage(bmp)) graphics.Clear(Color.White);
        ShowFormFields(index);
        IntPtr page = Native.FPDF_LoadPage(_doc, index);
        if (page == IntPtr.Zero) return bmp;
        BitmapData data = bmp.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadWrite, PixelFormat.Format32bppRgb);
        try
        {
            IntPtr target = Native.FPDFBitmap_CreateEx(width, height, Native.BitmapFormat.Bgrx, data.Scan0, data.Stride);
            Native.FPDF_RenderPageBitmap(target, page, 0, 0, width, height, 0, Native.RenderFlags.Annotations);
            Native.FPDFBitmap_Destroy(target);
        }
        finally
        {
            bmp.UnlockBits(data);
            Native.FPDF_ClosePage(page);
        }
        return bmp;
    }

    /// <summary>
    /// Повертає новий PDF із підписами; поточний документ не змінюється.
    /// rasterDpi > 0 — кожна підписана сторінка стає суцільним зображенням, окремої картинки підпису у файлі немає.
    /// </summary>
    public byte[] SaveWithStamps(IList<Stamp> stamps, int rasterDpi)
    {
        if (rasterDpi <= 0) return BurnStamps(stamps, Library.Dpi);

        // Підпис вшиваємо лише в тимчасову копію, з якої малюємо сторінку. У результат він окремо не потрапляє.
        using var stamped = new PdfDoc(BurnStamps(stamps, 0), _password);
        using var clean = new PdfDoc((byte[])_bytes.Clone(), _password);
        var pages = new HashSet<int>();
        foreach (Stamp stamp in stamps) pages.Add(stamp.Page);
        foreach (int page in pages)
        {
            double width = (double)PageSizes[page].Width / Units.PointsPerInch * rasterDpi;
            double height = (double)PageSizes[page].Height / Units.PointsPerInch * rasterDpi;
            double scale = Math.Min(1, Math.Sqrt(MaxRasterPixels / (width * height)));
            using Bitmap bmp = stamped.Render(page, Math.Max(1, (int)(width * scale)), Math.Max(1, (int)(height * scale)));
            clean.ReplaceWithImage(page, bmp);
        }
        byte[] result = clean.Serialize();
        using (var check = new PdfDoc(result, _password))
        {
            EnsureSamePageCount(check);
            foreach (int page in pages)
                if (!LooksSame(stamped, check, page))
                    throw new InvalidDataException($"Сторінку {page + 1} не вдалося перетворити на зображення без спотворень. "
                        + "Файл не змінено. Спробуйте зберегти без цієї опції.");
        }
        return result;
    }

    public void Dispose()
    {
        if (_doc == IntPtr.Zero) return;
        Native.FPDF_CloseDocument(_doc);
        _doc = IntPtr.Zero;
        _pin.Free();
    }

    private struct PointD { public double X, Y; }

    private const float A4Width = 595, A4Height = 842;      // якщо розмір сторінки не прочитався
    private const double MaxRasterPixels = 40e6;            // великі креслення: не більше 40 Мп
    private const double MaxMeanDifference = 4;             // середня різниця каналу, рівнів із 255

    private static bool _initialized;
    private readonly byte[] _bytes;
    private readonly byte[]? _password;
    private GCHandle _pin;
    private IntPtr _doc;
    private readonly HashSet<int> _formsShown = [];

    private PdfDoc(byte[] data, byte[]? pwd)
    {
        if (!_initialized)
        {
            Native.FPDF_InitLibrary();
            _initialized = true;
        }
        _bytes = data;
        _password = pwd;
        _pin = GCHandle.Alloc(_bytes, GCHandleType.Pinned);
        _doc = Native.FPDF_LoadMemDocument(_pin.AddrOfPinnedObject(), _bytes.Length, _password);
        if (_doc == IntPtr.Zero)
        {
            Native.Error err = Native.FPDF_GetLastError();
            _pin.Free();
            if (err == Native.Error.Password) throw new PdfPasswordException();
            throw new InvalidDataException($"Не вдалося прочитати файл як PDF (код {(uint)err}).");
        }
        int count = Native.FPDF_GetPageCount(_doc);
        PageSizes = new SizeF[count];
        for (int i = 0; i < count; i++)
        {
            if (Native.FPDF_GetPageSizeByIndexF(_doc, i, out Native.FsSizeF size) == 0 || size.Width < 1 || size.Height < 1)
            {
                size.Width = A4Width;
                size.Height = A4Height;
            }
            PageSizes[i] = new SizeF(size.Width, size.Height);
        }
    }

    /// <summary>
    /// PDFium не малює поля форм разом зі сторінкою, тому перед першим рендером вливаємо їх у вміст.
    /// Змінюється лише копія в пам'яті: зберігаємо ми завжди з початкових байтів.
    /// </summary>
    private void ShowFormFields(int index)
    {
        if (!_formsShown.Add(index)) return;
        IntPtr page = Native.FPDF_LoadPage(_doc, index);
        if (page == IntPtr.Zero) return;
        bool widgets = false;
        for (int i = Native.FPDFPage_GetAnnotCount(page) - 1; i >= 0 && !widgets; i--)
        {
            IntPtr annot = Native.FPDFPage_GetAnnot(page, i);
            widgets = Native.FPDFAnnot_GetSubtype(annot) == Native.AnnotationType.Widget;
            Native.FPDFPage_CloseAnnot(annot);
        }
        if (widgets) Native.FPDFPage_Flatten(page, Native.FlattenMode.NormalDisplay);
        Native.FPDF_ClosePage(page);
    }

    /// <summary>Прибирає весь вміст сторінки (крім посилань) і кладе одне зображення на всю видиму область.</summary>
    private void ReplaceWithImage(int index, Bitmap bmp)
    {
        IntPtr page = Native.FPDF_LoadPage(_doc, index);
        if (page == IntPtr.Zero) throw new InvalidDataException($"Не вдалося відкрити сторінку {index + 1}.");
        try
        {
            for (int i = Native.FPDFPage_CountObjects(page) - 1; i >= 0; i--)
            {
                IntPtr old = Native.FPDFPage_GetObject(page, i);
                if (Native.FPDFPage_RemoveObject(page, old) != 0) Native.FPDFPageObj_Destroy(old);
            }
            for (int i = Native.FPDFPage_GetAnnotCount(page) - 1; i >= 0; i--)
            {
                IntPtr annot = Native.FPDFPage_GetAnnot(page, i);
                Native.AnnotationType type = Native.FPDFAnnot_GetSubtype(annot);
                Native.FPDFPage_CloseAnnot(annot);
                if (type != Native.AnnotationType.Link) Native.FPDFPage_RemoveAnnot(page, i);
            }

            IntPtr obj = Native.FPDFPageObj_NewImageObj(_doc);
            if (!PageImage.Load(obj, bmp)) throw new InvalidDataException("Не вдалося вставити зображення сторінки.");
            PointD tl = ToPage(page, 0, 0), br = ToPage(page, 1, 1), bl = ToPage(page, 0, 1);
            SetCorners(obj, tl, br, bl);
            Native.FPDFPage_InsertObject(page, obj);
            if (Native.FPDFPage_GenerateContent(page) == 0) throw new InvalidDataException($"Не вдалося оновити сторінку {index + 1}.");
        }
        finally { Native.FPDF_ClosePage(page); }
    }

    private void EnsureSamePageCount(PdfDoc result)
    {
        if (result.PageSizes.Length != PageSizes.Length) throw new InvalidDataException("Перевірка результату не пройшла: змінилась кількість сторінок.");
    }

    private static bool LooksSame(PdfDoc expected, PdfDoc actual, int index)
    {
        int width = Math.Max(1, (int)expected.PageSizes[index].Width), height = Math.Max(1, (int)expected.PageSizes[index].Height);
        long sum = 0;
        using Bitmap expectedImage = expected.Render(index, width, height);
        using Bitmap actualImage = actual.Render(index, width, height);
        byte[] expectedBytes = Pixels.Read(expectedImage, PixelFormat.Format32bppRgb), actualBytes = Pixels.Read(actualImage, PixelFormat.Format32bppRgb);
        for (int i = 0; i < expectedBytes.Length; i++) if (i % 4 != 3) sum += Math.Abs(expectedBytes[i] - actualBytes[i]);
        return (double)sum / (width * height * 3) < MaxMeanDifference;
    }

    private byte[] BurnStamps(IList<Stamp> stamps, int dpi)
    {
        var byPage = new Dictionary<int, List<Stamp>>();
        foreach (Stamp stamp in stamps)
        {
            if (!byPage.ContainsKey(stamp.Page)) byPage[stamp.Page] = [];
            byPage[stamp.Page].Add(stamp);
        }
        // Звичайний шлях — об'єкт-зображення у вмісті сторінки. Якщо сторінка має «протікаючу» обрізку
        // і підпису не видно, ці сторінки робимо через анотацію + flatten (він ізолює старий вміст).
        var viaFlatten = new HashSet<int>();
        for (int attempt = 0; attempt < 2; attempt++)
        {
            byte[] result;
            using (var copy = new PdfDoc((byte[])_bytes.Clone(), _password))
            {
                foreach (var kv in byPage) copy.Burn(kv.Key, kv.Value, viaFlatten.Contains(kv.Key), dpi);
                result = copy.Serialize();
            }
            bool ok = true;
            using (var check = new PdfDoc(result, _password))
            {
                EnsureSamePageCount(check);
                foreach (var kv in byPage)
                    if (!AllVisible(check, kv.Key, kv.Value))
                    {
                        ok = false;
                        viaFlatten.Add(kv.Key);
                    }
            }
            if (ok) return result;
        }
        throw new InvalidDataException("Підпис не видно на сторінці після вставки (нестандартний PDF). Файл не змінено.");
    }

    /// <summary>Порівнює рендер сторінки до і після: у межах кожного підпису мають бути зміни.</summary>
    private bool AllVisible(PdfDoc after, int index, List<Stamp> stamps)
    {
        float scale = 1.5f;
        int width = (int)(PageSizes[index].Width * scale), height = (int)(PageSizes[index].Height * scale);
        using Bitmap imageBefore = Render(index, width, height);
        using Bitmap imageAfter = after.Render(index, width, height);
        foreach (Stamp stamp in stamps)
        {
            var area = Rectangle.Intersect(new Rectangle(0, 0, width, height),
                Rectangle.Round(new RectangleF(stamp.Bounds.X * scale, stamp.Bounds.Y * scale, stamp.Bounds.Width * scale, stamp.Bounds.Height * scale)));
            if (area.Width < 3 || area.Height < 3) continue;     // підпис майже весь за краєм сторінки
            bool changed = false;
            for (int y = area.Top; y < area.Bottom && !changed; y++)
                for (int x = area.Left; x < area.Right && !changed; x++)
                    changed = imageBefore.GetPixel(x, y) != imageAfter.GetPixel(x, y);
            if (!changed) return false;
        }
        return true;
    }

    private void Burn(int index, List<Stamp> stamps, bool flatten, int dpi)
    {
        IntPtr page = Native.FPDF_LoadPage(_doc, index);
        if (page == IntPtr.Zero) throw new InvalidDataException($"Не вдалося відкрити сторінку {index + 1}.");
        try
        {
            foreach (Stamp stamp in stamps)
            {
                IntPtr obj = Native.FPDFPageObj_NewImageObj(_doc);
                SetSignatureImage(obj, stamp, dpi);

                // Три кути прямокутника -> координати сторінки. Враховує /Rotate та CropBox.
                SizeF size = PageSizes[index];
                PointF[] corners = stamp.Corners;
                PointD tl = ToPage(page, corners[0].X / size.Width, corners[0].Y / size.Height);
                PointD br = ToPage(page, corners[2].X / size.Width, corners[2].Y / size.Height);
                PointD bl = ToPage(page, corners[3].X / size.Width, corners[3].Y / size.Height);
                SetCorners(obj, tl, br, bl);
                if (flatten) AddAsAnnotation(page, obj, tl, br, bl);
                else Native.FPDFPage_InsertObject(page, obj);
            }
            if (flatten) Native.FPDFPage_Flatten(page, Native.FlattenMode.NormalDisplay);
            else if (Native.FPDFPage_GenerateContent(page) == 0)
                throw new InvalidDataException($"Не вдалося оновити сторінку {index + 1}.");
        }
        finally { Native.FPDF_ClosePage(page); }
    }

    private static void SetSignatureImage(IntPtr obj, Stamp stamp, int dpi)
    {
        using Bitmap img = Library.ForDpi(stamp.Signature.Image, stamp.Rect.Width, dpi);
        BitmapData data = img.LockBits(new Rectangle(0, 0, img.Width, img.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            if (!PageImage.SetBitmap(obj, img.Width, img.Height, Native.BitmapFormat.Bgra, data.Scan0, data.Stride))
                throw new InvalidDataException("Не вдалося вставити зображення підпису.");
        }
        finally { img.UnlockBits(data); }
    }

    /// <summary>Розтягує зображення на паралелограм, заданий трьома кутами в координатах сторінки.</summary>
    private static void SetCorners(IntPtr obj, PointD tl, PointD br, PointD bl) =>
        Native.FPDFImageObj_SetMatrix(obj, br.X - bl.X, br.Y - bl.Y, tl.X - bl.X, tl.Y - bl.Y, bl.X, bl.Y);

    /// <summary>Кладе зображення в анотацію-штамп; далі її вливає у вміст FPDFPage_Flatten.</summary>
    private static void AddAsAnnotation(IntPtr page, IntPtr obj, PointD tl, PointD br, PointD bl)
    {
        IntPtr annot = Native.FPDFPage_CreateAnnot(page, Native.AnnotationType.Stamp);
        PointD tr;
        tr.X = br.X + tl.X - bl.X;
        tr.Y = br.Y + tl.Y - bl.Y;
        var box = new Native.FsRectF
        {
            Left = (float)Math.Min(Math.Min(bl.X, tr.X), Math.Min(tl.X, br.X)),
            Right = (float)Math.Max(Math.Max(bl.X, tr.X), Math.Max(tl.X, br.X)),
            Bottom = (float)Math.Min(Math.Min(bl.Y, tr.Y), Math.Min(tl.Y, br.Y)),
            Top = (float)Math.Max(Math.Max(bl.Y, tr.Y), Math.Max(tl.Y, br.Y))
        };
        Native.FPDFAnnot_SetRect(annot, ref box);
        Native.FPDFAnnot_SetFlags(annot, Native.AnnotationFlags.Print);
        Native.FPDFAnnot_AppendObject(annot, obj);
        Native.FPDFPage_CloseAnnot(annot);
    }

    private static PointD ToPage(IntPtr page, double relativeX, double relativeY)
    {
        const int Resolution = 1000000;
        PointD point;
        Native.FPDF_DeviceToPage(page, 0, 0, Resolution, Resolution, 0,
            (int)Math.Round(relativeX * Resolution), (int)Math.Round(relativeY * Resolution), out point.X, out point.Y);
        return point;
    }

    private byte[] Serialize()
    {
        using var ms = new MemoryStream();
        var writer = new Native.FileWrite
        {
            Version = 1,
            Write = (_, data, size) =>
            {
                var buf = new byte[size];
                Marshal.Copy(data, buf, 0, (int)size);
                ms.Write(buf, 0, buf.Length);
                return 1;
            }
        };
        int ok = Native.FPDF_SaveAsCopy(_doc, ref writer, 0);
        GC.KeepAlive(writer.Write);
        if (ok == 0 || ms.Length == 0) throw new InvalidDataException("PDFium не зміг зберегти документ.");
        return ms.ToArray();
    }
}
