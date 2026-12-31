using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace SignPdf;

/// <summary>Перегляд PDF суцільною стрічкою + розміщення підписів.</summary>
class PdfView : ScrollableControl
{
    public readonly List<Stamp> Stamps = [];

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Signature? Armed
    {
        get => _armed;
        set
        {
            if (_armed == value) return;
            _armed = value;
            _armedAngle = 0;
            if (_armed != null) _selected = null;
            Cursor = _armed != null ? Cursors.Cross : Cursors.Default;
            Invalidate();
            ArmedChanged(this, EventArgs.Empty);
        }
    }

    /// <summary>Роздільність оригіналу активного підпису (у руці або виділеного) за його розміру на сторінці; 0 — немає активного.</summary>
    public int ActiveSourceDpi
    {
        get
        {
            if (_armed != null) return (int)Math.Round(_armed.Image.Width / (_armed.WidthMm / Units.MmPerInch));
            if (_selected != null) return (int)Math.Round(_selected.Signature.Image.Width / (_selected.Rect.Width / Units.PointsPerInch));
            return 0;
        }
    }

    public int PageCount => _doc == null ? 0 : _doc.PageSizes.Length;

    public int CurrentPage
    {
        get
        {
            int mid = -AutoScrollPosition.Y + ClientSize.Height / 2;
            for (int i = 0; i < _layout.Length; i++) if (mid < _layout[i].Bottom + Gap) return i;
            return Math.Max(0, _layout.Length - 1);
        }
    }

    public int ZoomPercent => (int)Math.Round(_zoom * Units.PointsPerInch / _dpi * 100);

