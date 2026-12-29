using System.Windows;
using System.Windows.Media.Media3D;
using Fm.Ifc;

namespace Fm.App.Views;

/// <summary>
/// Brings the 3D view to an element so that it is really seen: into the room it is in, a few metres away at eye height,
/// where nothing is in front of it; up at a lamp on the ceiling, down at a socket in the floor.
/// </summary>
public partial class ModelView
{
    private const double LookHeight = 1.6;
    /// <summary>The element you were brought to: it gets a frame.</summary>
    private int? _framed;
    private int _lookNumber;

    /// <summary>The element of the last <see cref="LookAtElementAsync"/>, for tests: was it seen from there?</summary>
    internal (Point3D Eye, bool Seen, string? Room)? LastLook { get; private set; }

    /// <summary>For tests: the shift of the 3D view against the coordinates in the IFC files.</summary>
    internal Vector3D ViewOffset => new(_offset.X, _offset.Y, _offset.Z);

    internal async Task LookAtElementAsync(int label)
    {
        if (_model?.Find(label) is not { } el || !_parts.ContainsKey(label)) return;
        var b = BoundsOf(new[] { label });
        var middle = new Point3D(b.X + b.SizeX / 2, b.Y + b.SizeY / 2, b.Z + b.SizeZ / 2);
        await LookAtPointAsync(middle, LevelOf(el, middle.Z), label);
    }

    internal async Task LookAtPointAsync(Point3D at, string? level, int? label)
    {
        var number = ++_lookNumber;
        var model = _model;
        PlanData? data = null;
        if (level is not null)
            try { data = await PlanOf(level); }
            catch (Exception) { /* then without the room */ }
        if (number != _lookNumber || !ReferenceEquals(model, _model)) return; // something else was asked for meanwhile
        ShowInRoom(at, label, data, walk: false);
    }

    /// <summary>A wider view inside a room: the element and the room around it. Outside it is the normal one.</summary>
    private void SetLens(bool inRoom)
    {
        if (!_walking && Viewport.Camera is PerspectiveCamera cam) cam.FieldOfView = inRoom ? 68 : 45;
    }

    private void FollowPlan(Point3D at, ElementInfo? el, PlanData data)
    {
        if (FollowBox.IsChecked == true) ShowInRoom(at, el?.Label, data, walk: false);
    }

    /// <param name="walk">You stand there and can walk on.</param>
    private void ShowInRoom(Point3D at, int? label, PlanData? data, bool walk, double ms = 500)
    {
        if (_model is null || Viewport.Camera is not ProjectionCamera cam) return;
        if (PlanViewButton.IsChecked == true) PlanViewButton.IsChecked = false;
        cam = (ProjectionCamera)Viewport.Camera;
        var floor = data?.Floor ?? (LevelAt(at.Z) is { } l ? FloorOf(l) : at.Z);
        if (at.Z - floor > 6) floor = at.Z - LookHeight; // e.g. on a high roof
        var (eye, aim, seen) = FindView(at, label, floor, data, cam);
        LastLook = (eye, seen, data?.RoomAt(new Point(eye.X, eye.Y), 0)?.Label);
        _framed = label;
        var look = aim - eye;
        if (look.Length < 0.05) look = new Vector3D(1, 0, 0);
        if (_walking || walk)
        {
            StartWalkAt(new Point3D(eye.X, eye.Y, floor + 0.1), look, floor);
            look = aim - _eye;
            _pitch = Math.Clamp(Math.Atan2(look.Z, Math.Sqrt(look.X * look.X + look.Y * look.Y)) * 180 / Math.PI, -75, 75);
            ApplyWalkCamera();
        }
        else
        {
            StopCubeTurn();
            SetLens(inRoom: true);
            Viewport.SetView(eye, look, new Vector3D(0, 0, 1), ms);
        }
        PlacePins();
    }

