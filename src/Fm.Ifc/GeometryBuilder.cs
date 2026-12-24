using System.Reflection;
using Xbim.Common.Geometry;
using Xbim.Common.XbimExtensions;
using Xbim.Ifc;
using Xbim.Ifc4.Interfaces;
using Xbim.Geometry.Abstractions;
using Xbim.ModelGeometry.Scene;

namespace Fm.Ifc;

/// <summary>Triangles of one element in one colour. Coordinates are in metres, Z up, centred on the model.</summary>
public sealed class ElementMesh
{
    public required int Label { get; init; }
    public required string IfcType { get; init; }
    public required float R { get; init; }
    public required float G { get; init; }
    public required float B { get; init; }
    public required float A { get; init; }
    public required float[] Positions { get; init; }  // x,y,z,...
    public required float[] Normals { get; init; }    // x,y,z,...
    public required int[] Indices { get; init; }
    public int TriangleCount => Indices.Length / 3;
}

public sealed class ModelGeometry
{
    public required IReadOnlyList<ElementMesh> Meshes { get; init; }
    /// <summary>Offset (in metres) subtracted from the coordinates so the model sits around the origin.</summary>
    public required (double X, double Y, double Z) Offset { get; init; }
    /// <summary>Number of shapes that could not be built and were left out.</summary>
    public int SkippedShapes { get; init; }
    /// <summary>Entity labels of the shapes (representation items) that were left out.</summary>
    public IReadOnlyList<int> SkippedShapeLabels { get; init; } = Array.Empty<int>();
    /// <summary>Which strategy finally produced the geometry (for the log and diagnostics).</summary>
    public string Strategy { get; init; } = "";
    /// <summary>Warnings and errors reported by the geometry engine.</summary>
    public GeometryLog Log { get; init; } = new();
    /// <summary>True if the geometry was read from the cache file instead of being computed.</summary>
    public bool FromCache { get; init; }
}

/// <summary>
/// Builds 3D geometry from an IFC model with the xBIM geometry engine.
/// Note: the engine is a native Windows library, so this only works on Windows.
/// </summary>
public static class GeometryBuilder
{
    private static IReadOnlyList<int> SkippedLabels(SafeGeometryEngine? safe) =>
        safe?.Failed.Keys.OrderBy(k => k).ToList() ?? (IReadOnlyList<int>)Array.Empty<int>();

    private static readonly HashSet<string> SkipTypes = new(StringComparer.OrdinalIgnoreCase) { "IFCOPENINGELEMENT" };

    private static readonly FieldInfo? EngineField =
        typeof(Xbim3DModelContext).GetField("_engine", BindingFlags.Instance | BindingFlags.NonPublic);

    /// <summary>True if the engine can be wrapped (guards against xBIM renaming its private field).</summary>
    public static bool CanWrapEngine => EngineField?.FieldType == typeof(IXbimGeometryEngine);

    /// <summary>
    /// The strategies tried in order. Each wraps the engine so a broken shape is skipped instead of
    /// halting everything. The later ones route every shape through the (wrapped) engine, including
    /// the ones xBIM would otherwise tessellate itself, and switch to the newer engine.
    /// </summary>
    private static readonly (string Name, XGeometryEngineVersion Version, bool FullGeometry)[] Strategies =
    {
        ("V5", XGeometryEngineVersion.V5, false),
        ("V6", XGeometryEngineVersion.V6, false),
        ("V6 full", XGeometryEngineVersion.V6, true),
    };

