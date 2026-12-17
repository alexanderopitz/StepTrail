using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using StepTrail.Models;
using StepTrail.Services;
using StepTrail.ViewModels;

namespace StepTrail.Views;

/// <summary>
/// Zeichenfläche des Bildeditors. Zeigt Screenshot, Anmerkungen, Markierung und Zuschnitt
/// und setzt Mausaktionen in Modelländerungen um. Gezeichnet wird direkt mit <see cref="DrawingContext"/>
/// in Bildpixel-Koordinaten (über eine Skalierungstransformation) – das hält Editor und Export deckungsgleich.
/// DataContext muss ein <see cref="ImageEditorViewModel"/> sein.
/// </summary>
public sealed class ImageEditorSurface : FrameworkElement
{
    private const double HandleSize = 10;    // in DIP, unabhängig vom Zoom
    private const double HitTolerance = 6;   // in DIP
    private const double ImageMargin = 16;

    private static readonly object CropTarget = new();
    private static readonly Typeface TextFace = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Brush ShadowBrush = Freeze(new SolidColorBrush(Color.FromArgb(50, 0, 0, 0)));
    private static readonly Brush CropShade = Freeze(new SolidColorBrush(Color.FromArgb(150, 20, 20, 20)));
    private static readonly Brush HaloBrush = Freeze(new SolidColorBrush(Color.FromArgb(200, 255, 255, 255)));
    private static readonly Brush TextBackground = Freeze(new SolidColorBrush(Color.FromArgb(235, 255, 255, 255)));
    private static readonly Brush HandleFill = Brushes.White;
    private static readonly Pen HandlePen = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0x1A, 0x73, 0xE8)), 1.5));
    private static readonly Pen SelectionPen = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0x1A, 0x73, 0xE8)), 1) { DashStyle = DashStyles.Dash });

    private enum DragMode { None, Move, Resize, Create, CropNew, CropResize }

    private ImageEditorViewModel? _vm;
    private double _scale = 1, _offsetX, _offsetY;

    private DragMode _drag;
    private object? _dragTarget;
    private Point _dragStart;
    private int _handle;
    private (double X, double Y, double W, double H) _origin;
    private Rect? _cropDraft;

    // Verpixelung ist rechenintensiv – Ergebnis je Bild und Bereich zwischenspeichern.
    private readonly Dictionary<(int Image, int X, int Y, int W, int H), Drawing> _pixelCache = new();

    public ImageEditorSurface()
    {
        Focusable = true;
        FocusVisualStyle = null;
        ClipToBounds = true;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_vm is not null) _vm.Invalidated -= OnInvalidated;
        _vm = e.NewValue as ImageEditorViewModel;
        if (_vm is not null) _vm.Invalidated += OnInvalidated;
        InvalidateVisual();
    }

    private void OnInvalidated(object? sender, EventArgs e) => InvalidateVisual();

    // ================================================================ Koordinaten

    private void UpdateTransform(BitmapSource image)
    {
        double w = image.PixelWidth, h = image.PixelHeight;
        double availableW = Math.Max(1, ActualWidth - 2 * ImageMargin);
        double availableH = Math.Max(1, ActualHeight - 2 * ImageMargin);
        // Einpassen, aber nie größer als 1 Bildpixel = 1 Bildschirmpixel (sonst unscharf).
        double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        _scale = Math.Min(Math.Min(availableW / w, availableH / h), 1.0 / dpi);
        _offsetX = Math.Round((ActualWidth - w * _scale) / 2);
        _offsetY = Math.Round((ActualHeight - h * _scale) / 2);
    }

    private Point ToImage(Point view) => new((view.X - _offsetX) / _scale, (view.Y - _offsetY) / _scale);
    private Point ToView(double x, double y) => new(x * _scale + _offsetX, y * _scale + _offsetY);
    private double Tolerance => HitTolerance / _scale;

    // ================================================================ Zeichnen

    protected override void OnRender(DrawingContext dc)
    {
        // Transparenter Hintergrund, damit die ganze Fläche Mausereignisse bekommt.
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));

        if (_vm?.Step is not { } step || _vm.Image is not { } image) return;
        UpdateTransform(image);

        var imageRect = new Rect(0, 0, image.PixelWidth, image.PixelHeight);
        dc.DrawRectangle(ShadowBrush, null, new Rect(_offsetX + 3, _offsetY + 3, imageRect.Width * _scale, imageRect.Height * _scale));

        dc.PushTransform(new MatrixTransform(_scale, 0, 0, _scale, _offsetX, _offsetY));
        dc.DrawImage(image, imageRect);

        foreach (var a in step.Annotations)
        {
            if (a.Kind == AnnotationKind.Pixelate) DrawPixelate(dc, image, a);
            else if (a.Kind == AnnotationKind.Blackout) DrawBlackout(dc, image, a);
        }
        foreach (var a in step.Annotations)
        {
            switch (a.Kind)
            {
                case AnnotationKind.Rectangle: DrawRectangle(dc, a); break;
                case AnnotationKind.Arrow: DrawArrow(dc, a); break;
                case AnnotationKind.Text: DrawText(dc, a); break;
            }
        }
        if (step.Marker is { } marker) DrawMarker(dc, marker, step.Kind, step.ClickPoint);

        DrawCrop(dc, step, imageRect);
        dc.Pop();

        DrawSelection(dc, step);
    }

    private void DrawPixelate(DrawingContext dc, BitmapSource image, Annotation a)
    {
        var r = AnnotationGeometry.ClipToImage(a.X, a.Y, a.Width, a.Height, image.PixelWidth, image.PixelHeight);
        if (r is null) return;

        var key = (RuntimeHelpers.GetHashCode(image), r.X, r.Y, r.Width, r.Height);
        if (!_pixelCache.TryGetValue(key, out var drawing))
        {
            int stride = r.Width * 4;
            var buffer = new byte[stride * r.Height];
            image.CopyPixels(new Int32Rect(r.X, r.Y, r.Width, r.Height), buffer, stride, 0);

            var group = new DrawingGroup();
            RenderOptions.SetEdgeMode(group, EdgeMode.Aliased); // keine Haarlinien zwischen den Blöcken
            using (var gc = group.Open())
            {
                foreach (var b in Pixelator.Compute(buffer, stride, r.Width, r.Height))
                    gc.DrawRectangle(new SolidColorBrush(Color.FromRgb(b.R, b.G, b.B)), null,
                        new Rect(r.X + b.X, r.Y + b.Y, b.Width, b.Height));
            }
            group.Freeze();
            if (_pixelCache.Count > 64) _pixelCache.Clear();
            _pixelCache[key] = drawing = group;
        }
        dc.DrawDrawing(drawing);
    }

    private static void DrawBlackout(DrawingContext dc, BitmapSource image, Annotation a)
    {
        var r = AnnotationGeometry.ClipToImage(a.X, a.Y, a.Width, a.Height, image.PixelWidth, image.PixelHeight);
        if (r is null) return;
        var color = ToColor(a.Color, Colors.Black);
        color.A = 255;
        dc.DrawRectangle(new SolidColorBrush(color), null, new Rect(r.X, r.Y, r.Width, r.Height));
    }

    private static void DrawRectangle(DrawingContext dc, Annotation a)
    {
        var rect = NormalizedRect(a.X, a.Y, a.Width, a.Height);
        double t = Math.Max(1, a.Thickness);
        dc.DrawRectangle(null, new Pen(HaloBrush, t + 3) { LineJoin = PenLineJoin.Round }, rect);
        dc.DrawRectangle(null, new Pen(new SolidColorBrush(ToColor(a.Color, Colors.Red)), t) { LineJoin = PenLineJoin.Round }, rect);
    }

    private static void DrawArrow(DrawingContext dc, Annotation a)
    {
        var s = AnnotationGeometry.Arrow(a);
        double t = Math.Max(1, a.Thickness);
        var brush = new SolidColorBrush(ToColor(a.Color, Colors.Red));

        var head = new StreamGeometry();
        using (var ctx = head.Open())
        {
            ctx.BeginFigure(new Point(s.TipX, s.TipY), isFilled: true, isClosed: true);
            ctx.LineTo(new Point(s.LeftX, s.LeftY), true, false);
            ctx.LineTo(new Point(s.RightX, s.RightY), true, false);
        }
        head.Freeze();

        var start = new Point(s.StartX, s.StartY);
        var lineEnd = new Point(s.LineEndX, s.LineEndY);
        var halo = new Pen(HaloBrush, t + 3) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        dc.DrawLine(halo, start, lineEnd);
        dc.DrawGeometry(null, halo, head);
        dc.DrawLine(new Pen(brush, t) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Flat }, start, lineEnd);
        dc.DrawGeometry(brush, null, head);
    }

    private static FormattedText MakeText(Annotation a, Brush brush) =>
        new(a.Text ?? string.Empty, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, TextFace,
            Math.Max(6, a.FontSize), brush, 1.0);

    private static Rect TextBounds(Annotation a)
    {
        var text = MakeText(a, Brushes.Black);
        double pad = AnnotationGeometry.TextPadding(a.FontSize);
        return new Rect(a.X, a.Y, text.WidthIncludingTrailingWhitespace + 2 * pad, text.Height + 2 * pad);
    }

    private static void DrawText(DrawingContext dc, Annotation a)
    {
        if (string.IsNullOrEmpty(a.Text)) return;
        var brush = new SolidColorBrush(ToColor(a.Color, Colors.Red));
        var text = MakeText(a, brush);
        double pad = AnnotationGeometry.TextPadding(a.FontSize);
        var box = new Rect(a.X, a.Y, text.WidthIncludingTrailingWhitespace + 2 * pad, text.Height + 2 * pad);
        dc.DrawRectangle(TextBackground, new Pen(brush, Math.Max(2, a.FontSize / 14)), box);
        dc.DrawText(text, new Point(a.X + pad, a.Y + pad));
    }

    /// <summary>Entspricht <see cref="MarkerRenderer.Draw"/> (GDI+).</summary>
    private static void DrawMarker(DrawingContext dc, MarkerData m, StepKind kind, PixelPoint? click)
    {
        var color = ToColor(m.Color, Color.FromRgb(0xE5, 0x39, 0x35));
        var brush = new SolidColorBrush(color);
        double t = Math.Max(1, m.Thickness);
        var rect = new Rect(m.X, m.Y, Math.Max(0, m.Width), Math.Max(0, m.Height));
        var halo = new Pen(HaloBrush, t + 3);
        var pen = new Pen(brush, t);

        void Shape(Pen p, Rect r)
        {
            if (m.Shape == MarkerShape.Circle)
                dc.DrawEllipse(null, p, new Point(r.X + r.Width / 2, r.Y + r.Height / 2), r.Width / 2, r.Height / 2);
            else
                dc.DrawRectangle(null, p, r);
        }

        Shape(halo, rect);
        Shape(pen, rect);

        if (kind == StepKind.DoubleClick)
        {
            double inset = t * 2.5;
            if (rect.Width > 2 * inset + 2 && rect.Height > 2 * inset + 2)
            {
                var inner = new Rect(rect.X + inset, rect.Y + inset, rect.Width - 2 * inset, rect.Height - 2 * inset);
                Shape(halo, inner);
                Shape(pen, inner);
            }
        }

        if (click is not null)
        {
            double r = Math.Max(3, t * 0.9);
            var dot = new SolidColorBrush(Color.FromArgb(220, color.R, color.G, color.B));
            dc.DrawEllipse(dot, null, new Point(click.X, click.Y), r, r);

            if (kind == StepKind.RightClick)
            {
                var text = new FormattedText("R", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
                    Math.Max(9, t * 3), brush, 1.0);
                dc.DrawText(text, new Point(rect.Right + 2, rect.Top - 2));
            }
        }
    }

    private void DrawCrop(DrawingContext dc, StepData step, Rect imageRect)
    {
        Rect? crop = _cropDraft ?? (step.Crop is { } c ? new Rect(c.X, c.Y, c.Width, c.Height) : null);
        if (crop is not { } r || r.Width < 1 || r.Height < 1) return;

        var outside = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(imageRect), new RectangleGeometry(r));
        dc.DrawGeometry(CropShade, null, outside);
        dc.DrawRectangle(null, new Pen(Brushes.White, 2 / _scale) { DashStyle = new DashStyle([4, 3], 0) }, r);
    }

    private void DrawSelection(DrawingContext dc, StepData step)
    {
        object? target = SelectedObject();
        if (_vm!.Tool == EditorTool.Crop && step.Crop is not null && _cropDraft is null) target = CropTarget;
        if (target is null) return;

        if (target is Annotation { Kind: not AnnotationKind.Arrow } a)
        {
            var bounds = a.Kind == AnnotationKind.Text ? TextBounds(a) : NormalizedRect(a.X, a.Y, a.Width, a.Height);
            var tl = ToView(bounds.X, bounds.Y);
            var br = ToView(bounds.Right, bounds.Bottom);
            dc.DrawRectangle(null, SelectionPen, new Rect(tl, br));
        }

        double half = HandleSize / 2;
        foreach (var h in Handles(target))
        {
            var v = ToView(h.X, h.Y);
            dc.DrawRectangle(HandleFill, HandlePen, new Rect(v.X - half, v.Y - half, HandleSize, HandleSize));
        }
    }

    // ================================================================ Treffer & Griffe

    private object? SelectedObject() =>
        (object?)_vm?.SelectedAnnotation ?? (_vm?.IsMarkerSelected == true ? _vm.Step?.Marker : null);

    private object? HitTestItem(Point p)
    {
        var step = _vm!.Step!;
        double tol = Tolerance;
        for (int i = step.Annotations.Count - 1; i >= 0; i--)
            if (Hit(step.Annotations[i], p, tol)) return step.Annotations[i];
        if (step.Marker is { } m && HitMarker(m, p, tol)) return m;
        return null;
    }

    private static bool Hit(Annotation a, Point p, double tol)
    {
        switch (a.Kind)
        {
            case AnnotationKind.Arrow:
                return DistanceToSegment(p, new Point(a.X, a.Y), new Point(a.X + a.Width, a.Y + a.Height)) <= a.Thickness / 2 + tol;
            case AnnotationKind.Rectangle:
                return NearBorder(NormalizedRect(a.X, a.Y, a.Width, a.Height), p, a.Thickness / 2 + tol);
            case AnnotationKind.Text:
                var bounds = TextBounds(a);
                bounds.Inflate(tol, tol);
                return bounds.Contains(p);
            default:
                var rect = NormalizedRect(a.X, a.Y, a.Width, a.Height);
                rect.Inflate(tol, tol);
                return rect.Contains(p);
        }
    }

    private static bool HitMarker(MarkerData m, Point p, double tol)
    {
        var rect = NormalizedRect(m.X, m.Y, m.Width, m.Height);
        double reach = m.Thickness / 2 + tol;

        // Kleine Markierungen auch innen greifbar machen.
        if (Math.Max(rect.Width, rect.Height) < 90 && rect.Contains(p)) return true;

        if (m.Shape == MarkerShape.Rectangle) return NearBorder(rect, p, reach);

        double rx = rect.Width / 2, ry = rect.Height / 2;
        if (rx < 1 || ry < 1) return false;
        double dx = (p.X - (rect.X + rx)) / rx, dy = (p.Y - (rect.Y + ry)) / ry;
        double d = Math.Sqrt(dx * dx + dy * dy);
        return Math.Abs(d - 1) * Math.Min(rx, ry) <= reach;
    }

    private static bool NearBorder(Rect r, Point p, double reach)
    {
        var outer = r; outer.Inflate(reach, reach);
        if (!outer.Contains(p)) return false;
        var inner = r; inner.Inflate(-reach, -reach);
        return inner.IsEmpty || !inner.Contains(p);
    }

    private static double DistanceToSegment(Point p, Point a, Point b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y;
        double lengthSq = dx * dx + dy * dy;
        double t = lengthSq < 0.0001 ? 0 : Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / lengthSq, 0, 1);
        double x = a.X + t * dx - p.X, y = a.Y + t * dy - p.Y;
        return Math.Sqrt(x * x + y * y);
    }

    /// <summary>Griffpunkte in Bildkoordinaten. Rechtecke: Ecken im Uhrzeigersinn ab links oben; Pfeil: Start, Ende.</summary>
    private List<Point> Handles(object target)
    {
        if (target is Annotation { Kind: AnnotationKind.Arrow } arrow)
            return [new(arrow.X, arrow.Y), new(arrow.X + arrow.Width, arrow.Y + arrow.Height)];
        if (target is Annotation { Kind: AnnotationKind.Text })
            return [];

        var (x, y, w, h) = GetBox(target);
        var r = NormalizedRect(x, y, w, h);
        return [r.TopLeft, r.TopRight, r.BottomRight, r.BottomLeft];
    }

    private int HitHandle(object target, Point p)
    {
        double reach = (HandleSize / 2 + 3) / _scale;
        var handles = Handles(target);
        for (int i = 0; i < handles.Count; i++)
            if (Math.Abs(handles[i].X - p.X) <= reach && Math.Abs(handles[i].Y - p.Y) <= reach) return i;
        return -1;
    }

    private (double X, double Y, double W, double H) GetBox(object target) => target switch
    {
        Annotation a => (a.X, a.Y, a.Width, a.Height),
        MarkerData m => (m.X, m.Y, m.Width, m.Height),
        _ when ReferenceEquals(target, CropTarget) && _vm?.Step?.Crop is { } c => (c.X, c.Y, c.Width, c.Height),
        _ => (0, 0, 0, 0),
    };

    private void SetBox(object target, (double X, double Y, double W, double H) box, bool normalize)
    {
        if (normalize) box = AnnotationGeometry.Normalize(box.X, box.Y, box.W, box.H);
        switch (target)
        {
            case Annotation a:
                (a.X, a.Y, a.Width, a.Height) = box;
                break;
            case MarkerData m:
                (m.X, m.Y, m.Width, m.Height) = box;
                break;
            default:
                if (ReferenceEquals(target, CropTarget) && _vm?.Step is { } step && _vm.Image is { } image)
                {
                    var crop = AnnotationGeometry.ClipToImage(box.X, box.Y, box.W, box.H, image.PixelWidth, image.PixelHeight);
                    if (crop is { Width: >= 8, Height: >= 8 }) step.Crop = crop;
                }
                break;
        }
    }

    // ================================================================ Maus

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        var vm = _vm;
        if (vm?.Step is not { } step || vm.Image is null || !IsEnabled) return;

        var p = ToImage(e.GetPosition(this));
        e.Handled = true;

        switch (vm.Tool)
        {
            case EditorTool.Select:
            {
                if (SelectedObject() is { } selected && (_handle = HitHandle(selected, p)) >= 0)
                {
                    StartDrag(DragMode.Resize, selected, p);
                    break;
                }

                var hit = HitTestItem(p);
                if (hit is Annotation a) vm.Select(a);
                else if (hit is MarkerData) vm.SelectMarker();
                else
                {
                    vm.ClearSelection();
                    break;
                }
                StartDrag(DragMode.Move, hit, p);
                break;
            }

            case EditorTool.Text:
            {
                vm.BeginEdit();
                var text = vm.AddAnnotation(AnnotationKind.Text, Math.Round(p.X), Math.Round(p.Y));
                vm.EndEdit();
                vm.FinishCreate(text);
                break;
            }

            case EditorTool.Crop:
                if (step.Crop is not null && (_handle = HitHandle(CropTarget, p)) >= 0)
                {
                    StartDrag(DragMode.CropResize, CropTarget, p);
                }
                else
                {
                    _drag = DragMode.CropNew;
                    _dragStart = p;
                    _cropDraft = new Rect(p, p);
                    CaptureMouse();
                }
                break;

            default:
            {
                var kind = vm.Tool switch
                {
                    EditorTool.Arrow => AnnotationKind.Arrow,
                    EditorTool.Rectangle => AnnotationKind.Rectangle,
                    EditorTool.Pixelate => AnnotationKind.Pixelate,
                    _ => AnnotationKind.Blackout,
                };
                vm.BeginEdit();
                var created = vm.AddAnnotation(kind, p.X, p.Y);
                _drag = DragMode.Create;
                _dragTarget = created;
                _dragStart = p;
                _origin = (p.X, p.Y, 0, 0);
                CaptureMouse();
                break;
            }
        }
        InvalidateVisual();
    }

    private void StartDrag(DragMode mode, object target, Point p)
    {
        _drag = mode;
        _dragTarget = target;
        _dragStart = p;
        _origin = GetBox(target);
        _vm!.BeginEdit();
        CaptureMouse();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_vm?.Step is null || _vm.Image is null) return;
        var p = ToImage(e.GetPosition(this));

        if (_drag == DragMode.None)
        {
            UpdateCursor(p);
            return;
        }

        double dx = p.X - _dragStart.X, dy = p.Y - _dragStart.Y;
        var o = _origin;

        switch (_drag)
        {
            case DragMode.Move:
                SetBox(_dragTarget!, (o.X + dx, o.Y + dy, o.W, o.H), normalize: false);
                break;

            case DragMode.Create:
                bool isArrow = _dragTarget is Annotation { Kind: AnnotationKind.Arrow };
                SetBox(_dragTarget!, (o.X, o.Y, p.X - o.X, p.Y - o.Y), normalize: !isArrow);
                break;

            case DragMode.Resize:
            case DragMode.CropResize:
                if (_dragTarget is Annotation { Kind: AnnotationKind.Arrow } arrow)
                {
                    if (_handle == 0)
                    {
                        double endX = o.X + o.W, endY = o.Y + o.H;
                        (arrow.X, arrow.Y, arrow.Width, arrow.Height) = (p.X, p.Y, endX - p.X, endY - p.Y);
                    }
                    else
                    {
                        (arrow.Width, arrow.Height) = (p.X - o.X, p.Y - o.Y);
                    }
                }
                else
                {
                    var r = NormalizedRect(o.X, o.Y, o.W, o.H);
                    Point[] corners = [r.TopLeft, r.TopRight, r.BottomRight, r.BottomLeft];
                    var fixedCorner = corners[(_handle + 2) % 4];
                    SetBox(_dragTarget!, (fixedCorner.X, fixedCorner.Y, p.X - fixedCorner.X, p.Y - fixedCorner.Y), normalize: true);
                }
                break;

            case DragMode.CropNew:
                _cropDraft = new Rect(_dragStart, p);
                break;
        }
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_drag != DragMode.None) FinishDrag();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (_drag != DragMode.None) FinishDrag();
    }

    private void FinishDrag()
    {
        var mode = _drag;
        var target = _dragTarget;
        _drag = DragMode.None; // vor ReleaseMouseCapture, das erneut LostMouseCapture auslöst
        _dragTarget = null;
        if (IsMouseCaptured) ReleaseMouseCapture();
        var vm = _vm!;

        switch (mode)
        {
            case DragMode.Create:
                var created = (Annotation)target!;
                bool tooSmall = Math.Abs(created.Width) * _scale < 5 && Math.Abs(created.Height) * _scale < 5;
                if (tooSmall) vm.RemoveAnnotation(created); // einfacher Klick ohne Ziehen: nichts anlegen
                vm.EndEdit();
                if (!tooSmall) vm.FinishCreate(created);
                break;

            case DragMode.CropNew:
                var draft = _cropDraft;
                _cropDraft = null;
                if (draft is { } d && d.Width * _scale >= 8 && d.Height * _scale >= 8 && vm.Image is { } image)
                    vm.SetCrop(AnnotationGeometry.ClipToImage(d.X, d.Y, d.Width, d.Height, image.PixelWidth, image.PixelHeight));
                break;

            default:
                vm.EndEdit();
                break;
        }
        InvalidateVisual();
    }

    private void UpdateCursor(Point p)
    {
        var vm = _vm!;
        if (vm.Tool is not (EditorTool.Select or EditorTool.Crop))
        {
            Cursor = Cursors.Cross;
            return;
        }

        object? target = vm.Tool == EditorTool.Crop ? (vm.Step!.Crop is not null ? CropTarget : null) : SelectedObject();
        int handle = target is null ? -1 : HitHandle(target, p);
        if (handle >= 0)
        {
            bool isArrow = target is Annotation { Kind: AnnotationKind.Arrow };
            Cursor = isArrow ? Cursors.SizeAll : handle % 2 == 0 ? Cursors.SizeNWSE : Cursors.SizeNESW;
            return;
        }

        Cursor = vm.Tool == EditorTool.Crop ? Cursors.Cross : HitTestItem(p) is not null ? Cursors.SizeAll : Cursors.Arrow;
    }

    // ================================================================ Tastatur

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var vm = _vm;
        if (vm is null || _drag != DragMode.None) return;

        double step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1;
        switch (e.Key)
        {
            case Key.Delete:
            case Key.Back:
                if (vm.DeleteSelectionCommand.CanExecute(null)) vm.DeleteSelectionCommand.Execute(null);
                break;
            case Key.Escape:
                vm.ClearSelection();
                vm.Tool = EditorTool.Select;
                break;
            case Key.Left: vm.Nudge(-step, 0); break;
            case Key.Right: vm.Nudge(step, 0); break;
            case Key.Up: vm.Nudge(0, -step); break;
            case Key.Down: vm.Nudge(0, step); break;
            default: return;
        }
        e.Handled = true;
    }

    // ================================================================ Helfer

    private static Rect NormalizedRect(double x, double y, double w, double h)
    {
        var (nx, ny, nw, nh) = AnnotationGeometry.Normalize(x, y, w, h);
        return new Rect(nx, ny, nw, nh);
    }

    private static Color ToColor(string? value, Color fallback)
    {
        var c = MarkerRenderer.ParseColor(value, System.Drawing.Color.FromArgb(fallback.A, fallback.R, fallback.G, fallback.B));
        return Color.FromArgb(c.A, c.R, c.G, c.B);
    }

    private static T Freeze<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
