using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Text;

namespace SignPdf;

class Signature
{
    public const float MinWidthMm = 5, MaxWidthMm = 200, DefaultWidthMm = 40;

    public required string Path;
    public required Bitmap Image;      // завжди Format32bppArgb
    public float WidthMm;     // останній використаний розмір
    public string Name => System.IO.Path.GetFileNameWithoutExtension(Path);
    public float Aspect => (float)Image.Height / Image.Width;
}

/// <summary>Прості налаштування key=value у %APPDATA%\SignPdf\settings.ini</summary>
static class Settings
{
    /// <summary>Ключ AppContext, яким тести підміняють папку з даними.</summary>
    public const string FolderOverride = "SignPdf.DataFolder";

    public static readonly string Root = AppContext.GetData(FolderOverride) as string
        ?? System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SignPdf");

    public static string Get(string key, string def) => _map.TryGetValue(key, out string? value) ? value : def;

    public static void Set(string key, string? value)
    {
        if (value == null) _map.Remove(key);
        else _map[key] = value;
        try
        {
            Directory.CreateDirectory(Root);
            var lines = new List<string>();
            foreach (var kv in _map) lines.Add($"{kv.Key}={kv.Value}");
            File.WriteAllLines(_file, [.. lines], Encoding.UTF8);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>Остання папка для конкретного діалогу (кожен діалог пам'ятає свою).</summary>
    public static string Dir(string key)
    {
        string path = Get($"dir.{key}", "");
        return path != "" && Directory.Exists(path) ? path : "";
    }

    private static readonly string _file = System.IO.Path.Combine(Root, "settings.ini");
    private static readonly Dictionary<string, string> _map = [];

    static Settings()
    {
        try
        {
            if (!File.Exists(_file)) return;
            foreach (string line in File.ReadAllLines(_file, Encoding.UTF8))
            {
                int separator = line.LastIndexOf('=');
                if (line.StartsWith("dir.") || line.StartsWith("app.")) separator = line.IndexOf('=');
                if (separator > 0) _map[line[..separator]] = line[(separator + 1)..];
            }
        }
        catch (IOException) { }
    }
}

/// <summary>Бібліотека підписів: копії PNG у %APPDATA%\SignPdf\signatures.</summary>
class Library
{
    public static readonly string Folder = System.IO.Path.Combine(Settings.Root, "signatures");
    public readonly List<Signature> Items = [];

    /// <summary>Роздільність, з якою підпис вшивається в PDF; 0 — без зменшення.</summary>
    public static int Dpi
    {
        get => int.TryParse(Settings.Get("app.dpi", ""), out int dpi) && dpi >= 0 ? dpi : DefaultDpi;
        set => Settings.Set("app.dpi", value.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>Чи перетворювати підписані сторінки на суцільне зображення під час збереження.</summary>
    public static bool Rasterize
    {
        get => Settings.Get("app.raster", "") == "1";
        set => Settings.Set("app.raster", value ? "1" : null);
    }

    /// <summary>Роздільність сторінки-зображення: вибрана якість підписів у межах 150–300 dpi; 0 — опцію вимкнено.</summary>
    public static int RasterDpi => !Rasterize ? 0 : Dpi == 0 ? MaxRasterDpi : Math.Clamp(Dpi, MinRasterDpi, MaxRasterDpi);

    public void Load()
    {
        Items.Clear();
        Directory.CreateDirectory(Folder);
        string[] files = Directory.GetFiles(Folder, "*.png");
        Array.Sort(files, StringComparer.CurrentCultureIgnoreCase);
        foreach (string file in files)
        {
            try
            {
                var signature = new Signature
                {
                    Path = file,
                    Image = ReadImage(file)
                };
                if (!float.TryParse(Settings.Get(WidthKey(signature), ""), NumberStyles.Float, CultureInfo.InvariantCulture, out float mm))
                    mm = Signature.DefaultWidthMm;
                signature.WidthMm = Math.Clamp(mm, Signature.MinWidthMm, Signature.MaxWidthMm);
                Items.Add(signature);
            }
            catch (Exception) { /* пошкоджений файл просто не показуємо */ }
        }
    }

    /// <summary>
    /// Копія зображення, зменшена до dpi за фактичної ширини на сторінці (у пунктах). Ніколи не збільшує.
    /// Усереднення за площею з урахуванням прозорості; у повністю прозорих пікселів колір обнуляється, щоб краще стискалось.
    /// </summary>
    public static Bitmap ForDpi(Bitmap src, float widthPt, int dpi)
    {
        int srcWidth = src.Width, srcHeight = src.Height;     // виклик GDI+, у циклі по пікселях задорогий
        double scale = dpi <= 0 ? 1 : Math.Min(1.0, (double)widthPt / Units.PointsPerInch * dpi / srcWidth);
        int width = Math.Max(1, (int)Math.Round(srcWidth * scale)), height = Math.Max(1, (int)Math.Round(srcHeight * scale));
        if (dpi <= 0 || width >= srcWidth) return src.Clone(new Rectangle(0, 0, srcWidth, srcHeight), PixelFormat.Format32bppArgb);

        byte[] source = Pixels.Read(src);
        var result = new byte[width * height * 4];
        double sx = (double)srcWidth / width, sy = (double)srcHeight / height;
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                double x0 = x * sx, x1 = Math.Min(srcWidth, x0 + sx), y0 = y * sy, y1 = Math.Min(srcHeight, y0 + sy);
                double sumA = 0, sumR = 0, sumG = 0, sumB = 0, area = 0;
                for (int srcY = (int)y0; srcY < y1; srcY++)
                {
                    double weightY = Math.Min(y1, srcY + 1) - Math.Max(y0, srcY);
                    for (int srcX = (int)x0; srcX < x1; srcX++)
                    {
                        double weight = weightY * (Math.Min(x1, srcX + 1) - Math.Max(x0, srcX));
                        int srcIndex = (srcY * srcWidth + srcX) * 4;
                        double alphaWeight = weight * source[srcIndex + 3];
                        sumB += alphaWeight * source[srcIndex];
                        sumG += alphaWeight * source[srcIndex + 1];
                        sumR += alphaWeight * source[srcIndex + 2];
                        sumA += alphaWeight;
                        area += weight;
                    }
                }
                int alpha = (int)Math.Round(sumA / area), dstIndex = (y * width + x) * 4;
                if (alpha == 0) continue;
                result[dstIndex] = (byte)Math.Round(sumB / sumA);
                result[dstIndex + 1] = (byte)Math.Round(sumG / sumA);
                result[dstIndex + 2] = (byte)Math.Round(sumR / sumA);
                result[dstIndex + 3] = (byte)alpha;
            }
        var bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        Pixels.Write(bmp, result);
        return bmp;
    }

    public static void SaveWidth(Signature signature) => Settings.Set(WidthKey(signature), signature.WidthMm.ToString("0.0", CultureInfo.InvariantCulture));

    public static void ForgetWidth(Signature signature) => Settings.Set(WidthKey(signature), null);

    public static Bitmap ReadImage(string path)
    {
        using var ms = new MemoryStream(File.ReadAllBytes(path));
        using var img = Image.FromStream(ms);
        double scale = Math.Min(1.0, (double)MaxImageSide / Math.Max(img.Width, img.Height));
        int width = Math.Max(1, (int)(img.Width * scale)), height = Math.Max(1, (int)(img.Height * scale));
        var bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(bmp))
        {
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.DrawImage(img, new Rectangle(0, 0, width, height), 0, 0, img.Width, img.Height, GraphicsUnit.Pixel);
        }
        return bmp;
    }

    public static bool HasTransparency(Bitmap bmp)
    {
        byte[] px = Pixels.Read(bmp);
        int transparent = 0;
        for (int i = 3; i < px.Length; i += 4) if (px[i] < HalfTransparent) transparent++;
        return transparent > px.Length / 4 / 50;     // понад 2 % пікселів
    }

    /// <summary>Копіює зображення в бібліотеку, за потреби прибирає білий фон і порожні поля.</summary>
    public string Add(string source, bool removeWhite)
    {
        using Bitmap bmp = ReadImage(source);
        if (removeWhite) RemoveWhite(bmp);
        using Bitmap trimmed = Trim(bmp);
        string name = System.IO.Path.GetFileNameWithoutExtension(source);
        string target = System.IO.Path.Combine(Folder, $"{name}.png");
        for (int i = 2; File.Exists(target); i++)
            target = System.IO.Path.Combine(Folder, $"{name} ({i}).png");
        trimmed.Save(target, ImageFormat.Png);
        return target;
    }

    private const int DefaultDpi = 200, MinRasterDpi = 150, MaxRasterDpi = 300;
    private const int MaxImageSide = 1600;                      // більші зображення зменшуємо ще під час читання
    private const int PaperLevel = 225, InkLevel = 140;         // світліше за папір — прозоре, темніше за чорнило — непрозоре
    private const int HalfTransparent = 128, VisibleAlpha = 16;

    private static string WidthKey(Signature signature) => $"width.{signature.Name}";

    private static void RemoveWhite(Bitmap bmp)
    {
        byte[] px = Pixels.Read(bmp);
        for (int i = 0; i < px.Length; i += 4)
        {
            // Чорнило видно за найтемнішим каналом: білий папір ~255, синя чи чорна лінія значно нижче.
            int min = Math.Min(px[i], Math.Min(px[i + 1], px[i + 2]));
            int alpha = (PaperLevel - min) * 255 / (PaperLevel - InkLevel);
            px[i + 3] = (byte)Math.Max(0, Math.Min((int)px[i + 3], alpha));
        }
        Pixels.Write(bmp, px);
    }

    private static Bitmap Trim(Bitmap bmp)
    {
        byte[] px = Pixels.Read(bmp);
        int width = bmp.Width, height = bmp.Height, x0 = width, y0 = height, x1 = -1, y1 = -1;
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                if (px[(y * width + x) * 4 + 3] > VisibleAlpha)
                {
                    if (x < x0) x0 = x;
                    if (x > x1) x1 = x;
                    if (y < y0) y0 = y;
                    if (y > y1) y1 = y;
                }
        if (x1 < 0) throw new InvalidDataException("Зображення повністю прозоре або порожнє.");
        return bmp.Clone(Rectangle.FromLTRB(x0, y0, x1 + 1, y1 + 1), PixelFormat.Format32bppArgb);
    }
}
