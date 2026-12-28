using System.Text;
using Fm.Drawings;

public class PlanShapeTests
{
    /// <summary>A box as 12 triangles, each with its own vertices (as in the model's meshes).</summary>
    private static void Box(List<(double X, double Y, double Z)> v, List<int> idx, double x0, double y0, double z0, double x1, double y1, double z1)
    {
        (double, double, double) P(int i) => ((i & 1) == 0 ? x0 : x1, (i & 2) == 0 ? y0 : y1, (i & 4) == 0 ? z0 : z1);
        foreach (var f in new[] { (0, 1, 3, 2), (4, 5, 7, 6), (0, 1, 5, 4), (2, 3, 7, 6), (0, 2, 6, 4), (1, 3, 7, 5) })
            foreach (var i in new[] { f.Item1, f.Item2, f.Item3, f.Item1, f.Item3, f.Item4 }) { idx.Add(v.Count); v.Add(P(i)); }
    }

    private static PlanShape Cut(double z, params (double, double, double, double, double, double)[] boxes)
    {
        var v = new List<(double X, double Y, double Z)>();
        var idx = new List<int>();
        foreach (var (a, b, c, d, e, f) in boxes) Box(v, idx, a, b, c, d, e, f);
        var seg = new List<double>();
        PlanShape.Slice(i => v[i], idx, z, seg);
        return PlanShape.FromSegments(seg);
    }

    [Fact]
    public void A_box_is_cut_to_a_rectangle()
    {
        var s = Cut(1, (2, 3, 0, 6, 5, 3));
        Assert.Equal(8, Assert.Single(s.Loops).Length); // four corners, no points in the middle of its sides
        Assert.Empty(s.Open);
        Assert.Equal(8, s.Area, 6);
        Assert.True(s.Contains(4, 4));
        Assert.False(s.Contains(1, 4));
        Assert.Equal((4.0, 4.0), (Math.Round(s.LabelPoint().X, 6), Math.Round(s.LabelPoint().Y, 6)));
        Assert.Equal(1, s.Distance(7, 4), 6);
        Assert.True(Cut(5, (2, 3, 0, 6, 5, 3)).IsEmpty);
    }

    [Fact]
    public void A_hole_is_outside_and_not_in_the_area()
    {
        var s = Cut(1, (0, 0, 0, 10, 10, 3), (4, 4, 0, 6, 6, 3));
        Assert.Equal(2, s.Loops.Count);
        Assert.Equal(96, s.Area, 6);
        Assert.False(s.Contains(5, 5));
        Assert.True(s.Contains(1, 1));
    }

    [Fact]
    public void The_text_of_a_bent_room_is_inside_it()
    {
        var s = new PlanShape(new[] { new double[] { 0, 0, 10, 0, 10, 1, 1, 1, 1, 10, 0, 10 } });
        var (x, y) = s.LabelPoint();
        Assert.True(s.Contains(x, y));
    }
}

public class PdfPlanTests
{
    /// <summary>A PDF with A4 pages, each with one thick black line across the middle and a white background.</summary>
    public static byte[] SamplePdf(int pages)
    {
        var sb = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        void Obj(string body) { offsets.Add(sb.Length); sb.Append($"{offsets.Count} 0 obj\n{body}\nendobj\n"); }
        Obj("<</Type/Catalog/Pages 2 0 R>>");
        Obj($"<</Type/Pages/Count {pages}/Kids[{string.Join(" ", Enumerable.Range(0, pages).Select(i => $"{3 + 2 * i} 0 R"))}]>>");
        for (int i = 0; i < pages; i++)
        {
            Obj($"<</Type/Page/Parent 2 0 R/MediaBox[0 0 842 595]/Contents {4 + 2 * i} 0 R>>");
            var c = "1 1 1 rg 0 0 842 595 re f 0 0 0 rg 0 290 842 15 re f";
            Obj($"<</Length {c.Length}>>stream\n{c}\nendstream");
        }
        int xref = sb.Length;
        sb.Append($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (var o in offsets) sb.Append($"{o:0000000000} 00000 n \n");
        sb.Append($"trailer<</Size {offsets.Count + 1}/Root 1 0 R>>\nstartxref\n{xref}\n%%EOF");
        return Encoding.ASCII.GetBytes(sb.ToString());
    }

    [Fact]
    public void A_page_becomes_a_picture_with_a_clear_background()
    {
        var file = Path.Combine(Path.GetTempPath(), $"plan-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(file, SamplePdf(3));
        try
        {
            Assert.True(PdfPlan.IsPdf(file));
            Assert.Equal(3, PdfPlan.PageCount(file));
            var plan = PdfPlan.Read(file, 1, 1000);
            Assert.False(plan.IsEmpty);
            Assert.Equal(297, plan.Width, 0); // A4 in millimetres
            Assert.Equal(210, plan.Height, 0);
            var im = plan.Image!;
            Assert.InRange(im.Width, 990, 1010);
            Assert.Equal(im.Width * im.Height * 4, im.Bgra.Length);
            byte Alpha(int x, int y) => im.Bgra[(y * im.Width + x) * 4 + 3];
            Assert.Equal(0, Alpha(im.Width / 2, 20)); // white paper is see-through
            Assert.Equal(255, Alpha(im.Width / 2, im.Height / 2)); // the line is not
            Assert.Equal(3, PdfPlan.Previews(file).Count());
            Assert.Throws<InvalidDataException>(() => PdfPlan.Read(file, 7));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void A_file_that_is_not_a_pdf_is_reported()
    {
        var file = Path.Combine(Path.GetTempPath(), $"not-{Guid.NewGuid():N}.pdf");
        File.WriteAllText(file, "hello");
        try { Assert.Throws<InvalidDataException>(() => PdfPlan.PageCount(file)); }
        finally { File.Delete(file); }
    }
}