    public PdfView(float dpi)
    {
        _dpi = dpi;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint
            | ControlStyles.Selectable | ControlStyles.ResizeRedraw, true);
        AutoScroll = true;
        BackColor = Color.FromArgb(96, 100, 106);
        TabStop = true;
    }

    public void SetDocument(PdfDoc document, bool keepPosition)
    {
        Point pos = new(-AutoScrollPosition.X, -AutoScrollPosition.Y);
        _doc = document;
        Stamps.Clear();
        _selected = null;
        _drag = Drag.None;
        ClearCache();
        Relayout();
        AutoScrollPosition = keepPosition ? pos : Point.Empty;
        NotifyViewChanged();
    }

    public void GoToPage(int page)
    {
        if (page < 0 || page >= _layout.Length) return;
        AutoScrollPosition = new Point(-AutoScrollPosition.X, _layout[page].Top - Gap);
        NotifyViewChanged();
    }

    public void FitWidth()
    {
        _fitWidth = true;
        Rezoom(_zoom, new Point(0, 0));
    }

    public void ZoomBy(float factor) => ZoomAt(factor, new Point(ClientSize.Width / 2, ClientSize.Height / 2));

    // ---------- клавіатура (викликає MainForm) ----------

    public void DeleteSelected()
    {
        if (_selected == null) return;
        Stamps.Remove(_selected);
        _selected = null;
        _drag = Drag.None;
        NotifyChanged();
    }

    public void UndoLast()
    {
        if (Stamps.Count == 0) return;
        _selected = Stamps[^1];
        DeleteSelected();
    }

    public void Cancel()
    {
        Armed = null;
        _selected = null;
        NotifyChanged();
    }

    public bool Nudge(Keys key)
    {
        if (_selected == null) return false;
        float dx = key == Keys.Left ? -1 : key == Keys.Right ? 1 : 0, dy = key == Keys.Up ? -1 : key == Keys.Down ? 1 : 0;
        _selected.Rect = new RectangleF(_selected.Rect.X + dx, _selected.Rect.Y + dy, _selected.Rect.Width, _selected.Rect.Height);
        NotifyChanged();
        return true;
    }

    // ---------- події ----------

    public event EventHandler Changed = delegate { };
    public event EventHandler ArmedChanged = delegate { };
    public event EventHandler ViewChanged = delegate { };

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (_doc == null) return;
        Relayout();
        NotifyViewChanged();
    }

    protected override void OnScroll(ScrollEventArgs se)
    {
        base.OnScroll(se);
        NotifyViewChanged();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics graphics = e.Graphics;
        if (_doc == null)
        {
            TextRenderer.DrawText(graphics, "Перетягніть сюди PDF або натисніть «Відкрити»", Font, ClientRectangle, Color.Gainsboro,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }
        var visible = new List<int>();
        for (int i = 0; i < _layout.Length; i++)
        {
            Rectangle rect = PageRect(i);
            if (rect.Bottom < 0 || rect.Top > ClientSize.Height) continue;
            visible.Add(i);
            if (!_cache.TryGetValue(i, out Bitmap? bitmap)) _cache[i] = bitmap = _doc.Render(i, rect.Width, rect.Height);
            graphics.DrawImageUnscaled(bitmap, rect.Location);
        }
        foreach (int cachedPage in new List<int>(_cache.Keys))
            if (visible.Count > 0 && (cachedPage < visible[0] - 2 || cachedPage > visible[^1] + 2))
            {
                _cache[cachedPage].Dispose();
                _cache.Remove(cachedPage);
            }

        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
        foreach (Stamp stamp in Stamps)
        {
            PointF[] corners = CornersOnScreen(stamp);
            DrawSignature(graphics, stamp.Signature, corners, 1);
            if (stamp == _selected) DrawFrame(graphics, stamp, corners);
        }
        if (_armed != null && PageAt(_mouse, false, out _) >= 0)
        {
            float width = _armed.WidthMm * Units.PointsPerMm * _zoom, height = width * _armed.Aspect;
            var ghost = new Stamp
            {
                Signature = _armed,
                Rect = new RectangleF(_mouse.X - width / 2, _mouse.Y - height / 2, width, height),
                Angle = _armedAngle
            };
            DrawSignature(graphics, _armed, ghost.Corners, 0.6f);
            if (_armedAngle != 0) DrawAngle(graphics, _armedAngle, new PointF(_mouse.X, ghost.Bounds.Top - Scaled(RotateHandleOffset)));
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (_doc == null) return;
        if (e.Button == MouseButtons.Right && _armed != null)
        {
            Armed = null;
            return;
        }
        if (e.Button == MouseButtons.Left && _armed != null)
        {
            PlaceStamp(e.Location);
            return;
        }
        Stamp? hit = HitTest(e.Location, out Drag part);
        _selected = hit;
        NotifyChanged();
        if (hit != null)
        {
            PointF pt = ToPt(hit.Page, e.Location);
            _grab = new PointF(pt.X - hit.Rect.X, pt.Y - hit.Rect.Y);
            if (e.Button == MouseButtons.Left) _drag = part;
            if (e.Button == MouseButtons.Right) ShowStampMenu(hit, e.Location);
        }
        else if (e.Button is MouseButtons.Left or MouseButtons.Middle) StartPan(e.Location);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        _mouse = e.Location;
        if (_doc == null) return;
        if (_drag == Drag.Pan)
        {
            AutoScrollPosition = new Point(_panScroll.X + _panStart.X - e.X, _panScroll.Y + _panStart.Y - e.Y);
            NotifyViewChanged();
        }
        else if (_drag == Drag.Move && _selected != null)
        {
            int page = PageAt(e.Location, true, out PointF pt);
            _selected.Page = page;
            _selected.Rect = new RectangleF(pt.X - _grab.X, pt.Y - _grab.Y, _selected.Rect.Width, _selected.Rect.Height);
            Invalidate();
        }
        else if (_drag == Drag.Resize && _selected != null)
        {
            // Лівий верхній кут лишається на місці, рахуємо в осях повернутого підпису.
            PointF anchor = _selected.Corners[0], pt = Stamp.Rotate(ToPt(_selected.Page, e.Location), anchor, -_selected.Angle);
            ResizeStamp(_selected, Math.Max(pt.X - anchor.X, (pt.Y - anchor.Y) / _selected.Signature.Aspect), false);
        }
        else if (_drag == Drag.Rotate && _selected != null)
        {
            PointF pt = ToPt(_selected.Page, e.Location), center = _selected.Center;
            float angle = (float)(Math.Atan2(pt.Y - center.Y, pt.X - center.X) * 180 / Math.PI) + 90;
            float step = (ModifierKeys & Keys.Shift) != 0 ? 15 : 0.5f;
            angle = (float)Math.Round(angle / step) * step;
            SetAngle(_selected, Math.Abs(angle) < 1 ? 0 : angle);     // біля нуля «прилипає»
        }
        else if (_armed != null) Invalidate();
        else
        {
            Stamp? hit = HitTest(e.Location, out Drag part);
            Cursor = hit == null ? Cursors.Default
                : part == Drag.Rotate ? Cursors.Hand
                : part == Drag.Resize ? Cursors.SizeNWSE
                : Cursors.SizeAll;
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_drag == Drag.Resize && _selected != null) Library.SaveWidth(_selected.Signature);
        if (_drag == Drag.Pan) Cursor = Cursors.Default;
        _drag = Drag.None;
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _mouse = new Point(-1, -1);
        Invalidate();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        float factor = e.Delta > 0 ? 1.1f : 1 / 1.1f;
        if ((ModifierKeys & (Keys.Control | Keys.Shift)) == (Keys.Control | Keys.Shift))
        {
            int direction = e.Delta > 0 ? 1 : -1;
            if (_armed != null)
            {
                _armedAngle = Normalize(_armedAngle + direction);
                Invalidate();
            }
            else if (_selected != null) SetAngle(_selected, _selected.Angle + direction);
            return;
        }
        if ((ModifierKeys & Keys.Control) != 0)
        {
            ZoomAt(factor, e.Location);
            return;
        }
        if ((ModifierKeys & Keys.Shift) != 0)
        {
            if (_armed != null)
            {
                _armed.WidthMm = Math.Clamp(_armed.WidthMm * factor, Signature.MinWidthMm, Signature.MaxWidthMm);
                Library.SaveWidth(_armed);
                NotifyChanged();
            }
            else if (_selected != null)
            {
                ResizeStamp(_selected, _selected.Rect.Width * factor, true);
                Library.SaveWidth(_selected.Signature);
            }
            return;
        }
        base.OnMouseWheel(e);
        NotifyViewChanged();
    }

    private enum Drag { None, Pan, Move, Resize, Rotate }

    private const float MinZoom = 0.2f, MaxZoom = 5f, MaxFitZoom = 1.6f;      // 1 — справжній розмір
    private const float RotateHandleOffset = 24, AngleLabelOffset = 26;       // над підписом, пікселів за масштабу 100 %

    private PdfDoc? _doc;
    private float _zoom = 1;                 // пікселів на пункт
    private bool _fitWidth = true;
    private readonly float _dpi;
    private Rectangle[] _layout = [];   // у координатах контенту
    private readonly Dictionary<int, Bitmap> _cache = [];
    private Stamp? _selected;
    private Signature? _armed;
    private float _armedAngle;     // поворот підпису «в руці», діє до вибору іншого
    private Point _mouse = new(-1, -1);
    private Drag _drag;
    private PointF _grab;          // зсув курсора відносно кута підпису, пт
    private Point _panStart, _panScroll;

    private int Gap => (int)Scaled(12);
    private float HandleSize => Scaled(9);

    /// <summary>Пікселі за масштабу 100 % → пікселі цього екрана.</summary>
    private float Scaled(float px) => px * _dpi / Units.ScreenDpi;

    /// <summary>Масштаб перегляду (1 — справжній розмір) → пікселів на пункт.</summary>
    private float ZoomFor(float scale) => scale * _dpi / Units.PointsPerInch;

    private void NotifyChanged()
    {
        Invalidate();
        Changed(this, EventArgs.Empty);
    }

    private void NotifyViewChanged()
    {
        Invalidate();
        ViewChanged(this, EventArgs.Empty);
    }

    private void ZoomAt(float factor, Point at)
    {
        if (_doc == null) return;
        _fitWidth = false;
        Rezoom(Math.Clamp(_zoom * factor, ZoomFor(MinZoom), ZoomFor(MaxZoom)), at);
    }

    private void Rezoom(float zoom, Point at)
    {
        if (_doc == null) return;
        int page = PageAt(at, true, out PointF pt);
        _zoom = zoom;
        ClearCache();
        Relayout();
        if (page >= 0)
            AutoScrollPosition = new Point((int)(_layout[page].X + pt.X * _zoom - at.X), (int)(_layout[page].Y + pt.Y * _zoom - at.Y));
        NotifyViewChanged();
    }

    private void ClearCache()
    {
        foreach (Bitmap bitmap in _cache.Values) bitmap.Dispose();
        _cache.Clear();
    }

    private void Relayout()
    {
        if (_doc == null)
        {
            _layout = [];
            AutoScrollMinSize = Size.Empty;
            return;
        }
        float maxW = 1;
        foreach (SizeF size in _doc.PageSizes) maxW = Math.Max(maxW, size.Width);
        if (_fitWidth)
        {
            float zoom = (Width - SystemInformation.VerticalScrollBarWidth - 2 * Gap - 2) / maxW;
            zoom = Math.Clamp(zoom, ZoomFor(MinZoom), ZoomFor(MaxFitZoom));
            if (Math.Abs(zoom - _zoom) > 0.0001f)
            {
                _zoom = zoom;
                ClearCache();
            }
        }
        int content = (int)(maxW * _zoom) + 2 * Gap;
        int width = Math.Max(content, Width - SystemInformation.VerticalScrollBarWidth - 2);
        _layout = new Rectangle[_doc.PageSizes.Length];
        int y = Gap;
        for (int i = 0; i < _layout.Length; i++)
        {
            int pageWidth = Math.Max(1, (int)(_doc.PageSizes[i].Width * _zoom)), pageHeight = Math.Max(1, (int)(_doc.PageSizes[i].Height * _zoom));
            _layout[i] = new Rectangle((width - pageWidth) / 2, y, pageWidth, pageHeight);
            y += pageHeight + Gap;
        }
        AutoScrollMinSize = new Size(content, y);
    }

    private Rectangle PageRect(int page)
    {
        Rectangle rect = _layout[page];
        rect.Offset(AutoScrollPosition);
        return rect;
    }

    private int PageAt(Point point, bool nearest, out PointF pt)
    {
        pt = PointF.Empty;
        int best = -1, bestDist = int.MaxValue;
        for (int i = 0; i < _layout.Length; i++)
        {
            Rectangle rect = PageRect(i);
            int dist = point.Y < rect.Top ? rect.Top - point.Y : point.Y >= rect.Bottom ? point.Y - rect.Bottom + 1 : 0;
            if (!nearest && !rect.Contains(point)) continue;
            if (dist < bestDist)
            {
                best = i;
                bestDist = dist;
            }
        }
        if (best >= 0) pt = ToPt(best, point);
        return best;
    }

    private PointF ToPt(int page, Point point)
    {
        Rectangle rect = PageRect(page);
        return new PointF((point.X - rect.X) / _zoom, (point.Y - rect.Y) / _zoom);
    }

    private PointF ToScreen(int page, PointF point)
    {
        Rectangle rect = PageRect(page);
        return new PointF(rect.X + point.X * _zoom, rect.Y + point.Y * _zoom);
    }

    private PointF[] CornersOnScreen(Stamp stamp)
    {
        PointF[] corners = stamp.Corners;
        for (int i = 0; i < 4; i++) corners[i] = ToScreen(stamp.Page, corners[i]);
        return corners;
    }

    /// <summary>Ручка повороту — над серединою верхнього краю.</summary>
    private PointF RotateHandle(Stamp stamp)
    {
        var top = new PointF(stamp.Center.X, stamp.Rect.Top - Scaled(RotateHandleOffset) / _zoom);
        return ToScreen(stamp.Page, Stamp.Rotate(top, stamp.Center, stamp.Angle));
    }

    // ---------- малювання ----------

    private void DrawFrame(Graphics graphics, Stamp stamp, PointF[] corners)
    {
        Color blue = Color.FromArgb(0, 120, 215);
        PointF rot = RotateHandle(stamp), top = new((corners[0].X + corners[1].X) / 2, (corners[0].Y + corners[1].Y) / 2);
        using (var dash = new Pen(blue))
        using (var line = new Pen(blue, 2))
        {
            dash.DashStyle = DashStyle.Dash;
            graphics.DrawPolygon(dash, corners);
            graphics.DrawLine(dash, top, rot);
            RectangleF resizeHandle = HandleAt(corners[2]), rotateHandle = HandleAt(rot);
            graphics.FillRectangle(Brushes.White, resizeHandle);
            graphics.DrawRectangle(line, resizeHandle.X, resizeHandle.Y, resizeHandle.Width, resizeHandle.Height);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.FillEllipse(Brushes.White, rotateHandle);
            graphics.DrawEllipse(line, rotateHandle);
            graphics.SmoothingMode = SmoothingMode.None;
        }
        if (stamp.Angle != 0) DrawAngle(graphics, stamp.Angle, new PointF(rot.X, rot.Y - Scaled(AngleLabelOffset)));
    }

    private void DrawAngle(Graphics graphics, float angle, PointF at)
    {
        string text = $"{angle:+0.#;−0.#;0}°";
        Size size = TextRenderer.MeasureText(graphics, text, Font);
        var rect = new Rectangle((int)at.X - size.Width / 2, (int)at.Y, size.Width, size.Height);
        graphics.FillRectangle(Brushes.White, rect);
        TextRenderer.DrawText(graphics, text, Font, rect, Color.FromArgb(0, 90, 170), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    private RectangleF HandleAt(PointF point) => new(point.X - HandleSize / 2, point.Y - HandleSize / 2, HandleSize, HandleSize);

    private static void DrawSignature(Graphics graphics, Signature signature, PointF[] corners, float opacity)
    {
        using var attr = new ImageAttributes();
        var matrix = new ColorMatrix
        {
            Matrix33 = opacity
        };
        attr.SetColorMatrix(matrix);
        graphics.DrawImage(signature.Image, [corners[0], corners[1], corners[3]],
            new RectangleF(0, 0, signature.Image.Width, signature.Image.Height), GraphicsUnit.Pixel, attr);
    }

    // ---------- миша ----------

    /// <summary>Ставить підпис «з руки» центром у точку й одразу починає його тягнути.</summary>
    private void PlaceStamp(Point location)
    {
        if (_doc == null || _armed == null) return;
        int page = PageAt(location, false, out PointF pt);
        if (page < 0) return;
        float width = Math.Min(_armed.WidthMm * Units.PointsPerMm, _doc.PageSizes[page].Width), height = width * _armed.Aspect;
        var stamp = new Stamp
        {
            Page = page,
            Signature = _armed,
            Rect = new RectangleF(pt.X - width / 2, pt.Y - height / 2, width, height),
            Angle = _armedAngle
        };
        Stamps.Add(stamp);
        if ((ModifierKeys & Keys.Control) == 0) Armed = null;   // Ctrl — ставити далі
        _selected = stamp;
        _drag = Drag.Move;
        _grab = new PointF(width / 2, height / 2);
        NotifyChanged();
    }

    private void ShowStampMenu(Stamp stamp, Point location)
    {
        var menu = new ContextMenuStrip();
        if (stamp.Angle != 0) menu.Items.Add("Вирівняти (0°)", null, (_, _) => SetAngle(stamp, 0));
        menu.Items.Add("Прибрати підпис", null, (_, _) => DeleteSelected());
        menu.Show(this, location);
    }

    private void StartPan(Point location)
    {
        _drag = Drag.Pan;
        _panStart = location;
        _panScroll = new Point(-AutoScrollPosition.X, -AutoScrollPosition.Y);
        Cursor = Cursors.SizeAll;
    }

    private Stamp? HitTest(Point point, out Drag part)
    {
        part = Drag.Move;
        if (_selected != null)
        {
            RectangleF resizeHandle = HandleAt(CornersOnScreen(_selected)[2]), rotateHandle = HandleAt(RotateHandle(_selected));
            resizeHandle.Inflate(4, 4);
            rotateHandle.Inflate(5, 5);
            if (rotateHandle.Contains(point))
            {
                part = Drag.Rotate;
                return _selected;
            }
            if (resizeHandle.Contains(point))
            {
                part = Drag.Resize;
                return _selected;
            }
        }
        for (int i = Stamps.Count - 1; i >= 0; i--)
        {
            Stamp stamp = Stamps[i];
            if (stamp.Rect.Contains(Stamp.Rotate(ToPt(stamp.Page, point), stamp.Center, -stamp.Angle))) return stamp;
        }
        return null;
    }

    private static float Normalize(float angle)
    {
        angle %= 360;
        return angle > 180 ? angle - 360 : angle <= -180 ? angle + 360 : angle;
    }

    private void SetAngle(Stamp stamp, float angle)
    {
        stamp.Angle = Normalize(angle);
        NotifyChanged();
    }

    private void ResizeStamp(Stamp stamp, float width, bool center)
    {
        width = Math.Clamp(width, Signature.MinWidthMm * Units.PointsPerMm, Signature.MaxWidthMm * Units.PointsPerMm);
        float height = width * stamp.Signature.Aspect;
        RectangleF rect = stamp.Rect;
        if (center) stamp.Rect = new RectangleF(rect.X + (rect.Width - width) / 2, rect.Y + (rect.Height - height) / 2, width, height);
        else
        {
            PointF anchor = stamp.Corners[0];
            PointF newCenter = Stamp.Rotate(new PointF(anchor.X + width / 2, anchor.Y + height / 2), anchor, stamp.Angle);
            stamp.Rect = new RectangleF(newCenter.X - width / 2, newCenter.Y - height / 2, width, height);
        }
        stamp.Signature.WidthMm = width / Units.PointsPerMm;
        NotifyChanged();
    }
}
