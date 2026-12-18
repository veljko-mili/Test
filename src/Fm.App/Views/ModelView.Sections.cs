using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using CommunityToolkit.Mvvm.ComponentModel;
using HelixToolkit.Wpf;

namespace Fm.App.Views;

/// <summary>A section plane: it removes the side its normal points to. Sections are not saved with the project.</summary>
public sealed partial class SectionPlane : ObservableObject
{
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private bool _isOn = true;

    public Point3D Origin { get; set; }
    /// <summary>Unit normal; the part of the model on this side is cut away.</summary>
    public Vector3D Normal { get; set; }

    internal ModelVisual3D Visual { get; } = new();
    internal Point3D[] Outline = Array.Empty<Point3D>();
    internal Point3D Center;
    internal ArrowVisual3D? ArrowOut, ArrowIn;

    internal event Action<SectionPlane>? OnOffChanged;
    partial void OnIsOnChanged(bool value) => OnOffChanged?.Invoke(this);
}

/// <summary>
/// Sections like in Revit: placed by clicking a surface (also a sloped one), moved with two small arrows that keep their
/// size on screen, several at once (only what is inside all of them is shown). The selected section is blue, others grey.
/// </summary>
public partial class ModelView
{
    private static readonly Color SectionBlue = Color.FromRgb(0x2F, 0x80, 0xFF);
    private static readonly Color SectionGrey = Color.FromRgb(0x8A, 0x93, 0x9E);
    private static readonly Color ArrowHover = Color.FromRgb(0xFF, 0x9F, 0x1C);
    private const double ArrowPixels = 34, ArrowGapPixels = 5, ArrowDiameterPixels = 9, EdgePickPixels = 6;

    private readonly ObservableCollection<SectionPlane> _sections = new();
    private SectionPlane? _activeSection;
    private int _sectionNumber;
    private bool _syncingSectionList;

    // Dragging an arrow
    private SectionPlane? _dragSection;
    private Point3D _dragOrigin;
    private double _dragStart;
    private ArrowVisual3D? _hoverArrow;

    // For tests
    internal IReadOnlyList<SectionPlane> Sections => _sections;
    internal SectionPlane? ActiveSection => _activeSection;
    internal bool IsPlacingSection => SectionButton.IsChecked == true;

    private void InitSections()
    {
        SectionList.ItemsSource = _sections;
        Viewport.CameraChanged += (_, _) => UpdateArrowSizes();
        Viewport.SizeChanged += (_, _) => UpdateArrowSizes();
        UpdateSectionListHint();
    }

    // ---------- Adding, removing, selecting ----------

    internal SectionPlane AddSection(Point3D origin, Vector3D normal)
    {
        normal.Normalize();
        var sec = new SectionPlane { Name = $"Section {++_sectionNumber}", Origin = origin, Normal = normal };
        sec.OnOffChanged += s =>
        {
            if (!s.IsOn && ReferenceEquals(_activeSection, s)) SelectSection(null);
            DrawSection(s);
            RequestClip();
        };
        _sections.Add(sec);
        _sectionVisual.Children.Add(sec.Visual);
        SelectSection(sec);
        UpdateSectionListHint();
        RequestClip();
        return sec;
    }

    private void RemoveSection(SectionPlane sec)
    {
        if (ReferenceEquals(_dragSection, sec)) EndSectionDrag();
        _sections.Remove(sec);
        _sectionVisual.Children.Remove(sec.Visual);
        if (ReferenceEquals(_activeSection, sec)) SelectSection(null);
        UpdateSectionListHint();
        RequestClip();
    }

    internal void ClearSections()
    {
        EndSectionDrag();
        _sections.Clear();
        _sectionVisual.Children.Clear();
        _activeSection = null;
        _hoverArrow = null;
        _sectionNumber = 0;
        if (SectionButton is not null) SectionButton.IsChecked = false;
        UpdateSectionListHint();
        RequestClip();
    }

    /// <summary>The selected section is blue with its arrows; the others are grey.</summary>
    internal void SelectSection(SectionPlane? sec)
    {
        if (sec is { IsOn: false }) sec = null;
        var old = _activeSection;
        _activeSection = sec;
        _hoverArrow = null;
        _syncingSectionList = true;
        try { SectionList.SelectedItem = sec; }
        finally { _syncingSectionList = false; }
        if (old is not null && !ReferenceEquals(old, sec)) DrawSection(old);
        if (sec is not null)
        {
            DrawSection(sec);
            RightTabs.SelectedItem = SectionsTab;
        }
    }

