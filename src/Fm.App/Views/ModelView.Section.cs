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
    private readonly ModelVisual3D _sectionVisual = new();

    // For tests
    internal int VisiblePartCount => _parts.Values.Sum(p => p.Count(x => x.Model.Material is not null));
    internal int CutPartCount => _cutModels.Count;
    internal bool IsClipping => _clipRunning;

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
        _coarse.Clear();
        _gridModels.Clear();
        _clippedOut.Clear();
        _cutModels.Clear();
        _modelBox = Rect3D.Empty;
        ClearSections();
        ClearPlans();
    }

    // ---------- Levels ----------

    /// <summary>
    /// Height of a level in the 3D view: its IFC elevation, moved like the model was. If that does not agree with the
    /// geometry (e.g. a building placed with an extra offset), the floor found from the geometry is used.
    /// </summary>
    private double LevelZ(string level)
    {
        var fromGeometry = LevelElevation(level);
        if (_model?.LevelElevation(level) is not { } elevation) return fromGeometry;
        var fromIfc = elevation - _offset.Z;
        if (_files.Count > 1 && IfcLevelsFit) return fromIfc; // a model with only lamps on ceilings has no floors to find
        return Math.Abs(fromIfc - fromGeometry) < 1.5 ? fromIfc : fromGeometry;
    }

    private double PlanCutHeight
    {
        get => double.TryParse(_vm?.Db?.GetSetting(SettingKeys.PlanCutHeight), NumberStyles.Float, CultureInfo.InvariantCulture, out var h) && h > 0 ? h : 1.0;
        set
        {
            if (_vm is null || value == PlanCutHeight) return;
            using (_vm.Undo.Group("Cut height of the plan"))
            {
                _vm.Undo.PushView("cut", CutHeightChanged, () => { });
                _vm.Change("cut", () => _vm.Db?.SetSetting(SettingKeys.PlanCutHeight, value.ToString(CultureInfo.InvariantCulture)));
                _vm.Undo.PushView("cut", () => { }, CutHeightChanged);
            }
        }
    }

    private void PlanCut_Changed(object sender, RoutedEventArgs e)
    {
        if (!TryParseNumber(PlanCutBox.Text, out var h) || h <= 0 || h > 50)
        {
            PlanCutBox.Text = PlanCutHeight.ToString("0.00");
            return;
        }
        PlanCutHeight = h;
        CutHeightChanged();
    }

    private void CutHeightChanged()
    {
        PlanCutBox.Text = PlanCutHeight.ToString("0.00");
        PlaceAllQuads();
        RequestClip();
        ShowPlan(fit: false);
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
        if (!_modelBox.IsEmpty)
            foreach (var sec in _sections.Where(x => x.IsOn))
                planes.Add(new ClipPlane(sec.Normal, Vector3D.DotProduct(sec.Normal, (Vector3D)sec.Origin)));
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
                            if (!ReferenceEquals(gm.Geometry, orig.Mesh)) { gm.Geometry = orig.Mesh; MarkDirty(gm); }
                            break;
                        case ClipState.Out:
                            _clippedOut.Add(gm);
                            break;
                        case ClipState.Cut:
                            gm.Geometry = cut;
                            MarkDirty(gm);
                            _cutModels.Add(gm);
                            break;
                    }
                }
                _appliedPlanes = planes;
                Recolor();
                RefreshEdges();
            } while (_clipAgain);
        }
        finally { _clipRunning = false; }
    }

}
