using System.Reflection;
using Fm.Ifc;
using Xbim.Common.Geometry;
using Xbim.Geometry.Exceptions;
using Xbim.Ifc4.Interfaces;

// GeometryTests sets a static fault hook; keep tests from running in parallel.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Fm.Ifc.Tests;

public class SafeGeometryEngineTests
{
    /// <summary>A fake engine whose every method throws the given exception.</summary>
    public class ThrowingEngine : DispatchProxy
    {
        public Exception Error = new NullReferenceException("boom");
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => throw Error;
    }

    private static (IXbimGeometryEngine Engine, SafeGeometryEngine Proxy) Make(Exception error, GeometryLog? log = null)
    {
        var fake = DispatchProxy.Create<IXbimGeometryEngine, ThrowingEngine>();
        ((ThrowingEngine)(object)fake).Error = error;
        var wrapped = SafeGeometryEngine.Wrap(fake, log, out var proxy);
        return (wrapped, proxy);
    }

    [Fact]
    public void Unexpected_create_failure_becomes_a_skippable_exception()
    {
        var log = new GeometryLog();
        var (engine, proxy) = Make(new NullReferenceException("boom"), log);

        var ex = Assert.Throws<XbimGeometryServiceException>(() => engine.Create((IIfcGeometricRepresentationItem)null!, null));
        Assert.IsType<NullReferenceException>(ex.InnerException);
        Assert.Single(proxy.Failed);
        Assert.Contains(log.Lines, l => l.Contains("boom"));
    }

    [Fact]
    public void Known_exceptions_pass_through_unchanged()
    {
        var (engine, proxy) = Make(new XbimGeometryFactoryException("known"));
        Assert.Throws<XbimGeometryFactoryException>(() => engine.Create((IIfcGeometricRepresentationItem)null!, null));
        Assert.Empty(proxy.Failed);
    }

    [Fact]
    public void Failed_shape_geometry_returns_null()
    {
        var (engine, proxy) = Make(new InvalidOperationException("mesh"));
        Assert.Null(engine.CreateShapeGeometry(null!, 0.001, 0.01, 0.5, XbimGeometryType.PolyhedronBinary, null));
        Assert.Single(proxy.Failed);
    }

    [Fact]
    public void Other_methods_rethrow_the_original_exception()
    {
        var (engine, _) = Make(new InvalidOperationException("other"));
        Assert.Throws<InvalidOperationException>(() => engine.CreateSolidSet());
    }
}

public class GeometryBuilderWiringTests
{
    [Fact]
    public void Xbim_context_engine_field_can_be_wrapped() => Assert.True(GeometryBuilder.CanWrapEngine);
}
