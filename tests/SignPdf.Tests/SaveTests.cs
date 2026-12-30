using System.Drawing;
using System.Drawing.Imaging;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Tokens;
using Xunit;

namespace SignPdf.Tests;

/// <summary>Збереження PDF. Результат читає PdfPig: PDFium міг би однаково помилитися під час запису й читання.</summary>
public class SaveTests
{
    private const int RasterDpi = 150;

    public static TheoryData<string> Documents => [.. TestPdf.Documents.Keys];

    [Theory, MemberData(nameof(Documents))]
    public void Stamps_are_placed_where_the_user_put_them(string name)
    {
        byte[] source = TestPdf.Documents[name]();
        List<Stamp> stamps = [TestSignature.Stamp(), TestSignature.Stamp(x: 200, y: 300, angle: 30), TestSignature.Stamp(x: 150, y: 420, angle: -90)];

        using var before = OpenOwn(source, name);
        using var after = Open(Save(source, name, stamps, 0), name);
        Page page = after.GetPage(1);

        IPdfImage[] images = StampImages(page);
        Assert.Equal(stamps.Count, images.Length);
        Assert.Equal(before.PageSizes[0].Width, page.Width, 0.5);
        Assert.Equal(before.PageSizes[0].Height, page.Height, 0.5);
        for (int i = 0; i < stamps.Count; i++)
        {
            // PdfPig рахує від нижнього лівого кута видимої сторінки, Stamp — від верхнього.
            var center = images[i].BoundingBox.Centroid;
            Assert.Equal(stamps[i].Center.X, center.X, 0.5);
            Assert.Equal(page.Height - stamps[i].Center.Y, center.Y, 0.5);
            Assert.Equal(stamps[i].Rect.Width, images[i].BoundingBox.Width, 0.5);
            Assert.Equal(stamps[i].Rect.Height, images[i].BoundingBox.Height, 0.5);
        }
    }

    [Theory, MemberData(nameof(Documents))]
    public void Only_the_area_under_the_stamp_changes(string name)
    {
        byte[] source = TestPdf.Documents[name]();
        Stamp stamp = TestSignature.Stamp(x: 150, y: 200, angle: 20);

        using var before = OpenOwn(source, name);
        using var after = OpenOwn(Save(source, name, [stamp], 0), name);

        (int inside, int outside) = CountChanges(before, after, stamp);
        Assert.True(inside > 100, $"Підпису майже не видно: змінилося {inside} пікселів");
        Assert.Equal(0, outside);
    }

    [Theory, MemberData(nameof(Documents))]
    public void Raster_mode_leaves_one_image_without_mask(string name)
    {
        byte[] source = TestPdf.Documents[name]();

        using var after = Open(Save(source, name, [TestSignature.Stamp(), TestSignature.Stamp(x: 200, y: 300, angle: 30)], RasterDpi), name);
        Page page = after.GetPage(1);

        IPdfImage image = Assert.Single(page.GetImages());
        Assert.False(HasMask(image));
        Assert.Empty(page.Letters);
        Assert.Equal(page.Width, image.BoundingBox.Width, 0.5);
        Assert.Equal(page.Height, image.BoundingBox.Height, 0.5);
    }

    [Theory, MemberData(nameof(Documents))]
    public void Raster_mode_shows_the_stamp(string name)
    {
        byte[] source = TestPdf.Documents[name]();
        Stamp stamp = TestSignature.Stamp(x: 150, y: 200, angle: 20);

        using var plain = OpenOwn(Save(source, name, [stamp], 0), name);
        using var raster = OpenOwn(Save(source, name, [stamp], RasterDpi), name);

        Assert.True(MeanDifference(plain, raster) < 4, "Растрова сторінка відрізняється від звичайної");
    }

    [Theory, InlineData(0), InlineData(RasterDpi)]
    public void Pages_without_stamps_are_not_touched(int rasterDpi)
    {
        const string Name = "три сторінки";
        byte[] source = TestPdf.Documents[Name]();

        using var after = Open(Save(source, Name, [TestSignature.Stamp(page: 0), TestSignature.Stamp(page: 2)], rasterDpi), Name);

        Assert.Equal(3, after.NumberOfPages);
        Assert.Single(after.GetPage(1).GetImages());
        Assert.Empty(after.GetPage(2).GetImages());
        Assert.Single(after.GetPage(3).GetImages());
        Assert.Equal(TestPdf.Text, after.GetPage(2).Text);
    }

