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

    /// <summary>Where it was clicked on the model; the arrows are there, also after the section is moved.</summary>
    public Point3D Origin { get; set; }
    /// <summary>The number in its first name; free again when the section is deleted.</summary>
    public int Number { get; init; }
    /// <summary>Unit normal; the part of the model on this side is cut away.</summary>
    public Vector3D Normal { get; set; }

    internal ModelVisual3D Visual { get; } = new();
    internal Point3D[] Outline = Array.Empty<Point3D>();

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
    private const double ArrowPixels = 34, ArrowGapPixels = 6, EdgePickPixels = 6;

    private readonly ObservableCollection<SectionPlane> _sections = new();
    private SectionPlane? _activeSection;
    private bool _syncingSectionList;

    // Dragging an arrow
    private SectionPlane? _dragSection;
    private Point3D _dragOrigin;
    private double _dragStart;
    // The two arrows are drawn over the 3D view (always visible, always the same size)
    private readonly System.Windows.Shapes.Path _arrowOut = NewArrow(), _arrowIn = NewArrow();
    private double _arrowDrawnLength;

    // For tests
    internal IReadOnlyList<SectionPlane> Sections => _sections;
    internal SectionPlane? ActiveSection => _activeSection;
    internal bool IsPlacingSection => SectionButton.IsChecked == true;

    private void InitSections()
    {
        SectionList.ItemsSource = _sections;
        Viewport.CameraChanged += (_, _) => UpdateArrowSizes();
        Viewport.SizeChanged += (_, _) => UpdateArrowSizes();
        foreach (var a in new[] { _arrowOut, _arrowIn })
        {
            SectionOverlay.Children.Add(a);
            a.MouseEnter += (_, _) => a.Fill = new SolidColorBrush(ArrowHover);
            a.MouseLeave += (_, _) => { if (_dragSection is null) a.Fill = new SolidColorBrush(SectionBlue); };
            a.MouseLeftButtonDown += Arrow_MouseDown;
        }
        UpdateSectionListHint();
    }

    // ---------- Adding, removing, selecting ----------

    private sealed record SectionState(string Name, int Number, Point3D Origin, Vector3D Normal, bool IsOn, bool IsActive);
    private List<SectionState> _sectionsBefore = new();
    private bool _restoringSections;

    /// <summary>A step for undo when the sections are not as they were.</summary>
    private void SectionsChanged(string what)
    {
        if (_restoringSections) return;
        var (before, now) = (_sectionsBefore, SectionStates());
        _sectionsBefore = now;
        if (_vm is null || _model is null || before.Select(s => s with { IsActive = false }).SequenceEqual(now.Select(s => s with { IsActive = false }))) return;
        _vm.Undo.PushView(what, () => RestoreSections(before), () => RestoreSections(now));
    }

    private List<SectionState> SectionStates() =>
        _sections.Select(s => new SectionState(s.Name, s.Number, s.Origin, s.Normal, s.IsOn, ReferenceEquals(s, _activeSection))).ToList();

    private void RestoreSections(List<SectionState> states)
    {
        _restoringSections = true;
        try
        {
            ClearSections();
            SectionPlane? active = null;
            foreach (var s in states)
            {
                var sec = AddSection(s.Origin, s.Normal, s.Number);
                sec.Name = s.Name;
                if (!s.IsOn) sec.IsOn = false;
                if (s.IsActive) active = sec;
            }
            SelectSection(active);
        }
        finally { _restoringSections = false; }
        _sectionsBefore = states;
    }

    internal SectionPlane AddSection(Point3D origin, Vector3D normal, int number = 0)
    {
        normal.Normalize();
        if (number == 0)
        {
            number = 1;
            while (_sections.Any(s => s.Number == number)) number++;
        }
        var sec = new SectionPlane { Name = $"Section {number}", Number = number, Origin = origin, Normal = normal };
        sec.OnOffChanged += s =>
        {
            if (!s.IsOn && ReferenceEquals(_activeSection, s)) SelectSection(null);
            DrawSection(s);
            RequestClip();
            SectionsChanged(s.IsOn ? $"Turn on {s.Name}" : $"Turn off {s.Name}");
        };
        _sections.Add(sec);
        _sectionVisual.Children.Add(sec.Visual);
        SelectSection(sec);
        UpdateSectionListHint();
        RequestClip();
        SectionsChanged($"New {sec.Name}");
        return sec;
    }

    private void RemoveSection(SectionPlane sec)
    {
        if (ReferenceEquals(_dragSection, sec)) EndSectionDrag();
        _sections.Remove(sec);
        _sectionVisual.Children.Remove(sec.Visual);
        DxSyncSections();
        if (ReferenceEquals(_activeSection, sec)) SelectSection(null);
        UpdateSectionListHint();
        RequestClip();
        SectionsChanged($"Delete {sec.Name}");
    }

    internal void ClearSections()
    {
        EndSectionDrag();
        _sections.Clear();
        _sectionVisual.Children.Clear();
        DxSyncSections();
        _activeSection = null;
        if (SectionButton is not null) SectionButton.IsChecked = false;
        UpdateSectionListHint();
        RequestClip();
        if (_model is null) _sectionsBefore = new(); else SectionsChanged("Delete all sections");
    }

    /// <summary>The selected section is blue with its arrows; the others are grey.</summary>
    internal void SelectSection(SectionPlane? sec)
    {
        if (sec is { IsOn: false }) sec = null;
        var old = _activeSection;
        _activeSection = sec;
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
        SectionsChanged($"Turn round {sec.Name}");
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
        else Viewport.Cursor = _formClick == FormClick.None ? null : Cursors.Cross;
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
        if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.Value)) { s.Name = dlg.Value.Trim(); SectionsChanged("Rename a section"); }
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
        if (EndRoomEditor(save: false)) return true;
        if (IsRenamingRooms) { SetRenaming(false); return true; }
        if (_formClick != FormClick.None) { SetFormClick(FormClick.None); return true; }
        // Then what is selected, then walking
        if (_selection.Count > 0 && !IsOrderFormOpen && !IsPicking) { ClearSelection(); return true; }
        if (_steps is not null && !IsOrderFormOpen) { CloseSteps(); return true; }
        if (_walking) { StopWalk(); return true; }
        return false;
    }

    // ---------- Drawing ----------

    private void DrawSection(SectionPlane sec)
    {
        sec.Visual.Children.Clear();
        sec.Visual.Content = null;
        if (!sec.IsOn || _modelBox.IsEmpty) { sec.Outline = Array.Empty<Point3D>(); DxSyncSections(); PlaceArrows(); return; }

        bool active = ReferenceEquals(sec, _activeSection);
        var outline = PlaneOutline(sec.Origin, sec.Normal, _modelBox);
        sec.Outline = outline;
        if (outline.Length < 3) { DxSyncSections(); PlaceArrows(); return; }

        var color = active ? SectionBlue : SectionGrey;
        if (IsDirectX) { DxSyncSections(); PlaceArrows(); return; } // drawn by the graphics card
        var mesh = new MeshGeometry3D { Positions = new Point3DCollection(outline) };
        for (int i = 1; i + 1 < outline.Length; i++) { mesh.TriangleIndices.Add(0); mesh.TriangleIndices.Add(i); mesh.TriangleIndices.Add(i + 1); }
        var fill = Solid(Color.FromArgb(active ? (byte)0x2E : (byte)0x18, color.R, color.G, color.B));
        sec.Visual.Content = new GeometryModel3D(mesh, fill) { BackMaterial = fill };

        var edge = new LinesVisual3D { Color = color, Thickness = active ? 2 : 1 };
        for (int i = 0; i < outline.Length; i++) { edge.Points.Add(outline[i]); edge.Points.Add(outline[(i + 1) % outline.Length]); }
        sec.Visual.Children.Add(edge);

        PlaceArrows();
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

    private static System.Windows.Shapes.Path NewArrow() => new()
    {
        Fill = new SolidColorBrush(SectionBlue),
        Stroke = Brushes.White,
        StrokeThickness = 1,
        Cursor = Cursors.Hand,
        Visibility = Visibility.Collapsed,
        ToolTip = "Drag to move the section",
    };

    /// <summary>
    /// Puts the selected section's arrows where the section was clicked, pointing both ways along its normal as seen on screen.
    /// They are 2D shapes over the view, so the model never hides them and zooming does not change their size.
    /// </summary>
    private void PlaceArrows()
    {
        var sec = _activeSection;
        bool show = sec is { IsOn: true } && sec.Outline.Length >= 3;
        Point c = default;
        Vector d = default;
        if (show)
        {
            c = Viewport3DHelper.Point3DtoPoint2D(Viewport.Viewport, sec!.Origin);
            var size = Math.Max(_modelBox.SizeX, Math.Max(_modelBox.SizeY, _modelBox.SizeZ)) * 0.05 + 0.01;
            var tip = Viewport3DHelper.Point3DtoPoint2D(Viewport.Viewport, sec.Origin + sec.Normal * size);
            d = tip - c;
            show = !double.IsNaN(c.X) && !double.IsNaN(tip.X) && d.Length > 1e-3;
            if (show)
            {
                d.Normalize();
                var offset = Viewport.Viewport.TranslatePoint(new Point(0, 0), SectionOverlay);
                c += (Vector)offset;
            }
        }
        foreach (var (arrow, sign) in new[] { (_arrowOut, 1.0), (_arrowIn, -1.0) })
        {
            if (!show) { arrow.Visibility = Visibility.Collapsed; continue; }
            arrow.Data = ArrowGeometry(c + d * sign * ArrowGapPixels, d * sign, ArrowPixels);
            arrow.Visibility = Visibility.Visible;
        }
        _arrowDrawnLength = show ? ArrowPixels : 0;
    }

    private static Geometry ArrowGeometry(Point start, Vector dir, double length)
    {
        const double shaft = 2, head = 7, headLength = 12;
        var side = new Vector(-dir.Y, dir.X);
        var neck = start + dir * (length - headLength);
        var tip = start + dir * length;
        var fig = new PathFigure { StartPoint = start - side * shaft, IsClosed = true, IsFilled = true };
        foreach (var p in new[] { neck - side * shaft, neck - side * head, tip, neck + side * head, neck + side * shaft, start + side * shaft })
            fig.Segments.Add(new System.Windows.Media.LineSegment(p, true));
        var g = new PathGeometry(new[] { fig });
        g.Freeze();
        return g;
    }

    private void UpdateArrowSizes() => PlaceArrows();

    // ---------- Mouse ----------

    private void Arrow_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_activeSection is not { } sec) return;
        if (AlongNormal(sec, e.GetPosition(Viewport.Viewport)) is not { } t) return;
        _dragSection = sec;
        _dragOrigin = sec.Origin;
        _dragStart = t;
        Viewport.CaptureMouse();
        e.Handled = true;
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

    private static bool SectionMouseDown(MouseButtonEventArgs e) => false; // the arrows handle their own press

    /// <summary>Position along the section's normal (through its arrows) nearest to the mouse ray.</summary>
    private double? AlongNormal(SectionPlane sec, Point p)
    {
        if (Viewport.Viewport.GetRay(p) is not { } ray) return null;
        var a = sec.Normal;
        var d = ray.Direction; d.Normalize();
        var w = sec.Origin - ray.Origin;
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
        if (SectionButton.IsChecked == true || _formClick != FormClick.None) Viewport.Cursor = Cursors.Cross;
        else Viewport.Cursor = SectionEdgeAt(p) is not null ? Cursors.Hand : null;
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
        if (_dragSection is not { } dragged) return;
        _dragSection = null;
        SectionsChanged($"Move {dragged.Name}");
        Viewport.ReleaseMouseCapture();
        foreach (var a in new[] { _arrowOut, _arrowIn })
            if (!a.IsMouseOver) a.Fill = new SolidColorBrush(SectionBlue);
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
        if (Pick(p) is not { } hit || hit.Normal.LengthSquared < 0.5) return null;
        var n = hit.Normal;
        if (Viewport.Camera is ProjectionCamera cam && Vector3D.DotProduct(n, cam.LookDirection) > 0) n = -n;
        // Nearly axis-aligned faces are made exactly axis-aligned (a tidy cut); sloped ones stay as they are.
        return (hit.Point, Snap(n));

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
    internal double ArrowPixelLength() => _arrowDrawnLength;
    /// <summary>For tests: where the arrows meet, in the 3D view.</summary>
    internal Point ArrowsAt => _activeSection is { } s ? Viewport3DHelper.Point3DtoPoint2D(Viewport.Viewport, s.Origin) : default;
    internal bool ArrowsVisible => _arrowOut.Visibility == Visibility.Visible;

    /// <summary>For tests: places a section across the model along an axis (0 = X, 1 = Y, 2 = Z).</summary>
    internal SectionPlane SetSection(int axis, double fraction, bool flip = false)
    {
        var b = _modelBox;
        var n = axis switch { 0 => new Vector3D(1, 0, 0), 1 => new Vector3D(0, 1, 0), _ => new Vector3D(0, 0, 1) };
        var o = new Point3D(b.X + fraction * b.SizeX, b.Y + fraction * b.SizeY, b.Z + fraction * b.SizeZ);
        return AddSection(o, flip ? -n : n);
    }

    internal void DeleteSectionForTests(SectionPlane s) => RemoveSection(s);

    /// <summary>For tests: places a section where a click at this point of the view would.</summary>
    internal SectionPlane? PlaceSectionAt(Point viewportPoint)
    {
        SectionButton.IsChecked = true;
        SectionClick(viewportPoint);
        return _activeSection;
    }
}
