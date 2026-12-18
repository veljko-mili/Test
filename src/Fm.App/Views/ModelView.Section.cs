using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using Fm.Core;
using HelixToolkit.Wpf;

namespace Fm.App.Views;

/// <summary>
/// Cutting the model: the movable 3D section plane, and the plan view's view range
/// (everything between the level and the cut height, as in Revit).
/// </summary>
public partial class ModelView
{
    /// <summary>Elements of the level below that reach less than this under the level are not shown in plan view.</summary>
    private const double ViewDepth = 1.0;

    private static readonly Material CutMaterial = Solid(Color.FromRgb(0x3C, 0x3C, 0x3C));

    private readonly Dictionary<GeometryModel3D, (MeshGeometry3D Mesh, Rect3D Box)> _originals = new();
    private readonly HashSet<GeometryModel3D> _gridModels = new();
    private readonly HashSet<GeometryModel3D> _clippedOut = new();
    private readonly HashSet<GeometryModel3D> _cutModels = new();
    private Rect3D _modelBox = Rect3D.Empty;
    private bool _clipRunning, _clipAgain;
    private bool _sectionUi;

    // Section plane state
    private int _sectionAxis; // 0 = X, 1 = Y, 2 = Z
    private bool _sectionFlip;
    private bool _draggingSection;
    private readonly ModelVisual3D _sectionVisual = new();

    // For tests
    internal int VisiblePartCount => _parts.Values.Sum(p => p.Count(x => x.Model.Material is not null));
    internal int CutPartCount => _cutModels.Count;
    internal bool IsClipping => _clipRunning;

    private static Vector3D Axis(int axis) => axis switch { 0 => new(1, 0, 0), 1 => new(0, 1, 0), _ => new(0, 0, 1) };

    private void RegisterPart(GeometryModel3D gm, MeshGeometry3D mesh, bool isGrid)
    {
        var box = mesh.Bounds;
        _originals[gm] = (mesh, box);
        if (isGrid) _gridModels.Add(gm);
        else _modelBox.Union(box);
    }

    private void ClearSection()
    {
        _originals.Clear();
        _gridModels.Clear();
        _clippedOut.Clear();
        _cutModels.Clear();
        _modelBox = Rect3D.Empty;
        SectionButton.IsChecked = false;
    }

    // ---------- Levels ----------

    /// <summary>
    /// Height of a level in the 3D view: its IFC elevation, moved like the model was. If that does not agree with the
    /// geometry (e.g. a building placed with an extra offset), the floor found from the geometry is used.
    /// </summary>
    private double LevelZ(string level)
    {
        var fromGeometry = LevelElevation(level);
        if (_model is null || _geometry is null) return fromGeometry;
        var node = _model.Tree.FirstOrDefault(s => s.Name == level);
        if (node is null) return fromGeometry;
        var fromIfc = node.Elevation / _model.Store.ModelFactors.OneMeter - _geometry.Offset.Z;
        return Math.Abs(fromIfc - fromGeometry) < 1.5 ? fromIfc : fromGeometry;
    }

    private double PlanCutHeight
    {
        get => double.TryParse(_vm?.Db?.GetSetting(SettingKeys.PlanCutHeight), NumberStyles.Float, CultureInfo.InvariantCulture, out var h) && h > 0 ? h : 1.0;
        set => _vm?.Db?.SetSetting(SettingKeys.PlanCutHeight, value.ToString(CultureInfo.InvariantCulture));
    }

    private void PlanCut_Changed(object sender, RoutedEventArgs e)
    {
        if (!TryParseNumber(PlanCutBox.Text, out var h) || h <= 0 || h > 50)
        {
            PlanCutBox.Text = PlanCutHeight.ToString("0.00");
            return;
        }
        PlanCutHeight = h;
        PlanCutBox.Text = h.ToString("0.00");
        PlaceAllQuads();
        RequestClip();
    }

