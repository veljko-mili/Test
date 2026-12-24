using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using Fm.App.Views;
using Xunit;

public class ViewCubeTests
{
    private static void Sta(Action action)
    {
        Exception? error = null;
        var t = new Thread(() => { try { action(); } catch (Exception ex) { error = ex; } });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (error is not null) throw new Exception(error.ToString());
    }

    private static ViewCube Cube(double yaw, double pitch)
    {
        var c = new ViewCube();
        c.Measure(new Size(160, 160));
        c.Arrange(new Rect(0, 0, 160, 160));
        Look(c, yaw, pitch);
        return c;
    }

    private static void Look(ViewCube c, double yaw, double pitch)
    {
        var (look, up) = ViewCube.Directions(yaw, pitch);
        c.SetCamera(look * 7, up);
    }

    private static List<ViewCube.Region> All(ViewCube c)
    {
        var found = new HashSet<ViewCube.Region>();
        for (int x = 0; x < 160; x++)
            for (int y = 0; y < 160; y++)
                found.Add(c.RegionAt(new Point(x, y)));
        return found.ToList();
    }

    [Fact]
    public void Angles_and_directions_agree()
    {
        foreach (var yaw in new[] { -170.0, -90, 0, 35, 90, 180 })
            foreach (var pitch in new[] { -90.0, -40, 0, 60, 90 })
            {
                var (look, up) = ViewCube.Directions(yaw, pitch);
                var back = ViewCube.Angles(look, up);
                Assert.Equal(pitch, back.Pitch, 4);
                Assert.Equal(0, Math.IEEERemainder(back.Yaw - yaw, 360), 4);
            }
    }

    [Fact]
    public void Seen_from_a_corner_three_sides_nine_edges_and_seven_corners_can_be_clicked() => Sta(() =>
    {
        var cubes = All(Cube(135 - 10, -30)).Where(r => r.Part == ViewCube.Part.Cube).ToList(); // from the south-east, above
        int Axes(Vector3D d) => (d.X != 0 ? 1 : 0) + (d.Y != 0 ? 1 : 0) + (d.Z != 0 ? 1 : 0);
        Assert.Equal(3, cubes.Count(r => Axes(r.Direction) == 1));
        Assert.Equal(9, cubes.Count(r => Axes(r.Direction) == 2));
        Assert.Equal(7, cubes.Count(r => Axes(r.Direction) == 3));
        Assert.Contains(cubes, r => r.Direction == new Vector3D(1, -1, 1)); // the corner towards you
    });

    [Fact]
    public void Every_click_leads_to_a_view_from_that_direction() => Sta(() =>
    {
        foreach (var (yaw, pitch) in new[] { (125.0, -30.0), (-60, 25), (90, -90), (0, 0), (90, 90) })
        {
            var c = Cube(yaw, pitch);
            foreach (var r in All(c).Where(r => r.Part is ViewCube.Part.Cube or ViewCube.Part.Neighbour))
            {
                var w = c.WantedFor(r)!.Value;
                var from = -ViewCube.Directions(w.Yaw, w.Pitch).Look;
                var d = r.Direction; d.Normalize();
                Assert.True((from - d).Length < 1e-6, $"{r} from {yaw},{pitch}");
            }
        }
    });

    [Fact]
    public void From_above_north_is_up_with_four_triangles_and_the_turn_arrow() => Sta(() =>
    {
        var c = Cube(90, -90);
        var all = All(c);
        Assert.Equal(4, all.Count(r => r.Part == ViewCube.Part.Neighbour));
        Assert.Contains(all, r => r.Part == ViewCube.Part.Turn);
        Assert.Contains(all, r => r.Part == ViewCube.Part.Ring);
        // The triangle on the right leads to the view from the east (RIGHT)
        var right = all.Single(r => r.Part == ViewCube.Part.Neighbour && r.Direction == new Vector3D(1, 0, 0));
        Assert.Equal(180, Math.Abs(c.WantedFor(right)!.Value.Yaw), 4);
        // The arrow turns the picture clockwise: north goes from the top to the right
        var w = c.WantedFor(all.First(r => r.Part == ViewCube.Part.Turn))!.Value;
        var (look, up) = ViewCube.Directions(w.Yaw, w.Pitch);
        Assert.True((Vector3D.CrossProduct(look, up) - new Vector3D(0, 1, 0)).Length < 1e-6);
        // Seen from a corner there are no triangles and no arrow
        Assert.DoesNotContain(All(Cube(125, -30)), r => r.Part is ViewCube.Part.Neighbour or ViewCube.Part.Turn);
    });

