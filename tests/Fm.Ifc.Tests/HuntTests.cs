using Fm.Ifc;
using Xunit;
public class HuntTests
{
    [Fact]
    public void Hunt()
    {
        var file = Environment.GetEnvironmentVariable("FM_HUNT");
        if (file is null) return;
        var log = Environment.GetEnvironmentVariable("FM_HUNTLOG")!;
        int n = int.Parse(Environment.GetEnvironmentVariable("FM_LOOPS")!);
        for (int i = 0; i < n; i++)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            using var m = IfcModel.Open(file);
            var open = sw.Elapsed.TotalSeconds;
            var g = GeometryBuilder.Build(m);
            File.AppendAllText(log, $"{i}: open {open:0.0} s, geometry {sw.Elapsed.TotalSeconds - open:0.0} s, {g.Meshes.Count} meshes, {g.Meshes.Sum(x => x.Indices.Length)} indices, skipped {g.SkippedShapes}\n");
        }
    }
}