    private void FlipSection(SectionPlane sec)
    {
        sec.Normal = -sec.Normal;
        DrawSection(sec);
        RequestClip();
    }

    private void RedrawSections()
    {
        foreach (var s in _sections) DrawSection(s);
    }

    private void UpdateSectionListHint()
    {
        if (NoSectionsText is null) return;
        NoSectionsText.Visibility = _sections.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---------- Panel ----------

    private void SectionButton_Changed(object sender, RoutedEventArgs e)
    {
        if (SectionButton.IsChecked == true)
        {
            if (_model is null || _modelBox.IsEmpty)
            {
                SectionButton.IsChecked = false;
                StatusText.Text = "Load a model first.";
                return;
            }
            StatusText.Text = "Click a surface in the model to place a section there (Esc to cancel).";
            Viewport.Cursor = Cursors.Cross;
        }
        else Viewport.Cursor = null;
    }

    private void AddSection_Click(object sender, RoutedEventArgs e) => SectionButton.IsChecked = true;
    private void RemoveAllSections_Click(object sender, RoutedEventArgs e) => ClearSections();

    private void SectionList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingSectionList) return;
        SelectSection(SectionList.SelectedItem as SectionPlane);
    }

    private void FlipSection_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: SectionPlane s }) FlipSection(s);
    }

    private void DeleteSection_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: SectionPlane s }) RemoveSection(s);
    }

    private void SectionName_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2 || sender is not FrameworkElement { Tag: SectionPlane s }) return;
        var dlg = new TextPromptDialog("Section", "Name of the section:", s.Name) { Owner = Owner };
        if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.Value)) s.Name = dlg.Value.Trim();
        e.Handled = true;
    }

    /// <summary>Esc while placing a section cancels it. Returns true when the key was used.</summary>
    internal bool HandleEscape()
    {
        if (SectionButton.IsChecked == true)
        {
            SectionButton.IsChecked = false;
            StatusText.Text = "";
            return true;
        }
        return false;
    }

    // ---------- Drawing ----------

    private void DrawSection(SectionPlane sec)
    {
        sec.Visual.Children.Clear();
        sec.Visual.Content = null;
        sec.ArrowOut = sec.ArrowIn = null;
        if (!sec.IsOn || _modelBox.IsEmpty) { sec.Outline = Array.Empty<Point3D>(); return; }

        bool active = ReferenceEquals(sec, _activeSection);
        var outline = PlaneOutline(sec.Origin, sec.Normal, _modelBox);
        sec.Outline = outline;
        if (outline.Length < 3) return;
        sec.Center = new Point3D(outline.Average(p => p.X), outline.Average(p => p.Y), outline.Average(p => p.Z));

        var color = active ? SectionBlue : SectionGrey;
        var mesh = new MeshGeometry3D { Positions = new Point3DCollection(outline) };
        for (int i = 1; i + 1 < outline.Length; i++) { mesh.TriangleIndices.Add(0); mesh.TriangleIndices.Add(i); mesh.TriangleIndices.Add(i + 1); }
        var fill = Solid(Color.FromArgb(active ? (byte)0x2E : (byte)0x18, color.R, color.G, color.B));
        sec.Visual.Content = new GeometryModel3D(mesh, fill) { BackMaterial = fill };

        var edge = new LinesVisual3D { Color = color, Thickness = active ? 2 : 1 };
        for (int i = 0; i < outline.Length; i++) { edge.Points.Add(outline[i]); edge.Points.Add(outline[(i + 1) % outline.Length]); }
        sec.Visual.Children.Add(edge);

        if (active)
        {
            sec.ArrowOut = new ArrowVisual3D { Fill = new SolidColorBrush(SectionBlue), ThetaDiv = 24 };
            sec.ArrowIn = new ArrowVisual3D { Fill = new SolidColorBrush(SectionBlue), ThetaDiv = 24 };
            sec.Visual.Children.Add(sec.ArrowOut);
            sec.Visual.Children.Add(sec.ArrowIn);
            PlaceArrows(sec);
        }
    }

    /// <summary>Where the plane crosses the (slightly larger) model box: a convex polygon.</summary>
    internal static Point3D[] PlaneOutline(Point3D origin, Vector3D n, Rect3D box)
    {
        var pad = 0.04 * Math.Max(box.SizeX, Math.Max(box.SizeY, box.SizeZ)) + 0.1;
        double x0 = box.X - pad, x1 = box.X + box.SizeX + pad, y0 = box.Y - pad, y1 = box.Y + box.SizeY + pad,
               z0 = box.Z - pad, z1 = box.Z + box.SizeZ + pad;
        var helper = Math.Abs(n.Z) < 0.9 ? new Vector3D(0, 0, 1) : new Vector3D(1, 0, 0);
        var u = Vector3D.CrossProduct(n, helper); u.Normalize();
        var v = Vector3D.CrossProduct(n, u); v.Normalize();
        var c = new Point3D((x0 + x1) / 2, (y0 + y1) / 2, (z0 + z1) / 2);
        c -= n * Vector3D.DotProduct(n, c - origin); // the box centre, moved onto the plane
        var r = (x1 - x0) + (y1 - y0) + (z1 - z0);
        var poly = new List<Point3D> { c + (-u - v) * r, c + (u - v) * r, c + (u + v) * r, c + (-u + v) * r };
        (Vector3D N, double D)[] sides =
        {
            (new(-1, 0, 0), -x0), (new(1, 0, 0), x1), (new(0, -1, 0), -y0),
            (new(0, 1, 0), y1), (new(0, 0, -1), -z0), (new(0, 0, 1), z1),
        };
        foreach (var (sn, sd) in sides)
        {
            if (poly.Count == 0) break;
            var next = new List<Point3D>();
            for (int i = 0; i < poly.Count; i++)
            {
                var a = poly[i];
                var b = poly[(i + 1) % poly.Count];
                double da = Vector3D.DotProduct(sn, (Vector3D)a) - sd, db = Vector3D.DotProduct(sn, (Vector3D)b) - sd;
                if (da <= 0) next.Add(a);
                if ((da < 0 && db > 0) || (da > 0 && db < 0)) next.Add(a + (b - a) * (da / (da - db)));
            }
            poly = next;
        }
        return poly.ToArray();
    }

    /// <summary>World size of one pixel at a point (so the arrows keep their size on screen).</summary>
    private double WorldPerPixel(Point3D at)
    {
        var w = Math.Max(1, Viewport.Viewport.ActualWidth);
        switch (Viewport.Camera)
        {
            case PerspectiveCamera pc:
                var look = pc.LookDirection; look.Normalize();
                var dist = Math.Max(0.01, Vector3D.DotProduct(at - pc.Position, look));
                return 2 * dist * Math.Tan(pc.FieldOfView * Math.PI / 360) / w;
            case OrthographicCamera oc:
                return oc.Width / w;
            default:
                return 0.01;
        }
    }

    private void PlaceArrows(SectionPlane sec)
    {
        if (sec.ArrowOut is null || sec.ArrowIn is null) return;
        var k = WorldPerPixel(sec.Center);
        var n = sec.Normal;
        double gap = ArrowGapPixels * k, len = ArrowPixels * k, dia = ArrowDiameterPixels * k;
        foreach (var (arrow, dir) in new[] { (sec.ArrowOut, n), (sec.ArrowIn, -n) })
        {
            arrow.Diameter = dia;
            arrow.HeadLength = 1.6;
            arrow.Point1 = sec.Center + dir * gap;
            arrow.Point2 = sec.Center + dir * (gap + len);
        }
    }

    private void UpdateArrowSizes()
    {
        if (_activeSection is { } s) PlaceArrows(s);
    }

    // ---------- Mouse ----------

    private ArrowVisual3D? ArrowAt(Point p)
    {
        if (_activeSection is not { ArrowOut: { } a, ArrowIn: { } b }) return null;
        ArrowVisual3D? found = null;
        VisualTreeHelper.HitTest(Viewport.Viewport, null, r =>
        {
            if (ReferenceEquals(r.VisualHit, a) || ReferenceEquals(r.VisualHit, b))
            {
                found = (ArrowVisual3D)r.VisualHit;
                return HitTestResultBehavior.Stop;
            }
            return HitTestResultBehavior.Continue;
        }, new PointHitTestParameters(p));
        return found;
    }

    /// <summary>The section whose outline is under the mouse (within a few pixels).</summary>
    private SectionPlane? SectionEdgeAt(Point p)
    {
        SectionPlane? best = null;
        double bestDist = EdgePickPixels;
        foreach (var s in _sections)
        {
            if (!s.IsOn || s.Outline.Length < 2) continue;
            var pts = s.Outline.Select(q => Viewport3DHelper.Point3DtoPoint2D(Viewport.Viewport, q)).ToArray();
            for (int i = 0; i < pts.Length; i++)
            {
                var d = DistanceToSegment(p, pts[i], pts[(i + 1) % pts.Length]);
                if (d < bestDist) { bestDist = d; best = s; }
            }
        }
        return best;
    }

    private static double DistanceToSegment(Point p, Point a, Point b)
    {
        if (double.IsNaN(a.X) || double.IsNaN(b.X)) return double.MaxValue;
        var ab = b - a;
        var len2 = ab.LengthSquared;
        var t = len2 < 1e-9 ? 0 : Math.Clamp(Vector.Multiply(p - a, ab) / len2, 0, 1);
        return (p - (a + ab * t)).Length;
    }

    /// <summary>Starts dragging the selected section when one of its arrows is pressed.</summary>
    private bool SectionMouseDown(MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || _activeSection is not { } sec) return false;
        var p = e.GetPosition(Viewport.Viewport);
        if (ArrowAt(p) is null) return false;
        if (AlongNormal(sec, p) is not { } t) return false;
        _dragSection = sec;
        _dragOrigin = sec.Origin;
        _dragStart = t;
        Viewport.CaptureMouse();
        e.Handled = true; // do not rotate the view
        return true;
    }

    /// <summary>Position along the section's normal (through its centre) nearest to the mouse ray.</summary>
    private double? AlongNormal(SectionPlane sec, Point p)
    {
        if (Viewport.Viewport.GetRay(p) is not { } ray) return null;
        var a = sec.Normal;
        var d = ray.Direction; d.Normalize();
        var w = sec.Center - ray.Origin;
        double ad = Vector3D.DotProduct(a, d), aw = Vector3D.DotProduct(a, w), dw = Vector3D.DotProduct(d, w);
        double denom = 1 - ad * ad;
        if (denom < 1e-6) return null; // looking along the normal
        return (ad * dw - aw) / denom;
    }

    private bool SectionMouseMove(MouseEventArgs e)
    {
        var p = e.GetPosition(Viewport.Viewport);
        if (_dragSection is { } sec)
        {
            if (AlongNormal(sec, p) is { } t)
            {
                var delta = t - _dragStart;
                var origin = _dragOrigin + sec.Normal * delta;
                // Keep the plane within the model
                var (min, max) = ExtentAlong(sec.Normal, _modelBox);
                var pos = Math.Clamp(Vector3D.DotProduct(sec.Normal, (Vector3D)origin), min, max);
                sec.Origin = origin + sec.Normal * (pos - Vector3D.DotProduct(sec.Normal, (Vector3D)origin));
                DrawSection(sec);
                // The drag continues from where the arrows are now
                if (AlongNormal(sec, p) is { } t2) { _dragStart = t2; _dragOrigin = sec.Origin; }
                RequestClip();
            }
            e.Handled = true;
            return true;
        }

        if (Mouse.LeftButton == MouseButtonState.Pressed || Mouse.RightButton == MouseButtonState.Pressed) return false;
        var arrow = ArrowAt(p);
        if (!ReferenceEquals(arrow, _hoverArrow))
        {
            if (_hoverArrow is not null) _hoverArrow.Fill = new SolidColorBrush(SectionBlue);
            _hoverArrow = arrow;
            if (arrow is not null) arrow.Fill = new SolidColorBrush(ArrowHover);
        }
        if (SectionButton.IsChecked == true) Viewport.Cursor = Cursors.Cross;
        else Viewport.Cursor = arrow is not null || SectionEdgeAt(p) is not null ? Cursors.Hand : null;
        return false;
    }

    private static (double Min, double Max) ExtentAlong(Vector3D n, Rect3D b)
    {
        double min = double.MaxValue, max = double.MinValue;
        foreach (var x in new[] { b.X, b.X + b.SizeX })
        foreach (var y in new[] { b.Y, b.Y + b.SizeY })
        foreach (var z in new[] { b.Z, b.Z + b.SizeZ })
        {
            var d = n.X * x + n.Y * y + n.Z * z;
            min = Math.Min(min, d);
            max = Math.Max(max, d);
        }
        return (min, max);
    }

    private bool SectionMouseUp()
    {
        if (_dragSection is null) return false;
        EndSectionDrag();
        return true;
    }

    private void EndSectionDrag()
    {
        if (_dragSection is null) return;
        _dragSection = null;
        Viewport.ReleaseMouseCapture();
    }

    /// <summary>
    /// A click (not a drag) in the view: places a section when "Section" is on, or selects a section by its outline.
    /// Returns true when the click was used. A click elsewhere takes the selection off the section.
    /// </summary>
    private bool SectionClick(Point p)
    {
        if (SectionButton.IsChecked == true)
        {
            if (SurfaceAt(p) is { } hit)
            {
                AddSection(hit.Point, hit.Normal);
                SectionButton.IsChecked = false;
                StatusText.Text = "Section placed. Drag its arrows to move it; ⇄ in the Sections tab shows the other side.";
            }
            return true;
        }
        if (SectionEdgeAt(p) is { } s)
        {
            SelectSection(s);
            return true;
        }
        if (_activeSection is not null) SelectSection(null);
        return false;
    }

    /// <summary>The surface under the mouse: the point and the normal of the face, turned towards the viewer.</summary>
    private (Point3D Point, Vector3D Normal)? SurfaceAt(Point p)
    {
        (Point3D, Vector3D)? found = null;
        VisualTreeHelper.HitTest(Viewport.Viewport, ModelOnly, r =>
        {
            if (r is RayMeshGeometry3DHitTestResult rm && rm.ModelHit is GeometryModel3D gm && _labelByModel.ContainsKey(gm)
                && gm.Material is not null)
            {
                var pos = rm.MeshHit.Positions;
                var a = pos[rm.VertexIndex1];
                var n = Vector3D.CrossProduct(pos[rm.VertexIndex2] - a, pos[rm.VertexIndex3] - a);
                if (n.LengthSquared < 1e-12) return HitTestResultBehavior.Continue;
                n.Normalize();
                if (Viewport.Camera is ProjectionCamera cam && Vector3D.DotProduct(n, cam.LookDirection) > 0) n = -n;
                // Nearly axis-aligned faces are made exactly axis-aligned (a tidy cut); sloped ones stay as they are.
                n = Snap(n);
                found = (rm.PointHit, n);
                return HitTestResultBehavior.Stop;
            }
            return HitTestResultBehavior.Continue;
        }, new PointHitTestParameters(p));
        return found;

        static Vector3D Snap(Vector3D n)
        {
            const double tol = 0.9995; // about 1.8°
            if (Math.Abs(n.X) > tol) return new Vector3D(Math.Sign(n.X), 0, 0);
            if (Math.Abs(n.Y) > tol) return new Vector3D(0, Math.Sign(n.Y), 0);
            if (Math.Abs(n.Z) > tol) return new Vector3D(0, 0, Math.Sign(n.Z));
            return n;
        }
    }

    /// <summary>For tests: length of the selected section's arrow on screen, in pixels.</summary>
    internal double ArrowPixelLength()
    {
        if (_activeSection?.ArrowOut is not { } a) return 0;
        var p1 = Viewport3DHelper.Point3DtoPoint2D(Viewport.Viewport, a.Point1);
        var p2 = Viewport3DHelper.Point3DtoPoint2D(Viewport.Viewport, a.Point2);
        return (p2 - p1).Length;
    }

    /// <summary>For tests: places a section across the model along an axis (0 = X, 1 = Y, 2 = Z).</summary>
    internal SectionPlane SetSection(int axis, double fraction, bool flip = false)
    {
        var b = _modelBox;
        var n = axis switch { 0 => new Vector3D(1, 0, 0), 1 => new Vector3D(0, 1, 0), _ => new Vector3D(0, 0, 1) };
        var o = new Point3D(b.X + fraction * b.SizeX, b.Y + fraction * b.SizeY, b.Z + fraction * b.SizeZ);
        return AddSection(o, flip ? -n : n);
    }

    /// <summary>For tests: places a section where a click at this point of the view would.</summary>
    internal SectionPlane? PlaceSectionAt(Point viewportPoint)
    {
        SectionButton.IsChecked = true;
        SectionClick(viewportPoint);
        return _activeSection;
    }
}
