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

    [Fact]
    public void Cube_has_12_edges_not_the_face_diagonals()
    {
        var edges = EdgeFinder.Find(Cube());
        Assert.Equal(24, edges.Length); // 12 edges, 2 points each
        // No diagonal: every edge is parallel to an axis
        for (int i = 0; i < edges.Length; i += 2)
        {
            var d = edges[i + 1] - edges[i];
            int axes = (Math.Abs(d.X) > 1e-9 ? 1 : 0) + (Math.Abs(d.Y) > 1e-9 ? 1 : 0) + (Math.Abs(d.Z) > 1e-9 ? 1 : 0);
            Assert.Equal(1, axes);
        }
    }

    [Fact]
    public void Edges_are_cut_by_planes()
    {
        var edges = EdgeFinder.Find(Cube());
        var pts = new Point3DCollection();
        EdgeFinder.ClipInto(edges, new[] { new ClipPlane(new Vector3D(1, 0, 0), 0.5) }, pts);
        Assert.All(pts, p => Assert.True(p.X <= 0.5 + 1e-9));
        // 4 edges along X are halved, the 4 at x = 0 stay, the 4 at x = 1 are gone
        Assert.Equal(16, pts.Count);
    }

    [Fact]
    public void Section_outline_of_an_oblique_plane_stays_in_the_box()
    {
        var box = new Rect3D(0, 0, 0, 10, 8, 3);
        var n = new Vector3D(1, 1, 1); n.Normalize();
        var outline = ModelView.PlaneOutline(new Point3D(5, 4, 1.5), n, box);
        Assert.InRange(outline.Length, 3, 6);
        foreach (var p in outline)
        {
            Assert.InRange(Vector3D.DotProduct(n, p - new Point3D(5, 4, 1.5)), -1e-6, 1e-6); // on the plane
            Assert.InRange(p.X, -1, 11);
            Assert.InRange(p.Z, -1, 4);
        }
    }
}