    [Fact]
    public void Text_stays_selectable_in_normal_mode()
    {
        using var after = Open(Save(TestPdf.Build(), "звичайний", [TestSignature.Stamp()], 0), "звичайний");
        Assert.Equal(TestPdf.Text, after.GetPage(1).Text);
    }

    [Fact]
    public void Viewing_a_form_does_not_leak_into_the_saved_file()
    {
        byte[] source = TestPdf.Documents["форма"]();
        using var document = new PdfDoc(source, null);
        document.Render(0, 300, 400).Dispose();     // вливає поля у вміст, але лише в пам'яті

        using var after = PdfDocument.Open(document.SaveWithStamps([TestSignature.Stamp()], 0));

        Assert.True(after.TryGetForm(out var form));
        Assert.Single(form.Fields);
    }

    [Theory, InlineData(0), InlineData(RasterDpi)]
    public void Source_bytes_stay_intact(int rasterDpi)
    {
        byte[] source = TestPdf.Build(), copy = [.. source];
        Save(source, "звичайний", [TestSignature.Stamp()], rasterDpi);
        Assert.Equal(copy, source);
    }

    [Fact]
    public void Saved_file_keeps_its_password()
    {
        byte[] saved = Save(TestPdf.Documents["пароль"](), "пароль", [TestSignature.Stamp()], 0);
        Assert.Throws<PdfPasswordException>(() => new PdfDoc(saved, null));
    }

    [Theory, InlineData(null), InlineData("wrong")]
    public void Wrong_password_is_reported(string password)
    {
        Assert.Throws<PdfPasswordException>(() => new PdfDoc(TestPdf.Build(password: TestPdf.Password), password));
    }

    [Fact]
    public void Damaged_file_is_reported()
    {
        Assert.Throws<InvalidDataException>(() => new PdfDoc("not a pdf"u8.ToArray(), null));
    }

    private static byte[] Save(byte[] source, string name, List<Stamp> stamps, int rasterDpi)
    {
        using var document = OpenOwn(source, name);
        return document.SaveWithStamps(stamps, rasterDpi);
    }

    private static PdfDoc OpenOwn(byte[] data, string name) => new(data, TestPdf.PasswordFor(name));

    private static PdfDocument Open(byte[] data, string name) =>
        PdfDocument.Open(data, new ParsingOptions { Password = TestPdf.PasswordFor(name) ?? "" });

    private static bool HasMask(IPdfImage image) => image.ImageDictionary.ContainsKey(NameToken.Smask);

    /// <summary>Підписи мають прозорість, тобто SMask; зображення самого скану — ні.</summary>
    private static IPdfImage[] StampImages(Page page) => [.. page.GetImages().Where(HasMask)];

    private static (int Inside, int Outside) CountChanges(PdfDoc before, PdfDoc after, Stamp stamp)
    {
        (byte[] first, byte[] second, int width) = RenderBoth(before, after);
        RectangleF area = RectangleF.Inflate(stamp.Bounds, 2, 2);
        int inside = 0, outside = 0;
        for (int i = 0; i < first.Length; i += 4)
        {
            if (first[i] == second[i] && first[i + 1] == second[i + 1] && first[i + 2] == second[i + 2]) continue;
            if (area.Contains(i / 4 % width, i / 4 / width)) inside++; else outside++;
        }
        return (inside, outside);
    }

    private static double MeanDifference(PdfDoc before, PdfDoc after)
    {
        (byte[] first, byte[] second, _) = RenderBoth(before, after);
        return first.Zip(second, (a, b) => Math.Abs(a - b)).Average() * 4 / 3;     // четвертий байт не використовується
    }

    /// <summary>Рендер першої сторінки: один піксель на пункт.</summary>
    private static (byte[] First, byte[] Second, int Width) RenderBoth(PdfDoc before, PdfDoc after)
    {
        int width = (int)before.PageSizes[0].Width, height = (int)before.PageSizes[0].Height;
        using Bitmap first = before.Render(0, width, height), second = after.Render(0, width, height);
        return (Pixels.Read(first, PixelFormat.Format32bppRgb), Pixels.Read(second, PixelFormat.Format32bppRgb), width);
    }
}