    /// <param name="logPath">If given, the engine log is written there when shapes were skipped or the build failed.</param>
    public static ModelGeometry Build(IfcModel model, Action<int>? progress = null, CancellationToken ct = default, string? logPath = null)
    {
        var log = new GeometryLog();
        bool ok = false;
        try
        {
            var result = Build(model, log, progress, ct);
            ok = result.SkippedShapes == 0;
            return result;
        }
        finally
        {
            if (!ok && logPath is not null && log.Count > 0)
            {
                try { log.Save(logPath); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
    }

    private static ModelGeometry Build(IfcModel model, GeometryLog log, Action<int>? progress, CancellationToken ct)
    {
        var store = model.Store;
        Xbim3DModelContext? ctx = null;
        SafeGeometryEngine? safe = null;
        string strategy = "";
        Exception? lastError = null;

        foreach (var (name, version, full) in Strategies)
        {
            ct.ThrowIfCancellationRequested();
            log.Write("INFO", $"Creating geometry with strategy {name}");
            try
            {
                var c = new Xbim3DModelContext(store, log, version);
                if (int.TryParse(Environment.GetEnvironmentVariable("FM_THREADS"), out var th) && th > 0) c.MaxThreads = th;
                safe = WrapEngine(c, log);
                c.CreateContext((p, _) => progress?.Invoke(Math.Clamp(p, 0, 100) * 8 / 10), true, full);
                ctx = c;
                strategy = name;
                break;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                lastError = ex;
                log.Write("ERROR", $"Strategy {name} failed: {Describe(ex)}");
            }
        }

        if (ctx is null)
            throw new InvalidOperationException(
                "The 3D geometry could not be created: " + (lastError is null ? "unknown error" : Describe(lastError)), lastError);

        double toMeters = 1.0 / store.ModelFactors.OneMeter;
        var colourMap = new XbimColourMap(StandardColourMaps.IfcProductTypeMap);
        var styleColours = new Dictionary<int, XbimColour>();
        var shapes = new Dictionary<int, XbimShapeTriangulation?>();
        var pieces = new List<(int Label, string Type, XbimColour Colour, XbimShapeTriangulation Tri)>();

        double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;

        var instances = ctx.ShapeInstances()
            .Where(i => i.RepresentationType == XbimGeometryRepresentationType.OpeningsAndAdditionsIncluded)
            .ToList();

        for (int n = 0; n < instances.Count; n++)
        {
            ct.ThrowIfCancellationRequested();
            var inst = instances[n];
            var type = store.Metadata.ExpressType(inst.IfcTypeId);
            if (type is null || SkipTypes.Contains(type.ExpressNameUpper)) continue;

            if (!shapes.TryGetValue(inst.ShapeGeometryLabel, out var local))
            {
                local = ReadShape(ctx, inst.ShapeGeometryLabel);
                shapes[inst.ShapeGeometryLabel] = local;
            }
            if (local is null) continue;

            var tri = local.Transform(inst.Transformation);
            foreach (var v in tri.Vertices)
            {
                minX = Math.Min(minX, v.X); minY = Math.Min(minY, v.Y); minZ = Math.Min(minZ, v.Z);
                maxX = Math.Max(maxX, v.X); maxY = Math.Max(maxY, v.Y); maxZ = Math.Max(maxZ, v.Z);
            }
            pieces.Add((inst.IfcProductLabel, type.ExpressNameUpper, ColourOf(store, inst, type.Name, colourMap, styleColours), tri));

            if (n % 200 == 0) progress?.Invoke(80 + n * 15 / Math.Max(1, instances.Count));
        }

        int skipped = safe?.Failed.Count ?? 0;
        if (pieces.Count == 0)
            return new ModelGeometry { Meshes = Array.Empty<ElementMesh>(), Offset = (0, 0, 0), SkippedShapes = skipped, SkippedShapeLabels = SkippedLabels(safe), Strategy = strategy, Log = log };

        // Centre in double precision: Revit coordinates can be huge (survey coordinates), so shift them before going to float.
        double cx = (minX + maxX) / 2, cy = (minY + maxY) / 2, cz = minZ;

        var meshes = pieces
            .GroupBy(p => (p.Label, ColourKey(p.Colour)))
            .Select(g => ToMesh(g.Key.Label, g.First().Type, g.First().Colour, g.Select(p => p.Tri), cx, cy, cz, toMeters))
            .Where(m => m.Indices.Length > 0)
            .ToList();

        progress?.Invoke(100);
        return new ModelGeometry
        {
            Meshes = meshes,
            Offset = (cx * toMeters, cy * toMeters, cz * toMeters),
            SkippedShapes = skipped,
            SkippedShapeLabels = SkippedLabels(safe),
            Strategy = strategy,
            Log = log,
        };
    }

    /// <summary>Replaces the context's engine with <see cref="SafeGeometryEngine"/>. Returns null if xBIM changed internally.</summary>
    private static SafeGeometryEngine? WrapEngine(Xbim3DModelContext ctx, GeometryLog log)
    {
        if (EngineField?.GetValue(ctx) is not { } engine) return null;
        // Keep the most specific interface the engine implements, so casts inside xBIM still work.
        Type iface = engine is IXGeometryEngineV6 ? typeof(IXGeometryEngineV6) : typeof(IXbimGeometryEngine);
        var wrapped = SafeGeometryEngine.Wrap(iface, engine, log, out var proxy);
        EngineField.SetValue(ctx, wrapped);
        return proxy;
    }

    private static string Describe(Exception ex)
    {
        var parts = new List<string>();
        for (var e = ex; e is not null; e = e.InnerException)
        {
            if (e is AggregateException agg && agg.InnerExceptions.Count > 1)
            {
                parts.Add(e.Message);
                parts.AddRange(agg.InnerExceptions.Take(3).Select(i => $"{i.GetType().Name}: {i.Message}"));
                break;
            }
            parts.Add($"{e.GetType().Name}: {e.Message}");
        }
        return string.Join(" -> ", parts.Distinct());
    }

    private static XbimShapeTriangulation? ReadShape(Xbim3DModelContext ctx, int shapeLabel)
    {
        var geom = ctx.ShapeGeometry(shapeLabel);
        if (geom is null || geom.Format != XbimGeometryType.PolyhedronBinary) return null;
        var data = ((IXbimShapeGeometryData)geom).ShapeData;
        if (data is null || data.Length == 0) return null;
        using var br = new BinaryReader(new MemoryStream(data));
        var tri = br.ReadShapeTriangulation();
        // xBIM v6 may store the shape relative to a local displacement
        if (geom.LocalShapeDisplacement is { } d)
            tri = tri.Transform(XbimMatrix3D.CreateTranslation(d.X, d.Y, d.Z));
        return tri;
    }

    private static XbimColour ColourOf(IfcStore store, XbimShapeInstance inst, string typeName, XbimColourMap map, Dictionary<int, XbimColour> cache)
    {
        if (inst.HasStyle && inst.StyleLabel > 0)
        {
            if (!cache.TryGetValue(inst.StyleLabel, out var c))
            {
                c = store.Instances[inst.StyleLabel] is IIfcSurfaceStyle style ? new XbimColour(style) : map[typeName];
                cache[inst.StyleLabel] = c;
            }
            return c;
        }
        return map[typeName];
    }

    private static (int, int, int, int) ColourKey(XbimColour c) =>
        ((int)(c.Red * 255), (int)(c.Green * 255), (int)(c.Blue * 255), (int)(c.Alpha * 255));

    private static ElementMesh ToMesh(int label, string type, XbimColour colour, IEnumerable<XbimShapeTriangulation> tris,
        double cx, double cy, double cz, double scale)
    {
        var pos = new List<float>();
        var nor = new List<float>();
        var idx = new List<int>();
        var faceMap = new Dictionary<int, int>();

        foreach (var tri in tris)
        {
            var verts = tri.Vertices;
            foreach (var face in tri.Faces)
            {
                var indices = face.Indices;
                var normals = face.Normals;
                bool planar = normals.Count == 1 || face.IsPlanar;
                faceMap.Clear();
                for (int k = 0; k < indices.Count; k++)
                {
                    int vi = indices[k];
                    if (planar && faceMap.TryGetValue(vi, out var existing))
                    {
                        idx.Add(existing);
                        continue;
                    }
                    var p = verts[vi];
                    var nv = normals.Count == 0 ? new XbimVector3D(0, 0, 1)
                        : (planar ? normals[0] : normals[Math.Min(k, normals.Count - 1)]).Normal;
                    int newIndex = pos.Count / 3;
                    pos.Add((float)((p.X - cx) * scale));
                    pos.Add((float)((p.Y - cy) * scale));
                    pos.Add((float)((p.Z - cz) * scale));
                    nor.Add((float)nv.X); nor.Add((float)nv.Y); nor.Add((float)nv.Z);
                    idx.Add(newIndex);
                    if (planar) faceMap[vi] = newIndex;
                }
            }
        }

        return new ElementMesh
        {
            Label = label,
            IfcType = type,
            R = colour.Red, G = colour.Green, B = colour.Blue,
            A = colour.Alpha <= 0 ? 1f : colour.Alpha,
            Positions = pos.ToArray(),
            Normals = nor.ToArray(),
            Indices = idx.ToArray(),
        };
    }
}
