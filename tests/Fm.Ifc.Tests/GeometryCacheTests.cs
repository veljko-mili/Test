using Fm.Ifc;
using Xunit;

namespace Fm.Ifc.Tests;

public class GeometryCacheTests
{
    private static ModelGeometry Sample() => new()
    {
        Meshes = new[]
        {
            new ElementMesh
            {
                Label = 42, IfcType = "IFCWALLSTANDARDCASE", R = 0.5f, G = 0.25f, B = 1f, A = 1f,
                Positions = new[] { 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f, 0f },
                Normals = new[] { 0f, 0f, 1f, 0f, 0f, 1f, 0f, 0f, 1f },
                Indices = new[] { 0, 1, 2 },
            },
            new ElementMesh
            {
                Label = 7, IfcType = "IFCWINDOW", R = 0.1f, G = 0.2f, B = 0.3f, A = 0.4f,
                Positions = Enumerable.Range(0, 3000).Select(i => i * 0.5f).ToArray(),
                Normals = Enumerable.Range(0, 3000).Select(i => (i % 3) == 2 ? 1f : 0f).ToArray(),
                Indices = Enumerable.Range(0, 1000).ToArray(),
            },
        },
        Offset = (1234567.25, -98765.5, 12.75),
        SkippedShapes = 2,
        SkippedShapeLabels = new[] { 11, 13 },
        Strategy = "V6",
    };

    private static string NewIfc(string dir, int size = 300_000)
    {
        var path = Path.Combine(dir, "model.ifc");
        var data = new byte[size];
        new Random(1).NextBytes(data);
        File.WriteAllBytes(path, data);
        return path;
    }

    [Fact]
    public void Saved_geometry_is_read_back_exactly()
    {
        var dir = Directory.CreateTempSubdirectory("fm-geom-").FullName;
        var ifc = NewIfc(dir);
        var g = Sample();
        Assert.True(GeometryCache.Save(ifc, g));
        Assert.True(File.Exists(GeometryCache.PathFor(ifc)));
        Assert.Empty(Directory.GetFiles(dir, "*.tmp"));

        var r = GeometryCache.TryLoad(ifc);
        Assert.NotNull(r);
        Assert.True(r!.FromCache);
        Assert.False(g.FromCache);
        Assert.Equal(g.Offset, r.Offset);
        Assert.Equal(2, r.SkippedShapes);
        Assert.Equal(new[] { 11, 13 }, r.SkippedShapeLabels);
        Assert.Equal("V6", r.Strategy);
        Assert.Equal(2, r.Meshes.Count);
        for (int i = 0; i < 2; i++)
        {
            var a = g.Meshes[i];
            var b = r.Meshes[i];
            Assert.Equal(a.Label, b.Label);
            Assert.Equal(a.IfcType, b.IfcType);
            Assert.Equal((a.R, a.G, a.B, a.A), (b.R, b.G, b.B, b.A));
            Assert.Equal(a.Positions, b.Positions);
            Assert.Equal(a.Normals, b.Normals);
            Assert.Equal(a.Indices, b.Indices);
        }
        Directory.Delete(dir, true);
    }

    [Fact]
    public void Cache_of_another_file_is_not_used()
    {
        var dir = Directory.CreateTempSubdirectory("fm-geom-").FullName;
        var ifc = NewIfc(dir);
        Assert.True(GeometryCache.Save(ifc, Sample()));

        // Same size and date, other content (e.g. a file copied over it keeping the date)
        var time = File.GetLastWriteTimeUtc(ifc);
        var bytes = File.ReadAllBytes(ifc);
        bytes[^10] ^= 0xFF;
        File.WriteAllBytes(ifc, bytes);
        File.SetLastWriteTimeUtc(ifc, time);
        Assert.Null(GeometryCache.TryLoad(ifc));

        // A new export (other size)
        Assert.True(GeometryCache.Save(ifc, Sample()));
        Assert.NotNull(GeometryCache.TryLoad(ifc));
        NewIfc(dir, 310_000);
        Assert.Null(GeometryCache.TryLoad(ifc));

        // Only the date changed
        Assert.True(GeometryCache.Save(ifc, Sample()));
        File.SetLastWriteTimeUtc(ifc, DateTime.UtcNow.AddMinutes(5));
        Assert.Null(GeometryCache.TryLoad(ifc));
        Directory.Delete(dir, true);
    }

    [Fact]
    public void Broken_or_missing_cache_is_ignored()
    {
        var dir = Directory.CreateTempSubdirectory("fm-geom-").FullName;
        var ifc = NewIfc(dir);
        Assert.Null(GeometryCache.TryLoad(ifc));
        Assert.True(GeometryCache.Save(ifc, Sample()));
        var cache = GeometryCache.PathFor(ifc);
        var bytes = File.ReadAllBytes(cache);
        File.WriteAllBytes(cache, bytes[..(bytes.Length / 2)]); // cut in half
        Assert.Null(GeometryCache.TryLoad(ifc));
        GeometryCache.Delete(ifc);
        Assert.False(File.Exists(cache));
        Directory.Delete(dir, true);
    }
}
