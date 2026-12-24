using Xbim.Common.Step21;
using Xbim.Ifc4.GeometricModelResource;
using Xbim.Ifc4.GeometryResource;
using Xbim.Ifc4.ProfileResource;
using Xbim.IO.Memory;

namespace Fm.Ifc.Tests;

public class FirstOfKindTests
{
    private static (IfcExtrudedAreaSolid Rectangle, IfcExtrudedAreaSolid Curve, MemoryModel Model) Shapes()
    {
        var model = new MemoryModel(new Xbim.Ifc4.EntityFactoryIfc4());
        using var t = model.BeginTransaction("shapes");
        var a = model.Instances.New<IfcExtrudedAreaSolid>(s => s.SweptArea = model.Instances.New<IfcRectangleProfileDef>());
        var b = model.Instances.New<IfcExtrudedAreaSolid>(s => s.SweptArea = model.Instances.New<IfcArbitraryClosedProfileDef>(p =>
            p.OuterCurve = model.Instances.New<IfcCompositeCurve>(c =>
            {
                c.Segments.Add(model.Instances.New<IfcCompositeCurveSegment>(x => x.ParentCurve = model.Instances.New<IfcPolyline>()));
                c.Segments.Add(model.Instances.New<IfcCompositeCurveSegment>(x => x.ParentCurve =
                    model.Instances.New<IfcTrimmedCurve>(y => y.BasisCurve = model.Instances.New<IfcCircle>())));
            })));
        t.Commit();
        return (a, b, model);
    }

    [Fact]
    public void Kinds_include_the_profile_and_its_curves()
    {
        var (_, curve, model) = Shapes();
        using (model)
        {
            var kinds = new HashSet<string>();
            FirstOfKind.AddKinds(curve, kinds, 0);
            foreach (var k in new[] { "IfcExtrudedAreaSolid", "IfcArbitraryClosedProfileDef", "IfcCompositeCurve", "IfcPolyline", "IfcTrimmedCurve", "IfcCircle" })
                Assert.Contains(k, kinds);
        }
    }

    [Fact]
    public async Task The_first_shape_of_a_kind_is_built_alone_and_the_next_ones_together()
    {
        var (rectangle, curve, model) = Shapes();
        using (model)
        {
            var gate = new FirstOfKind();
            using var release = new ManualResetEventSlim();
            using var started = new ManualResetEventSlim();
            var first = Task.Run(() => gate.Run(rectangle, () => { started.Set(); release.Wait(); return 1; }));
            Assert.True(started.Wait(5000));
            var second = Task.Run(() => gate.Run(curve, () => 2));
            Assert.NotSame(second, await Task.WhenAny(second, Task.Delay(300))); // waits for the first one
            release.Set();
            Assert.Equal(1, await first);
            Assert.Equal(2, await second);

            // Both kinds are known now: they meet inside, which only works when they run at the same time
            using var both = new Barrier(2);
            var together = new[] { rectangle, curve }.Select(s => Task.Run(() => gate.Run(s, () => both.SignalAndWait(5000)))).ToArray();
            Assert.All(await Task.WhenAll(together), Assert.True);
        }
    }

    [Fact]
    public void A_shape_that_fails_does_not_block_the_others()
    {
        var (rectangle, _, model) = Shapes();
        using (model)
        {
            var gate = new FirstOfKind();
            Assert.Throws<InvalidOperationException>(() => gate.Run<int>(rectangle, () => throw new InvalidOperationException()));
            Assert.Equal(3, gate.Run(rectangle, () => 3));
        }
    }
}
