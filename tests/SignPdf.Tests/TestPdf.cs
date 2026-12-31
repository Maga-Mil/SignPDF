using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace SignPdf.Tests;

/// <summary>Збирає маленькі PDF з вигаданим вмістом, без сторонніх бібліотек.</summary>
static class TestPdf
{
    public const string Password = "secret";
    public const string Text = "Test page";

    /// <summary>Усі різновиди документів, на яких перевіряємо збереження.</summary>
    public static readonly Dictionary<string, Func<byte[]>> Documents = new()
    {
        ["звичайний"] = () => Build(),
        ["три сторінки"] = () => Build(pages: 3),
        ["поворот 90"] = () => Build(pageExtra: "/Rotate 90/CropBox[50 60 500 700]"),
        ["поворот 180"] = () => Build(pageExtra: "/Rotate 180/CropBox[50 60 500 700]"),
        ["поворот 270"] = () => Build(pageExtra: "/Rotate 270/CropBox[50 60 500 700]"),
        ["CTM без q/Q"] = () => Build(tail: "0.5 0 0 0.5 50 90 cm"),
        ["обрізка без q/Q"] = () => Build(tail: "0 0 20 20 re W n"),
        ["форма"] = () => Build(form: true),
        ["скан"] = () => Build(scan: true),
        ["кольорове фото"] = () => Build(tail: ColorGradient()),
        ["пароль"] = () => Build(password: Password)
    };

    public static string? PasswordFor(string name) => name == "пароль" ? Password : null;

    public static byte[] Build(int pages = 1, string pageExtra = "", string tail = "", bool form = false, bool scan = false, string? password = null)
    {
        int contentId = 3 + pages, fontId = contentId + 1, extraId = fontId + 1;
        string content = $"BT /F 24 Tf 100 600 Td ({Text}) Tj ET 1 0 0 rg 100 300 100 80 re f {tail}";
        if (scan) content = $"q 595 0 0 842 0 0 cm /Scan Do Q {content}";
        string kids = string.Join(" ", Enumerable.Range(3, pages).Select(id => $"{id} 0 R"));
        string images = scan ? $"/XObject<</Scan {extraId} 0 R>>" : "";
        string annotations = form ? $"/Annots[{extraId} 0 R]" : "";

        var objects = new List<(string Dictionary, byte[]? Stream)>
        {
            ($"<</Type/Catalog/Pages 2 0 R{(form ? $"/AcroForm<</Fields[{extraId} 0 R]>>" : "")}>>", null),
            ($"<</Type/Pages/Count {pages}/Kids[{kids}]>>", null)
        };
        for (int i = 0; i < pages; i++)
            objects.Add(($"<</Type/Page/Parent 2 0 R/MediaBox[0 0 595 842]/Contents {contentId} 0 R"
                + $"/Resources<</Font<</F {fontId} 0 R>>{images}>>{annotations}{pageExtra}>>", null));
        objects.Add(("", Encoding.Latin1.GetBytes(content)));
        objects.Add(("<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>", null));
        if (form)
        {
            objects.Add(($"<</Type/Annot/Subtype/Widget/FT/Tx/T(name)/V(value)/F 4/Rect[100 500 300 530]/AP<</N {extraId + 1} 0 R>>>>", null));
            objects.Add(("/Type/XObject/Subtype/Form/BBox[0 0 200 30]", Encoding.Latin1.GetBytes("0 0 1 rg 0 0 200 30 re f")));
        }
        if (scan) objects.Add(("/Type/XObject/Subtype/Image/Width 200/Height 280/ColorSpace/DeviceGray/BitsPerComponent 8", ScanPixels(200, 280)));
        return Write(objects, password);
    }

    private static readonly byte[] _padding = Convert.FromHexString("28BF4E5E4E758A4164004E56FFFA01082E2E00B6D0683E802F0CA9FE6453697A");
    private static readonly byte[] _id = Convert.FromHexString("00112233445566778899AABBCCDDEEFF");

