namespace Fm.Core;

/// <summary>
/// Scale + rotation + move in 2D (a similarity transform), used to place a CAD drawing on the model:
/// model = s·R(θ)·drawing + t.
/// </summary>
public readonly record struct Similarity2D(double Scale, double Rotation, double Tx, double Ty)
{
    public static Similarity2D Identity => new(1, 0, 0, 0);

    public (double X, double Y) Apply(double x, double y)
    {
        double c = Math.Cos(Rotation) * Scale, s = Math.Sin(Rotation) * Scale;
        return (c * x - s * y + Tx, s * x + c * y + Ty);
    }

    public (double X, double Y) Inverse(double x, double y)
    {
        double dx = x - Tx, dy = y - Ty;
        double c = Math.Cos(Rotation) / Scale, s = Math.Sin(Rotation) / Scale;
        return (c * dx + s * dy, -s * dx + c * dy);
    }

    /// <summary>The transform that moves drawing point d1 onto model point m1 and d2 onto m2.</summary>
    public static Similarity2D FromTwoPoints((double X, double Y) d1, (double X, double Y) d2, (double X, double Y) m1, (double X, double Y) m2)
    {
        double dx = d2.X - d1.X, dy = d2.Y - d1.Y;
        double mx = m2.X - m1.X, my = m2.Y - m1.Y;
        double dl = Math.Sqrt(dx * dx + dy * dy), ml = Math.Sqrt(mx * mx + my * my);
        if (dl < 1e-12 || ml < 1e-12) throw new ArgumentException("The two points must be different.");
        double scale = ml / dl;
        double rot = Math.Atan2(my, mx) - Math.Atan2(dy, dx);
        var t = new Similarity2D(scale, rot, 0, 0).Apply(d1.X, d1.Y);
        return new Similarity2D(scale, NormalizeAngle(rot), m1.X - t.X, m1.Y - t.Y);
    }

    /// <summary>Like <see cref="FromTwoPoints"/> but keeps the given scale (only rotates and moves).</summary>
    public static Similarity2D FromTwoPointsFixedScale(double scale, (double X, double Y) d1, (double X, double Y) d2, (double X, double Y) m1, (double X, double Y) m2)
    {
        var free = FromTwoPoints(d1, d2, m1, m2);
        // Rotate about the middle of the model points.
        var fixedT = new Similarity2D(scale, free.Rotation, 0, 0);
        var dm = fixedT.Apply((d1.X + d2.X) / 2, (d1.Y + d2.Y) / 2);
        return fixedT with { Tx = (m1.X + m2.X) / 2 - dm.X, Ty = (m1.Y + m2.Y) / 2 - dm.Y };
    }

    private static double NormalizeAngle(double a)
    {
        while (a > Math.PI) a -= 2 * Math.PI;
        while (a <= -Math.PI) a += 2 * Math.PI;
        return a;
    }
}

/// <summary>A floor plan (DWG, DXF or a page of a PDF) placed in the model view.</summary>
public sealed class DrawingInfo
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    /// <summary>File path, relative to the project folder.</summary>
    public string Path { get; set; } = "";
    /// <summary>The page of a PDF, from 0.</summary>
    public int Page { get; set; }
    /// <summary>The model level the plan belongs to.</summary>
    public string? Level { get; set; }
    /// <summary>Height of the plan in the model view (metres, model coordinates).</summary>
    public double Elevation { get; set; }
    public double Scale { get; set; } = 1;
    public double Rotation { get; set; }
    public double Tx { get; set; }
    public double Ty { get; set; }
    public double Opacity { get; set; } = 0.85;
    public bool Visible { get; set; } = true;
    /// <summary>True once the plan has been aligned with two points (otherwise it is only roughly placed).</summary>
    public bool Aligned { get; set; }
    /// <summary>Names of layers that are switched off, one per line.</summary>
    public string? HiddenLayers { get; set; }

    public Similarity2D Transform
    {
        get => new(Scale, Rotation, Tx, Ty);
        set { Scale = value.Scale; Rotation = value.Rotation; Tx = value.Tx; Ty = value.Ty; }
    }

    public HashSet<string> HiddenLayerSet
    {
        get => new((HiddenLayers ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);
        set => HiddenLayers = value.Count == 0 ? null : string.Join("\n", value.OrderBy(v => v, StringComparer.OrdinalIgnoreCase));
    }

    public DrawingInfo Clone() => (DrawingInfo)MemberwiseClone();
}

/// <summary>An IFC model of the project; a project can have several, shown together.</summary>
public sealed class ModelInfo
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    /// <summary>The current IFC file, relative to the project folder.</summary>
    public string Path { get; set; } = "";
    public DateTime AddedAt { get; set; }
    /// <summary>When the current file was loaded (added or updated).</summary>
    public DateTime UpdatedAt { get; set; }
    public bool Visible { get; set; } = true;
    /// <summary>The number of the current file: 1 for the first one, one more with every update.</summary>
    public int Version { get; set; } = 1;
}

/// <summary>An earlier file of a model, kept so an update can be undone.</summary>
public sealed class ModelVersion
{
    public long Id { get; set; }
    public long ModelId { get; set; }
    public string Path { get; set; } = "";
    /// <summary>When this file was loaded into the project.</summary>
    public DateTime LoadedAt { get; set; }
    /// <summary>When it was replaced by a newer file.</summary>
    public DateTime ReplacedAt { get; set; }
    /// <summary>The number the file had while it was the current one.</summary>
    public int Number { get; set; } = 1;
}
