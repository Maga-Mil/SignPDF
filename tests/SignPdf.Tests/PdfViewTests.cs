using System.Drawing;
using System.Windows.Forms;
using Xunit;

namespace SignPdf.Tests;

/// <summary>Розміщення підписів мишею, без показу вікна.</summary>
public sealed class PdfViewTests : IDisposable
{
    private readonly PdfDoc _document = new(TestPdf.Build(pages: 2), null);
    private readonly MouseView _view = new() { Size = new Size(900, 800) };

    public PdfViewTests()
    {
        _view.SetDocument(_document, false);
    }

    public void Dispose()
    {
        _view.Dispose();
        _document.Dispose();
    }

    [Fact]
    public void Click_places_the_armed_signature_under_the_cursor()
    {
        Stamp stamp = Place(450, 300);

        Assert.Equal(0, stamp.Page);
        Assert.Equal(40 * Units.PointsPerMm, stamp.Rect.Width, 0.01);
        Assert.Equal(stamp.Rect.Width * 0.4, stamp.Rect.Height, 0.01);
        Assert.Equal(_document.PageSizes[0].Width / 2, stamp.Center.X, 15f);     // сторінка стоїть по центру вікна, без смуги прокручування
        Assert.Null(_view.Armed);
    }

    [Fact]
    public void Click_outside_the_page_places_nothing()
    {
        _view.Armed = TestSignature.Create();
        _view.PressMouse(MouseButtons.Left, 1, 1);
        Assert.Empty(_view.Stamps);
        Assert.NotNull(_view.Armed);
    }

    [Fact]
    public void Right_click_drops_the_armed_signature()
    {
        _view.Armed = TestSignature.Create();
        _view.PressMouse(MouseButtons.Right, 450, 300);
        Assert.Null(_view.Armed);
        Assert.Empty(_view.Stamps);
    }

    [Fact]
    public void Dragging_moves_the_stamp_without_resizing()
    {
        Stamp stamp = Place(450, 300);
        RectangleF start = stamp.Rect;
        float pixelsPerPoint = _view.ZoomPercent / 100f * Units.ScreenDpi / Units.PointsPerInch;

        _view.PressMouse(MouseButtons.Left, 450, 300);
        _view.MoveMouse(480, 360);
        _view.ReleaseMouse();

        Assert.Equal(start.X + 30 / pixelsPerPoint, stamp.Rect.X, 0.5);
        Assert.Equal(start.Y + 60 / pixelsPerPoint, stamp.Rect.Y, 0.5);
        Assert.Equal(start.Size, stamp.Rect.Size);
    }

    [Fact]
    public void Arrows_nudge_and_undo_removes_the_last_stamp()
    {
        Stamp stamp = Place(450, 300);
        float x = stamp.Rect.X;

        Assert.True(_view.Nudge(Keys.Right));
        Assert.Equal(x + 1, stamp.Rect.X, 0.01);
        _view.UndoLast();
        Assert.Empty(_view.Stamps);
        Assert.False(_view.Nudge(Keys.Right));
    }

    [Theory, InlineData(1000f, 500), InlineData(0.0001f, 20)]
    public void Zoom_stays_within_limits(float factor, int expectedPercent)
    {
        _view.ZoomBy(factor);
        Assert.Equal(expectedPercent, _view.ZoomPercent);
    }

    [Theory, InlineData(0), InlineData(90), InlineData(37)]
    public void Rotation_keeps_the_center_and_size(float angle)
    {
        Stamp stamp = TestSignature.Stamp(angle: angle);
        PointF[] corners = stamp.Corners;

        Assert.Equal(stamp.Center.X, (corners[0].X + corners[2].X) / 2, 0.01);
        Assert.Equal(stamp.Center.Y, (corners[0].Y + corners[2].Y) / 2, 0.01);
        Assert.Equal(stamp.Rect.Width, Math.Sqrt(Math.Pow(corners[1].X - corners[0].X, 2) + Math.Pow(corners[1].Y - corners[0].Y, 2)), 0.01);
    }

    private Stamp Place(int x, int y)
    {
        _view.Armed = TestSignature.Create();
        _view.PressMouse(MouseButtons.Left, x, y);
        _view.ReleaseMouse();
        return Assert.Single(_view.Stamps);
    }

    /// <summary>Відкриває для тестів захищені обробники миші.</summary>
    private sealed class MouseView() : PdfView(Units.ScreenDpi)
    {
        public void PressMouse(MouseButtons button, int x, int y) => OnMouseDown(new MouseEventArgs(button, 1, x, y, 0));
        public void MoveMouse(int x, int y) => OnMouseMove(new MouseEventArgs(MouseButtons.Left, 0, x, y, 0));
        public void ReleaseMouse() => OnMouseUp(new MouseEventArgs(MouseButtons.Left, 1, 0, 0, 0));
    }
}