    private static byte[] Write(List<(string Dictionary, byte[]? Stream)> objects, string? password)
    {
        const int Permissions = -4;
        byte[]? fileKey = null;
        string encrypt = "";
        if (password != null)
        {
            // Стандартний захист PDF 1.4, V1/R2: RC4 із 40-бітним ключем.
            byte[] padded = [.. Encoding.Latin1.GetBytes(password).Concat(_padding).Take(32)];
            byte[] owner = Rc4(MD5.HashData(padded)[..5], padded);
            fileKey = MD5.HashData([.. padded, .. owner, .. BitConverter.GetBytes(Permissions), .. _id])[..5];
            encrypt = $"/Encrypt<</Filter/Standard/V 1/R 2/P {Permissions}/O<{Convert.ToHexString(owner)}>/U<{Convert.ToHexString(Rc4(fileKey, _padding))}>>>";
        }

        using var file = new MemoryStream();
        void Append(string text) => file.Write(Encoding.Latin1.GetBytes(text));
        var offsets = new List<long>();
        Append("%PDF-1.7\n");
        for (int i = 0; i < objects.Count; i++)
        {
            int id = i + 1;
            (string dictionary, byte[]? stream) = objects[i];
            offsets.Add(file.Position);
            Append($"{id} 0 obj\n");
            if (stream == null) Append(dictionary);
            else
            {
                if (fileKey != null) stream = Rc4(MD5.HashData([.. fileKey, (byte)id, (byte)(id >> 8), (byte)(id >> 16), 0, 0])[..10], stream);
                Append($"<<{dictionary}/Length {stream.Length}>>stream\n");
                file.Write(stream);
                Append("\nendstream");
            }
            Append("\nendobj\n");
        }
        long xref = file.Position;
        Append($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (long offset in offsets) Append($"{offset:D10} 00000 n \n");
        string idHex = Convert.ToHexString(_id);
        Append($"trailer<</Size {objects.Count + 1}/Root 1 0 R{encrypt}/ID[<{idHex}><{idHex}>]>>\nstartxref\n{xref}\n%%EOF");
        return file.ToArray();
    }

    private static byte[] Rc4(byte[] key, byte[] data)
    {
        byte[] state = [.. Enumerable.Range(0, 256).Select(value => (byte)value)];
        for (int i = 0, j = 0; i < 256; i++)
        {
            j = (j + state[i] + key[i % key.Length]) & 255;
            (state[i], state[j]) = (state[j], state[i]);
        }
        var result = new byte[data.Length];
        for (int n = 0, i = 0, j = 0; n < data.Length; n++)
        {
            i = (i + 1) & 255;
            j = (j + state[i]) & 255;
            (state[i], state[j]) = (state[j], state[i]);
            result[n] = (byte)(data[n] ^ state[(state[i] + state[j]) & 255]);
        }
        return result;
    }

    /// <summary>Сірий «папір» зі смугами-рядками.</summary>
    private static byte[] ScanPixels(int width, int height)
    {
        var px = new byte[width * height];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                px[y * width + x] = (byte)(y % 14 < 3 && x is > 20 and < 180 ? 70 : 225 + (x * 7 + y * 13) % 20);
        return px;
    }

    /// <summary>Плавні кольорові переходи: для них JPEG помітно вигідніший за Flate.</summary>
    private static string ColorGradient()
    {
        var content = new StringBuilder();
        for (int x = 0; x < 595; x += 5)
            for (int y = 0; y < 842; y += 5)
            {
                double red = 0.5 + 0.4 * Math.Sin(x * 0.02 + y * 0.013);
                double green = 0.5 + 0.4 * Math.Cos(x * 0.017 - y * 0.01);
                double blue = 0.5 + 0.3 * Math.Sin(y * 0.03);
                content.Append(CultureInfo.InvariantCulture, $"{red:F3} {green:F3} {blue:F3} rg {x} {y} 6 6 re f ");
            }
        return content.ToString();
    }
}
