using System.Windows.Media.Media3D;
using Fm.App.Views;
using Fm.Ifc;

/// <summary>Drawing less: the hidden check and the coarse copies for far away.</summary>
public class CullingTests
{
    private static ModelView.DepthView Camera() =>
        // At (0,-10,1.5) looking along +Y, 60° wide, a 1000×600 view
        new(new Point3D(0, -10, 1.5), new Vector3D(0, 1, 0), new Vector3D(0, 0, 1), false,
            1000 / (2 * Math.Tan(30 * Math.PI / 180)), 1000, 600);

    /// <summary>A wall 6 m wide and 4 m high at y = 0.</summary>
    private static float[] Wall() => new float[]
    {
        -3, 0, -1,  3, 0, -1,  3, 0, 3,
        -3, 0, -1,  3, 0, 3,  -3, 0, 3,
    };

    [Fact]
    public void A_box_behind_a_wall_is_hidden_and_others_are_not()
    {
        var boxes = new[]
        {
            new Rect3D(-1, 2, 0, 2, 2, 2),     // behind the wall
            new Rect3D(-1, -5, 0, 2, 2, 2),    // in front of it
            new Rect3D(-1, -1, 0, 2, 2, 2),    // through it
            new Rect3D(-20, 30, 0, 2, 2, 8),   // behind, but beside the wall: seen past its end
            new Rect3D(-1, -11, 0, 2, 2, 2),   // around the eye
        };
        var hidden = ModelView.OcclusionTest(Wall(), boxes, Camera());
        Assert.Equal(new[] { true, false, false, false, false }, hidden);
        // Without the wall nothing is hidden
        Assert.All(ModelView.OcclusionTest(Array.Empty<float>(), boxes, Camera()), Assert.False);
    }

    [Fact]
    public void A_wall_with_a_gap_does_not_hide_what_is_seen_through_the_gap()
    {
        // Two halves with a 2 m gap in the middle (like a wide door)
        var wall = new float[]
        {
            -10, 0, -5,  -1, 0, -5,  -1, 0, 5,    -10, 0, -5,  -1, 0, 5,  -10, 0, 5,
              1, 0, -5,  10, 0, -5,  10, 0, 5,      1, 0, -5,  10, 0, 5,    1, 0, 5,
        };
        var hidden = ModelView.OcclusionTest(wall, new[] { new Rect3D(-0.5, 3, 0, 1, 1, 1), new Rect3D(4, 3, 0, 1, 1, 1) }, Camera());
        Assert.Equal(new[] { false, true }, hidden);
    }

    [Fact]
    public void Complex_elements_get_a_coarse_copy_and_simple_ones_do_not()
    {
        // A pipe: a cylinder of 48 sides and 20 rings
        var pos = new List<float>();
        var nor = new List<float>();
        var idx = new List<int>();
        int sides = 48, rings = 20;
        for (int r = 0; r <= rings; r++)
            for (int s = 0; s < sides; s++)
            {
                double a = 2 * Math.PI * s / sides;
                pos.AddRange(new[] { (float)(0.1 * Math.Cos(a)), (float)(0.1 * Math.Sin(a)), r * 0.2f });
                nor.AddRange(new[] { (float)Math.Cos(a), (float)Math.Sin(a), 0f });
            }
        for (int r = 0; r < rings; r++)
            for (int s = 0; s < sides; s++)
            {
                int a = r * sides + s, b = r * sides + (s + 1) % sides, c = a + sides, d = b + sides;
                idx.AddRange(new[] { a, b, d, a, d, c });
            }
        var pipe = new ElementMesh { Label = 1, IfcType = "IFCPIPESEGMENT", R = 1, G = 1, B = 1, A = 1, Positions = pos.ToArray(), Normals = nor.ToArray(), Indices = idx.ToArray() };
        var coarse = MeshSimplifier.Coarse(pipe, new Vector3D(0, 0, 5));
        Assert.NotNull(coarse);
        Assert.True(coarse!.TriangleIndices.Count < idx.Count / 2, $"{coarse.TriangleIndices.Count / 3} of {idx.Count / 3} triangles");
        // It stays where the pipe is (moved by the shift)
        Assert.InRange(coarse.Bounds.Z, 4.9, 5.3); // corners are averaged: a little inside
        Assert.InRange(coarse.Bounds.SizeZ, 3.4, 4.1);

        var box = new ElementMesh { Label = 2, IfcType = "IFCWALL", R = 1, G = 1, B = 1, A = 1, Positions = new float[] { 0, 0, 0, 1, 0, 0, 1, 1, 0 }, Normals = new float[] { 0, 0, 1, 0, 0, 1, 0, 0, 1 }, Indices = new[] { 0, 1, 2 } };
        Assert.Null(MeshSimplifier.Coarse(box, new Vector3D()));
    }

    [Fact]
    public void Edges_get_thinner_with_distance_and_then_disappear()
    {
        Assert.Equal(1, ModelView.EdgeThickness(-1, -1));      // not known yet: in full
        Assert.Equal(1, ModelView.EdgeThickness(100, 300));    // near
        Assert.Equal(0, ModelView.EdgeThickness(1.5, 300));      // very far, also for large elements
        Assert.Equal(0, ModelView.EdgeThickness(20, 10));      // small on the screen
        double last = 0;
        for (double ppm = 2; ppm < 40; ppm++)
        {
            var t = ModelView.EdgeThickness(ppm, 1000);
            Assert.True(t >= last);
            last = t;
        }
        Assert.Equal(1, last);
    }
}
