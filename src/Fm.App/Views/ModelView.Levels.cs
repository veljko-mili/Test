using Fm.Ifc;

namespace Fm.App.Views;

/// <summary>
/// The levels of the building. Each model has its own levels, often with other names ("2.sprat" and "2.sprat- DP"); the
/// lists show those of one model, normally the architecture, and what is in the other models is on the level at its height.
/// </summary>
public partial class ModelView
{
    private List<string>? _planLevels;
    private readonly Dictionary<string, double> _levelZ = new();
    private bool? _ifcLevelsFit;

    private void ForgetLevels()
    {
        _planLevels = null;
        _levelZ.Clear();
        _ifcLevelsFit = null;
    }

    /// <summary>The position of the model that gives the levels: the chosen one, or the one with the most rooms, doors and walls.</summary>
    internal int LevelSource
    {
        get
        {
            if (_files.Count < 2) return 0;
            if (_vm?.LevelModelId is { } id && _files.FirstOrDefault(f => f.Info.Id == id) is { } chosen) return chosen.Index;
            static int Score(IfcModel m) => m.Elements.Values.Sum(e =>
                e.IsRoom ? 3 : e.IfcType.StartsWith("IFCDOOR", StringComparison.Ordinal) ? 3 : e.IfcType.StartsWith("IFCWALL", StringComparison.Ordinal) ? 1 : 0);
            return _files.MaxBy(f => Score(f.Model))!.Index;
        }
    }

    private static IEnumerable<string> RealLevels(IEnumerable<StoreyNode> tree) => tree.Select(t => t.Name).Where(n => n != IfcModel.NoLevel);

    /// <summary>The levels of the lists, lowest first.</summary>
    internal List<string> PlanLevels()
    {
        if (_planLevels is not null) return _planLevels;
        if (_model is null) return new();
        var all = RealLevels(_model.Tree).ToList();
        if (all.Count == 0) return _planLevels = _model.Tree.Select(t => t.Name).ToList();
        if (_files.Count < 2) return _planLevels = all;
        var own = RealLevels(_files.First(f => f.Index == LevelSource).Model.Tree).ToList();
        if (own.Count == 0) return _planLevels = all;
        // A level that only another model has (e.g. a technical floor) stays
        var levels = own.ToList();
        foreach (var l in all.Where(l => !own.Contains(l)).OrderBy(FloorOf))
            if (levels.All(x => Math.Abs(FloorOf(x) - FloorOf(l)) >= SameFloorLimit)) levels.Add(l);
        return _planLevels = levels.OrderBy(FloorOf).ToList();
    }

    private const double SameFloorLimit = 0.6;

    private double FloorOf(string level)
    {
        if (!_levelZ.TryGetValue(level, out var z)) _levelZ[level] = z = LevelZ(level);
        return z;
    }

    /// <summary>
    /// The heights in the IFC agree with the geometry of the model that gives the levels. Then they are good for all
    /// models: from lamps on a ceiling the floor cannot be found.
    /// </summary>
    private bool IfcLevelsFit
    {
        get
        {
            if (_ifcLevelsFit is { } fit) return fit;
            if (_model is null || _files.Count == 0) return false;
            var levels = RealLevels(_files.First(f => f.Index == LevelSource).Model.Tree).ToList();
            int good = levels.Count(l => _model.LevelElevation(l) is { } e && Math.Abs(e - _offset.Z - LevelElevation(l)) < 1.5);
            return (_ifcLevelsFit = levels.Count > 0 && good * 2 >= levels.Count).Value;
        }
    }

    /// <summary>The level a height belongs to: the highest floor that is not above it.</summary>
    private string? LevelAt(double z)
    {
        var levels = PlanLevels();
        return levels.LastOrDefault(l => FloorOf(l) <= z + 0.3) ?? levels.FirstOrDefault();
    }

    /// <summary>The level (of the lists) an element is on: that of its own model at the same height, unless it is clearly elsewhere.</summary>
    private string? LevelOf(ElementInfo? el, double z)
    {
        if (el?.Storey is not { } storey || storey == IfcModel.NoLevel) return LevelAt(z);
        var levels = PlanLevels();
        var level = levels.Contains(storey) ? storey : levels.Where(l => SameFloor(l, storey)).MinBy(l => Math.Abs(FloorOf(l) - FloorOf(storey)));
        if (level is null) return LevelAt(z);
        // Below its floor it hangs under the ceiling of the level below. Higher than the next floor can be right (a room
        // over two floors), higher than the one after that is not.
        var above = levels.Select(FloorOf).Where(f => f > FloorOf(level) + 1.5).OrderBy(f => f).ToList();
        return z < FloorOf(level) - 0.4 || above.Count > 1 && z > above[1] + 0.3 ? LevelAt(z) : level;
    }

    private bool SameFloor(string? a, string? b)
    {
        if (a is null || b is null) return false;
        if (a == b) return true;
        return _model is not null && _model.Tree.Any(t => t.Name == a) && _model.Tree.Any(t => t.Name == b) && Math.Abs(FloorOf(a) - FloorOf(b)) < SameFloorLimit;
    }

    /// <summary>The name a level has in the lists.</summary>
    private string? ListName(string? level) =>
        level is null || PlanLevels().Contains(level) ? level : PlanLevels().FirstOrDefault(l => SameFloor(l, level)) ?? level;

    /// <summary>Another model gives the levels.</summary>
    internal void UseLevelsOf(Fm.Core.ModelInfo info)
    {
        if (_vm is null || _model is null) return;
        using (_vm.Undo.Group($"Levels of \"{info.Name}\""))
        {
            // On both sides of the change in the project, so the lists follow it in undo and in redo
            _vm.Undo.PushView("levels", LevelsChanged, () => { });
            _vm.LevelModelId = info.Id;
            _vm.Undo.PushView("levels", () => { }, LevelsChanged);
        }
        LevelsChanged();
    }

    private void LevelsChanged()
    {
        if (_model is null) return;
        ForgetLevels();
        _plans.Clear();
        FillPlanLevels(_model);
        RefreshModelPanel();
        if (IsSplit) { FillSplitLevels(); ShowPlan(fit: false); }
        RefreshPins();
    }
}
