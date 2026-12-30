using System.Drawing;
using Xunit;

namespace SignPdf.Tests;

public class LibraryTests
{
    [Fact]
    public void Tests_do_not_use_the_real_data_folder()
    {
        Assert.Equal(TestSetup.Folder, Settings.Root);
        Assert.StartsWith(TestSetup.Folder, Library.Folder);
    }

    [Fact]
    public void Adding_removes_white_background_and_margins()
    {
        var library = new Library();
        library.Load();

        using Bitmap image = Library.ReadImage(library.Add(TestSignature.OpaqueFile("photo"), true));

        Assert.True(Library.HasTransparency(image));
        Assert.InRange(image.Width, 154, 162);      // еліпс 150×70 і лінія завтовшки 8
        Assert.InRange(image.Height, 74, 82);
        Assert.Equal(0, image.GetPixel(image.Width / 2, image.Height / 2).A);
    }

    [Fact]
    public void Adding_the_same_name_twice_keeps_both()
    {
        var library = new Library();
        library.Load();
        string source = TestSignature.OpaqueFile("twice");

        Assert.Equal("twice.png", Path.GetFileName(library.Add(source, false)));
        Assert.Equal("twice (2).png", Path.GetFileName(library.Add(source, false)));
    }

    [Fact]
    public void Blank_image_is_rejected()
    {
        var library = new Library();
        library.Load();
        Assert.Throws<InvalidDataException>(() => library.Add(TestSignature.OpaqueFile("blank", blank: true), true));
    }

    [Theory]
    [InlineData(72, 100)]       // 100 пт = 100 пікселів за 72 dpi
    [InlineData(144, 200)]
    [InlineData(2000, 400)]     // ніколи не збільшує
    [InlineData(0, 400)]        // 0 — без зменшення
    public void Signature_is_only_ever_downscaled(int dpi, int expectedWidth)
    {
        using Bitmap result = Library.ForDpi(TestSignature.Create().Image, 100, dpi);
        Assert.Equal(expectedWidth, result.Width);
        Assert.Equal(expectedWidth * 160 / 400, result.Height);
    }

    [Theory]
    [InlineData(200, false, 0)]
    [InlineData(200, true, 200)]
    [InlineData(600, true, 300)]
    [InlineData(0, true, 300)]
    public void Raster_dpi_follows_the_chosen_quality(int dpi, bool rasterize, int expected)
    {
        try
        {
            Library.Dpi = dpi;
            Library.Rasterize = rasterize;
            Assert.Equal(expected, Library.RasterDpi);
        }
        finally
        {
            Settings.Set("app.dpi", null);
            Library.Rasterize = false;
        }
    }

    [Fact]
    public void Settings_split_keys_with_equals_sign_correctly()
    {
        Assert.Equal(@"C:\a=b\c", Settings.Get("dir.test", ""));
        Assert.Equal("55.5", Settings.Get("width.Підпис=синій", ""));
    }
}
