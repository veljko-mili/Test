using System.Windows.Media;
using System.Windows.Media.Media3D;
using Fm.App.Views;

public class MeshClipperTests
{
    /// <summary>A unit cube from (0,0,0) to (1,1,1).</summary>
    private static MeshGeometry3D Cube()
    {
        var m = new MeshGeometry3D();
        // 6 faces, 4 corners each, outward normals
        (Vector3D N, Point3D[] P)[] faces =
        {
            (new(-1, 0, 0), new Point3D[] { new(0, 0, 0), new(0, 0, 1), new(0, 1, 1), new(0, 1, 0) }),
            (new(1, 0, 0), new Point3D[] { new(1, 0, 0), new(1, 1, 0), new(1, 1, 1), new(1, 0, 1) }),
            (new(0, -1, 0), new Point3D[] { new(0, 0, 0), new(1, 0, 0), new(1, 0, 1), new(0, 0, 1) }),
            (new(0, 1, 0), new Point3D[] { new(0, 1, 0), new(0, 1, 1), new(1, 1, 1), new(1, 1, 0) }),
            (new(0, 0, -1), new Point3D[] { new(0, 0, 0), new(0, 1, 0), new(1, 1, 0), new(1, 0, 0) }),
            (new(0, 0, 1), new Point3D[] { new(0, 0, 1), new(1, 0, 1), new(1, 1, 1), new(0, 1, 1) }),
        };
        foreach (var (n, p) in faces)
        {
            int k = m.Positions.Count;
            foreach (var c in p) { m.Positions.Add(c); m.Normals.Add(n); }
            foreach (var i in new[] { 0, 1, 2, 0, 2, 3 }) m.TriangleIndices.Add(k + i);
        }
        m.Freeze();
        return m;
    }

    [Fact]
    public void Classifies_boxes_against_planes()
    {
        var box = new Rect3D(0, 0, 0, 1, 1, 1);
        var keepBelowX = new ClipPlane(new Vector3D(1, 0, 0), 0.5);
        Assert.Equal(ClipState.Cut, MeshClipper.Classify(box, new[] { keepBelowX }));
        Assert.Equal(ClipState.Whole, MeshClipper.Classify(box, new[] { new ClipPlane(new Vector3D(1, 0, 0), 2) }));
        Assert.Equal(ClipState.Out, MeshClipper.Classify(box, new[] { new ClipPlane(new Vector3D(1, 0, 0), -1) }));
        // Out by any plane wins over cut by another
        Assert.Equal(ClipState.Out, MeshClipper.Classify(box, new[] { keepBelowX, new ClipPlane(new Vector3D(0, 0, -1), -3) }));
    }

    [Fact]
    public void Clips_a_cube_in_half()
    {
        var cut = MeshClipper.Clip(Cube(), new[] { new ClipPlane(new Vector3D(1, 0, 0), 0.5) });
        Assert.NotNull(cut);
        Assert.True(cut!.IsFrozen);
        Assert.All(cut.Positions, p => Assert.True(p.X <= 0.5 + 1e-9, $"{p} is on the removed side"));
        Assert.Contains(cut.Positions, p => Math.Abs(p.X - 0.5) < 1e-9);
        Assert.Contains(cut.Positions, p => Math.Abs(p.X) < 1e-9);
        Assert.Equal(cut.Positions.Count, cut.Normals.Count);
        Assert.Equal(0.5, cut.Bounds.SizeX, 9);
        Assert.Equal(1, cut.Bounds.SizeY, 9);
    }

    [Fact]
    public void Two_planes_keep_a_slab_and_nothing_left_gives_null()
    {
        var slab = MeshClipper.Clip(Cube(), new[]
        {
            new ClipPlane(new Vector3D(0, 0, 1), 0.7),
            new ClipPlane(new Vector3D(0, 0, -1), -0.2),
        });
        Assert.NotNull(slab);
        Assert.Equal(0.2, slab!.Bounds.Z, 9);
        Assert.Equal(0.5, slab.Bounds.SizeZ, 9);
        Assert.Null(MeshClipper.Clip(Cube(), new[] { new ClipPlane(new Vector3D(0, 1, 0), -0.1) }));
    }
}