    private void PlanCut_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) PlanCut_Changed(sender, e);
    }

    private static bool TryParseNumber(string text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value)
        || double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    // ---------- Planes ----------
    private List<ClipPlane> CurrentPlanes()
    {
        var planes = new List<ClipPlane>();
        if (SectionButton.IsChecked == true && !_modelBox.IsEmpty)
        {
            var a = Axis(_sectionAxis);
            var sign = _sectionFlip ? -1 : 1;
            planes.Add(new ClipPlane(a * sign, SectionSlider.Value * sign));
        }
        if (PlanLevel is { } level)
        {
            var z = LevelZ(level);
            planes.Add(new ClipPlane(new Vector3D(0, 0, 1), z + PlanCutHeight));
            planes.Add(new ClipPlane(new Vector3D(0, 0, -1), -(z - ViewDepth)));
        }
        return planes;
    }

    /// <summary>
    /// Cuts the model with the current planes in the background. Requests that arrive while it runs are merged,
    /// so dragging the plane stays smooth: only the newest position is cut.
    /// </summary>
    private async void RequestClip()
    {
        if (_clipRunning) { _clipAgain = true; return; }
        _clipRunning = true;
        try
        {
            do
            {
                _clipAgain = false;
                var planes = CurrentPlanes();
                if (planes.Count == 0 && _clippedOut.Count == 0 && _cutModels.Count == 0) break;
                var items = _originals.Where(kv => !_gridModels.Contains(kv.Key))
                    .Select(kv => (Model: kv.Key, kv.Value.Mesh, kv.Value.Box)).ToList();
                var results = await Task.Run(() => items.Select(it =>
                {
                    var state = planes.Count == 0 ? ClipState.Whole : MeshClipper.Classify(it.Box, planes);
                    MeshGeometry3D? cut = null;
                    if (state == ClipState.Cut)
                    {
                        cut = MeshClipper.Clip(it.Mesh, planes);
                        if (cut is null) state = ClipState.Out;
                    }
                    return (it.Model, State: state, Cut: cut);
                }).ToList());

                foreach (var (gm, state, cut) in results)
                {
                    if (!_originals.TryGetValue(gm, out var orig)) continue; // the model was closed meanwhile
                    _clippedOut.Remove(gm);
                    _cutModels.Remove(gm);
                    switch (state)
                    {
                        case ClipState.Whole:
                            if (!ReferenceEquals(gm.Geometry, orig.Mesh)) gm.Geometry = orig.Mesh;
                            break;
                        case ClipState.Out:
                            _clippedOut.Add(gm);
                            break;
                        case ClipState.Cut:
                            gm.Geometry = cut;
                            _cutModels.Add(gm);
                            break;
                    }
                }
                Recolor();
            } while (_clipAgain);
        }
        finally { _clipRunning = false; }
    }

    // ---------- Section plane UI ----------
    private void Section_Changed(object sender, RoutedEventArgs e)
    {
        bool on = SectionButton.IsChecked == true;
        SectionBar.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (on && !_modelBox.IsEmpty) SetSectionRange(keepPosition: false);
        UpdateSectionVisual();
        RequestClip();
    }

    private void SectionAxis_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_sectionUi) return;
        _sectionAxis = Math.Max(0, SectionAxisBox.SelectedIndex);
        if (SectionButton.IsChecked != true) return;
        SetSectionRange(keepPosition: false);
        UpdateSectionVisual();
        RequestClip();
    }

    private void SectionFlip_Click(object sender, RoutedEventArgs e)
    {
        _sectionFlip = !_sectionFlip;
        UpdateSectionVisual();
        RequestClip();
    }

    private void SectionSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_sectionUi || SectionButton.IsChecked != true) return;
        UpdateSectionVisual();
        RequestClip();
    }

    /// <summary>The slider covers the model along the axis; a new axis starts in the middle.</summary>
    private void SetSectionRange(bool keepPosition)
    {
        var (min, max) = Extent(_modelBox, _sectionAxis);
        _sectionUi = true;
        try
        {
            var old = SectionSlider.Value;
            SectionSlider.Minimum = min;
            SectionSlider.Maximum = max;
            SectionSlider.SmallChange = (max - min) / 200;
            SectionSlider.LargeChange = (max - min) / 20;
            SectionSlider.Value = keepPosition ? Math.Clamp(old, min, max) : (min + max) / 2;
        }
        finally { _sectionUi = false; }
    }

    private static (double Min, double Max) Extent(Rect3D b, int axis) => axis switch
    {
        0 => (b.X, b.X + b.SizeX),
        1 => (b.Y, b.Y + b.SizeY),
        _ => (b.Z, b.Z + b.SizeZ),
    };

    /// <summary>A light plane where the model is cut, with arrows to drag it.</summary>
    private void UpdateSectionVisual()
    {
        _sectionVisual.Children.Clear();
        _sectionVisual.Content = null;
        if (SectionButton.IsChecked != true || _modelBox.IsEmpty) return;

        var b = _modelBox;
        var pad = 0.05 * Math.Max(b.SizeX, Math.Max(b.SizeY, b.SizeZ));
        double s = SectionSlider.Value;
        double x0 = b.X - pad, x1 = b.X + b.SizeX + pad, y0 = b.Y - pad, y1 = b.Y + b.SizeY + pad, z0 = b.Z - pad, z1 = b.Z + b.SizeZ + pad;
        Point3D[] corners = _sectionAxis switch
        {
            0 => new[] { new Point3D(s, y0, z0), new Point3D(s, y1, z0), new Point3D(s, y1, z1), new Point3D(s, y0, z1) },
            1 => new[] { new Point3D(x0, s, z0), new Point3D(x1, s, z0), new Point3D(x1, s, z1), new Point3D(x0, s, z1) },
            _ => new[] { new Point3D(x0, y0, s), new Point3D(x1, y0, s), new Point3D(x1, y1, s), new Point3D(x0, y1, s) },
        };
        var mesh = new MeshGeometry3D
        {
            Positions = new Point3DCollection(corners),
            TriangleIndices = new Int32Collection { 0, 1, 2, 0, 2, 3 },
        };
        var fill = Solid(Color.FromArgb(0x26, 0x2F, 0x80, 0xFF));
        _sectionVisual.Content = new GeometryModel3D(mesh, fill) { BackMaterial = fill };

        var edge = new LinesVisual3D { Color = Color.FromRgb(0x2F, 0x80, 0xFF), Thickness = 1.5 };
        for (int i = 0; i < 4; i++) { edge.Points.Add(corners[i]); edge.Points.Add(corners[(i + 1) % 4]); }
        _sectionVisual.Children.Add(edge);

        var center = new Point3D(corners.Average(p => p.X), corners.Average(p => p.Y), corners.Average(p => p.Z));
        var a = Axis(_sectionAxis);
        var len = 0.12 * Math.Max(b.SizeX, Math.Max(b.SizeY, b.SizeZ));
        var arrowBrush = new SolidColorBrush(Color.FromRgb(0x2F, 0x80, 0xFF));
        foreach (var dir in new[] { a, -a })
            _sectionVisual.Children.Add(new ArrowVisual3D
            {
                Point1 = center, Point2 = center + dir * len, Diameter = len * 0.12, Fill = arrowBrush,
            });
    }

    /// <summary>Starts dragging the plane when its arrows are pressed. Returns true if the press was used.</summary>
    private bool SectionMouseDown(MouseButtonEventArgs e)
    {
        if (SectionButton.IsChecked != true) return false;
        var p = e.GetPosition(Viewport.Viewport);
        bool onArrow = false;
        VisualTreeHelper.HitTest(Viewport.Viewport, null, r =>
        {
            if (r.VisualHit is ArrowVisual3D arrow && _sectionVisual.Children.Contains(arrow))
            {
                onArrow = true;
                return HitTestResultBehavior.Stop;
            }
            return HitTestResultBehavior.Continue;
        }, new PointHitTestParameters(p));
        if (!onArrow) return false;
        _draggingSection = true;
        Viewport.CaptureMouse();
        e.Handled = true; // do not rotate the view
        return true;
    }

    /// <summary>While dragging: the plane follows the point of the axis nearest to the mouse ray.</summary>
    private bool SectionMouseMove(MouseEventArgs e)
    {
        if (!_draggingSection) return false;
        if (Viewport.Viewport.GetRay(e.GetPosition(Viewport.Viewport)) is not { } ray) return true;
        var a = Axis(_sectionAxis);
        var c = _modelBox.Location + new Vector3D(_modelBox.SizeX / 2, _modelBox.SizeY / 2, _modelBox.SizeZ / 2);
        // Closest point between the axis line (c + t·a) and the ray (o + u·d).
        var d = ray.Direction;
        d.Normalize();
        var w = c - ray.Origin;
        double ad = Vector3D.DotProduct(a, d), aw = Vector3D.DotProduct(a, w), dw = Vector3D.DotProduct(d, w);
        double denom = 1 - ad * ad;
        if (denom < 1e-6) return true; // looking along the axis
        double t = (ad * dw - aw) / denom;
        var value = Vector3D.DotProduct((Vector3D)(c + a * t), a);
        SectionSlider.Value = Math.Clamp(value, SectionSlider.Minimum, SectionSlider.Maximum);
        e.Handled = true;
        return true;
    }

    private bool SectionMouseUp()
    {
        if (!_draggingSection) return false;
        _draggingSection = false;
        Viewport.ReleaseMouseCapture();
        return true;
    }

    /// <summary>For tests: turns the section on at a position along an axis.</summary>
    internal void SetSection(int axis, double fraction, bool flip = false)
    {
        _sectionUi = true;
        SectionAxisBox.SelectedIndex = axis;
        _sectionUi = false;
        _sectionAxis = axis;
        _sectionFlip = flip;
        SectionButton.IsChecked = true;
        SetSectionRange(keepPosition: false);
        SectionSlider.Value = SectionSlider.Minimum + fraction * (SectionSlider.Maximum - SectionSlider.Minimum);
        UpdateSectionVisual();
        RequestClip();
    }
}
