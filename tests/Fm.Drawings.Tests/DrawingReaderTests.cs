using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using ACadSharp.Types.Units;
using CSMath;
using Fm.Drawings;

public sealed class DrawingReaderTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"fm-plan-{Guid.NewGuid():N}.dxf");

    public void Dispose()
    {
        if (File.Exists(_path)) File.Delete(_path);
    }

    /// <summary>A 10 x 8 m room drawn in millimetres, with a door block and a column.</summary>
    internal static CadDocument SamplePlan()
    {
        var doc = new CadDocument();
        doc.Header.InsUnits = UnitsType.Millimeters;
        var walls = new Layer("A-WALL") { Color = new Color(1) };
        var doors = new Layer("A-DOOR") { Color = new Color(3) };
        var dims = new Layer("A-DIMS") { Color = new Color(5), IsOn = false };
        doc.Layers.Add(walls);
        doc.Layers.Add(doors);
        doc.Layers.Add(dims);

        doc.Entities.Add(new LwPolyline(new[] { new XY(0, 0), new XY(10000, 0), new XY(10000, 8000), new XY(0, 8000) }.Select(p => new LwPolyline.Vertex(p)))
        {
            IsClosed = true, Layer = walls,
        });
        doc.Entities.Add(new Circle { Center = new XYZ(5000, 4000, 0), Radius = 200, Layer = walls });
        doc.Entities.Add(new Line { StartPoint = new XYZ(0, -1000, 0), EndPoint = new XYZ(10000, -1000, 0), Layer = dims });

        // A door block drawn on layer 0: it takes the layer of the reference.
        var door = new BlockRecord("DOOR-900");
        door.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(900, 0, 0) });
        door.Entities.Add(new Arc { Center = new XYZ(0, 0, 0), Radius = 900, StartAngle = 0, EndAngle = Math.PI / 2 });
        doc.BlockRecords.Add(door);
        doc.Entities.Add(new Insert(door) { InsertPoint = new XYZ(2000, 0, 0), Layer = doors });
        doc.Entities.Add(new Insert(door) { InsertPoint = new XYZ(10000, 3000, 0), Rotation = Math.PI / 2, Layer = doors });
        return doc;
    }

    [Fact]
    public void Reads_lines_blocks_layers_and_units_from_dxf()
    {
        DxfWriter.Write(_path, SamplePlan());
        var d = DrawingReader.Read(_path);

        Assert.Equal(0.001, d.MetersPerUnit);
        Assert.Equal("mm", d.UnitsName);
        Assert.Contains(d.Layers, l => l.Name == "A-WALL" && l.R == 255 && l.G == 0 && l.IsOn);
        Assert.Contains(d.Layers, l => l.Name == "A-DIMS" && !l.IsOn);

        var doorLayer = d.Layers.ToList().FindIndex(l => l.Name == "A-DOOR");
        var doorLines = d.Lines.Where(l => l.Layer == doorLayer).ToList();
        Assert.Equal(4, doorLines.Count); // 2 blocks × (line + arc)

        // The rotated door: its leaf goes up from (10000, 3000) to (10000, 3900).
        Assert.Contains(doorLines, l => l.PointCount == 2
            && Math.Abs(l.Points[0] - 10000) < 1e-6 && Math.Abs(l.Points[1] - 3000) < 1e-6
            && Math.Abs(l.Points[2] - 10000) < 1e-6 && Math.Abs(l.Points[3] - 3900) < 1e-6);

        // The closed room outline has 5 points (back to the start).
        Assert.Contains(d.Lines, l => l.PointCount == 5);
        Assert.Equal(0, d.MinX, 3);
        Assert.Equal(10000, d.MaxX, 3);
        Assert.Equal(-1000, d.MinY, 3);
        Assert.Equal(8000, d.MaxY, 3);
    }

    [Fact]
    public void Simplify_keeps_corners_and_thins_small_arcs()
    {
        var circle = Enumerable.Range(0, 49).SelectMany(i => new[] { 5000 + 200 * Math.Cos(i * Math.PI / 24), 4000 + 200 * Math.Sin(i * Math.PI / 24) }).ToArray();
        var room = new double[] { 0, 0, 5000, 0, 10000, 0, 10000, 8000, 0, 8000, 0, 0 };
        var dot = new double[] { 100, 100, 100.5, 100.5 };
        var d = new Drawing2D
        {
            Layers = new[] { new DrawingLayer("0", 0, 0, 0, true) },
            Lines = new[] { circle, room, dot }.Select(p => new Polyline2 { Layer = 0, R = 0, G = 0, B = 0, Points = p }).ToList(),
        };
        d.ComputeBounds();
        d.Simplify(10);

        Assert.Equal(2, d.Lines.Count); // the dot is gone
        var c = d.Lines[0].Points;
        Assert.InRange(c.Length / 2, 9, 30);
        for (int i = 0; i < c.Length; i += 2)
            Assert.Equal(200, Math.Sqrt(Math.Pow(c[i] - 5000, 2) + Math.Pow(c[i + 1] - 4000, 2)), 6);
        // The straight middle point of the room's first side goes, the corners stay.
        Assert.Equal(new double[] { 0, 0, 10000, 0, 10000, 8000, 0, 8000, 0, 0 }, d.Lines[1].Points);
        Assert.Equal(49 + 6 + 2, d.RawPointCount);
    }

    [Fact]
    public void Bulge_makes_a_half_circle()
    {
        // Bulge 1 = 180° arc from (0,0) to (2,0) through (1,-1) (clockwise is negative bulge).
        var pts = DrawingReader.Bulged(new[] { (0.0, 0.0, 1.0), (2.0, 0.0, 0.0) }, closed: false);
        for (int i = 0; i < pts.Length; i += 2)
            Assert.Equal(1.0, Math.Sqrt((pts[i] - 1) * (pts[i] - 1) + pts[i + 1] * pts[i + 1]), 6);
        Assert.Contains(Enumerable.Range(0, pts.Length / 2), i => pts[i * 2 + 1] < -0.99);
    }

    [Fact]
    public void Snap_finds_nearest_vertex_within_radius()
    {
        var snap = new SnapIndex(new[] { (0.0, 0.0), (10.0, 0.0), (10.0, 10.0) }, 2);
        Assert.Equal((10.0, 0.0), snap.Nearest(9.2, 0.5, 1.5));
        Assert.Null(snap.Nearest(5, 5, 1));
    }
}
