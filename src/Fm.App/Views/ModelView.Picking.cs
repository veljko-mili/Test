using System.Windows;
using System.Windows.Media.Media3D;
using HelixToolkit.Wpf;

namespace Fm.App.Views;

/// <summary>
/// What is under the mouse: a ray from the eye through the pixel, tested against the shown parts.
/// It works the same whoever draws the model (WPF or the graphics card): chunks are skipped by their bounds,
/// then parts by theirs, and only the triangles of the parts the ray passes are tested.
/// </summary>
public partial class ModelView
{
    internal sealed record ModelHit(GeometryModel3D Part, Point3D Point, Vector3D Normal, double Distance);

    /// <summary>The nearest shown part under a point of the 3D view.</summary>
    private ModelHit? Pick(Point screen)
    {
        var ray = Viewport3DHelper.GetRay(Viewport.Viewport, screen);
        if (ray is null) return null;
        // An orthographic camera's ray starts at the camera plane, which may be inside the model: start behind it
        var origin = ray.Origin;
        if (Viewport.Camera is OrthographicCamera && !_root.Bounds.IsEmpty)
        {
            var b = _root.Bounds;
            var size = new Vector3D(b.SizeX, b.SizeY, b.SizeZ).Length;
            var d = ray.Direction; d.Normalize();
            origin -= d * size * 2;
        }
        return Pick(origin, ray.Direction);
    }

    /// <summary>The nearest shown part along a ray (also used to walk through the building).</summary>
    internal ModelHit? Pick(Point3D origin, Vector3D direction, double maxDistance = double.PositiveInfinity, Func<GeometryModel3D, bool>? skip = null)
    {
        if (direction.LengthSquared < 1e-24) return null;
        direction.Normalize();
        var candidates = new List<(double T, Chunk C)>();
        foreach (var c in _chunks)
        {
            if (c.Bounds.IsEmpty || !_display.Children.Contains(c.Layer)) continue;
            if (RayBox(origin, direction, c.Bounds, out var t) && t <= maxDistance) candidates.Add((t, c));
        }
        candidates.Sort((a, b) => a.T.CompareTo(b.T));

        ModelHit? best = null;
        double bestT = maxDistance;
        foreach (var (tc, c) in candidates)
        {
            if (tc > bestT) break;
            foreach (var gm in c.Parts)
            {
                if (gm.Material is null || gm.Geometry is not MeshGeometry3D mesh) continue;
                if (skip?.Invoke(gm) == true) continue;
                if (!RayBox(origin, direction, mesh.Bounds, out var tb) || tb > bestT) continue;
                var fast = FastMesh.Of(mesh);
                var pos = fast.Positions;
                var idx = fast.Indices;
                for (int g = 0, groups = Math.Max(1, fast.Groups.Length); g < groups; g++)
                {
                    if (fast.Groups.Length > 0 && (!RayBox(origin, direction, fast.Groups[g], out var tg) || tg > bestT)) continue;
                    var (from, to) = fast.Range(g);
                    for (int i = from; i < to; i += 3)
                    {
                        var a = pos[idx[i]];
                        var b = pos[idx[i + 1]];
                        var cc = pos[idx[i + 2]];
                        if (RayTriangle(origin, direction, a, b, cc, out var t) && t < bestT && t >= 0)
                        {
                            bestT = t;
                            var n = Vector3D.CrossProduct(b - a, cc - a);
                            if (n.LengthSquared > 1e-24) n.Normalize();
                            best = new ModelHit(gm, origin + direction * t, n, t);
                        }
                    }
                }
            }
        }
        return best;
    }

    internal ModelHit? PickForTests(Point screen) => Pick(screen);

    /// <summary>The element (label) under a point of the 3D view.</summary>
    private int? PickLabel(Point screen) =>
        Pick(screen) is { } hit && _labelByModel.TryGetValue(hit.Part, out var label) ? label : null;

    private static bool RayBox(Point3D o, Vector3D d, Rect3D box, out double tEnter)
    {
        double t0 = 0, t1 = double.PositiveInfinity;
        tEnter = 0;
        if (!Slab(o.X, d.X, box.X, box.X + box.SizeX, ref t0, ref t1)) return false;
        if (!Slab(o.Y, d.Y, box.Y, box.Y + box.SizeY, ref t0, ref t1)) return false;
        if (!Slab(o.Z, d.Z, box.Z, box.Z + box.SizeZ, ref t0, ref t1)) return false;
        tEnter = t0;
        return true;

        static bool Slab(double o, double d, double min, double max, ref double t0, ref double t1)
        {
            const double pad = 1e-6;
            min -= pad; max += pad;
            if (Math.Abs(d) < 1e-15) return o >= min && o <= max;
            double a = (min - o) / d, b = (max - o) / d;
            if (a > b) (a, b) = (b, a);
            if (a > t0) t0 = a;
            if (b < t1) t1 = b;
            return t0 <= t1;
        }
    }

    /// <summary>Möller–Trumbore, both sides of the triangle.</summary>
    private static bool RayTriangle(Point3D o, Vector3D d, Point3D a, Point3D b, Point3D c, out double t)
    {
        t = 0;
        var e1 = b - a;
        var e2 = c - a;
        var p = Vector3D.CrossProduct(d, e2);
        var det = Vector3D.DotProduct(e1, p);
        if (Math.Abs(det) < 1e-14) return false;
        var inv = 1 / det;
        var s = o - a;
        var u = Vector3D.DotProduct(s, p) * inv;
        if (u < 0 || u > 1) return false;
        var q = Vector3D.CrossProduct(s, e1);
        var v = Vector3D.DotProduct(d, q) * inv;
        if (v < 0 || u + v > 1) return false;
        t = Vector3D.DotProduct(e2, q) * inv;
        return t >= 0;
    }
}