    [Fact]
    public void Dragging_the_ring_turns_the_view_with_the_mouse() => Sta(() =>
    {
        var c = Cube(90, -90);
        c.ViewWanted += (yaw, pitch, _) => Look(c, yaw, pitch);
        // From N (top) a quarter turn to the right: north is then on the right
        double r = 1.84 * 160 / 4.45;
        c.PressedAt(new Point(80, 80 - r));
        for (int a = 90; a >= 0; a -= 5)
            c.MovedTo(new Point(80 + r * Math.Cos(a * Math.PI / 180), 80 - r * Math.Sin(a * Math.PI / 180)));
        c.ReleasedAt(new Point(80 + r, 80));
        Assert.Equal(180, Math.Abs(c.Yaw), 1);
        Assert.Equal(-90, c.Pitch, 1);
    });

    [Fact]
    public void Hovering_and_drawing_work_from_every_side() => Sta(() =>
    {
        foreach (var yaw in new[] { 0.0, 45, 90, 125, 200, 300 })
            foreach (var pitch in new[] { -90.0, -35, 0, 35, 90 })
            {
                var c = Cube(yaw, pitch);
                for (int x = 0; x < 160; x += 16)
                    for (int y = 0; y < 160; y += 16)
                        c.MovedTo(new Point(x, y));
                c.UpdateLayout();
                var bmp = new RenderTargetBitmap(160, 160, 96, 96, PixelFormats.Pbgra32);
                bmp.Render(c);
                var px = new byte[160 * 160 * 4];
                bmp.CopyPixels(px, 640, 0);
                Assert.True(px.Count(b => b != 0) > 4000, "Nothing drawn");
            }
    });
}

public class DoorwayTests
{
    private static List<Point3D> Box(double angle, Point3D center, double w, double d, double h) =>
        (from x in new[] { -w / 2, w / 2 } from y in new[] { -d / 2, d / 2 } from z in new[] { 0, h }
         select new Point3D(center.X + x * Math.Cos(angle) - y * Math.Sin(angle), center.Y + x * Math.Sin(angle) + y * Math.Cos(angle), center.Z + z)).ToList();

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(33)]
    public void A_doorway_opens_the_wall_at_the_door_only(double degrees)
    {
        var a = degrees * Math.PI / 180;
        var d = Doorway.From(Box(a, new Point3D(10, 5, 3), 1.0, 0.1, 2.1))!;
        Point3D At(double along, double across, double up) =>
            new(10 + along * Math.Cos(a) - across * Math.Sin(a), 5 + along * Math.Sin(a) + across * Math.Cos(a), 3 + up);
        Assert.True(d.Contains(At(0, 0, 1)));
        Assert.True(d.Contains(At(0.4, 0.3, 1.6)));    // inside a thick wall
        Assert.False(d.Contains(At(0.8, 0, 1)));       // the wall next to the door
        Assert.False(d.Contains(At(0, 0.8, 1)));       // something behind it
        Assert.False(d.Contains(At(0, 0, 4)));         // the floor above
    }

    [Fact]
    public void Small_door_parts_are_no_doorways() =>
        Assert.Null(Doorway.From(Box(0, new Point3D(), 0.2, 0.05, 0.1)));

    [Theory]
    [InlineData("IFCDOOR", "anything", true)]
    [InlineData("IFCDOORSTANDARDCASE", null, true)]
    [InlineData("IFCBUILDINGELEMENTPROXY", "M_Door-Passage-Single:0915 x 2134mm", true)]
    [InlineData("IFCBUILDINGELEMENTPROXY", "Klizna vrata 2 krila", true)]
    [InlineData("IFCPLATE", "Curtain Wall Dbl Glass Door", true)]
    [InlineData("IFCBUILDINGELEMENTPROXY", "Outdoor unit", false)]
    [InlineData("IFCWALL", "Wall at door", false)]
    [InlineData("IFCPLATE", "System Panel:Glazed", false)]
    public void Doors_are_known_by_type_or_name(string type, string? name, bool door) => Assert.Equal(door, Doorway.IsDoor(type, name));
}