    /// <summary>Where to stand, what to look at, and whether it is seen from there.</summary>
    private (Point3D Eye, Point3D Aim, bool Seen) FindView(Point3D at, int? label, double floor, PlanData? data, ProjectionCamera cam)
    {
        bool Own(GeometryModel3D gm) => label is { } l && _labelByModel.TryGetValue(gm, out var x) && x == l;
        var box = label is { } own ? BoundsOf(new[] { own }) : Rect3D.Empty;
        double eyeZ = floor + LookHeight;
        double size = box.IsEmpty ? 0 : Math.Min(6, Math.Max(box.SizeX, Math.Max(box.SizeY, box.SizeZ)));
        // The side of the element that is turned to you: under a lamp, on top of a floor box, at eye height on a wall
        var aim = box.IsEmpty ? new Point3D(at.X, at.Y, Math.Max(at.Z, floor + 0.9)) : new Point3D(at.X, at.Y, Math.Clamp(eyeZ - 0.3, box.Z, box.Z + box.SizeZ));
        double up = Math.Abs(aim.Z - eyeZ);
        double ideal = Math.Max(2.8, Math.Max(size * 1.35, up * 1.4)), nearest = Math.Max(0.8, up * 0.7);

        // Beside the middle, so not only a corner of the element looks past the edge of a wall
        var aims = new List<Point3D> { aim };
        if (!box.IsEmpty)
        {
            double dx = Math.Min(box.SizeX, 2) * 0.4, dy = Math.Min(box.SizeY, 2) * 0.4;
            aims.AddRange(new[] { new Point3D(aim.X + dx, aim.Y, aim.Z), new Point3D(aim.X - dx, aim.Y, aim.Z), new Point3D(aim.X, aim.Y + dy, aim.Z), new Point3D(aim.X, aim.Y - dy, aim.Z) });
        }
        Vector3D? front = null; // a door, window or wall is looked at along its thin side
        if (!box.IsEmpty && Math.Min(box.SizeX, box.SizeY) < 0.5 * Math.Max(box.SizeX, box.SizeY) && box.SizeZ > 0.5)
            front = box.SizeX < box.SizeY ? new Vector3D(1, 0, 0) : new Vector3D(0, 1, 0);
        var here = new Vector3D(cam.Position.X - at.X, cam.Position.Y - at.Y, 0); // rather the side you are on now
        if (here.LengthSquared > 1e-9) here.Normalize();

        var places = new List<(double Score, Point3D Eye)>();
        void Add(double x, double y)
        {
            var side = new Vector3D(x - at.X, y - at.Y, 0);
            var d = side.Length;
            if (d < nearest || d > ideal * 2.5) return;
            side /= d;
            places.Add((-Math.Abs(d - ideal) + 0.5 * Vector3D.DotProduct(side, here) + (front is { } f ? 2.5 * Math.Abs(Vector3D.DotProduct(side, f)) : 0), new Point3D(x, y, eyeZ)));
        }
        if (data?.RoomAt(new Point(at.X, at.Y)) is { } room)
        {
            var s = room.Shape;
            double step = Math.Clamp(Math.Sqrt(Math.Max(room.Area, 1)) / 14, 0.25, 0.8);
            for (double x = Math.Max(s.MinX, at.X - ideal * 2.5); x <= Math.Min(s.MaxX, at.X + ideal * 2.5); x += step)
            for (double y = Math.Max(s.MinY, at.Y - ideal * 2.5); y <= Math.Min(s.MaxY, at.Y + ideal * 2.5); y += step)
                if (s.Contains(x, y) && s.Distance(x, y) > 0.35) Add(x, y);
            if (places.Count == 0) // a very small room: its far corner
            {
                nearest = 0.3;
                for (double x = s.MinX; x <= s.MaxX; x += 0.2)
                for (double y = s.MinY; y <= s.MaxY; y += 0.2)
                    if (s.Contains(x, y) && s.Distance(x, y) > 0.15) Add(x, y);
            }
        }
        bool inRoom = places.Count > 0;
        if (!inRoom)
            foreach (var d in new[] { ideal, ideal * 0.7, ideal * 1.4, nearest })
                for (int k = 0; k < 24; k++) Add(at.X + d * Math.Cos(Math.PI * k / 12), at.Y + d * Math.Sin(Math.PI * k / 12));
        if (places.Count == 0) return (new Point3D(at.X, at.Y - ideal, eyeZ), aim, false);

        // The best places are tried first; the view from each is tested against the model
        (double Score, Point3D Eye, bool Seen) best = (double.MinValue, places[0].Eye, false);
        int tried = 0;
        foreach (var (score, eye) in places.OrderByDescending(p => p.Score))
        {
            if (score + 10 <= best.Score || ++tried > 70) break; // no other can be better
            int open = aims.Count(a =>
            {
                var v = a - eye;
                return Pick(eye, v, Math.Max(0.1, v.Length - 0.08), Own) is null;
            });
            var first = Pick(eye, aim - eye, Math.Max(0.1, (aim - eye).Length - 0.08), Own) is null;
            var total = score + 4.0 * open / aims.Count + (first ? 6 : 0);
            if (total > best.Score) best = (total, eye, first);
        }
        return (best.Eye, aim, best.Seen);
    }
}
