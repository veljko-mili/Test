using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.ExceptionServices;
using Microsoft.Extensions.Logging;
using Xbim.Geometry.Exceptions;

namespace Fm.Ifc;

/// <summary>
/// Wraps the xBIM geometry engine so that one broken shape cannot stop the whole model.
/// <para>
/// xBIM's <c>Xbim3DModelContext</c> only tolerates three specific exception types per shape; anything else
/// (a native crash in OpenCascade, a null reference in a rare IFC construct...) aborts the whole run with
/// "Processing halted due to model error". This proxy turns every failure of <c>Create</c> into an
/// <see cref="XbimGeometryServiceException"/>, which xBIM skips, and makes a failed <c>CreateShapeGeometry</c>
/// return <c>null</c>, which xBIM treats as an empty shape.
/// </para>
/// </summary>
public class SafeGeometryEngine : DispatchProxy
{
    private object _target = null!;
    private GeometryLog? _log;
    private readonly ConcurrentDictionary<int, string> _failed = new();

    /// <summary>Labels of representation items that could not be built, with the reason.</summary>
    public IReadOnlyDictionary<int, string> Failed => _failed;

    /// <summary>Wraps <paramref name="target"/> behind the interface <typeparamref name="T"/>.</summary>
    public static T Wrap<T>(T target, GeometryLog? log, out SafeGeometryEngine proxy) where T : class
    {
        var p = Create<T, SafeGeometryEngine>();
        proxy = (SafeGeometryEngine)(object)p;
        proxy._target = target;
        proxy._log = log;
        return p;
    }

    /// <summary>Wraps an engine object behind the given interface type (chosen at run time).</summary>
    public static object Wrap(Type interfaceType, object target, GeometryLog? log, out SafeGeometryEngine proxy)
    {
        var p = Create(interfaceType, typeof(SafeGeometryEngine));
        proxy = (SafeGeometryEngine)p;
        proxy._target = target;
        proxy._log = log;
        return p;
    }

    /// <summary>Test hook: makes chosen engine calls fail, to prove a failure does not halt the model.</summary>
    internal static Func<MethodInfo, object?[]?, Exception?>? FaultInjector;

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(method);
        try
        {
            if (FaultInjector?.Invoke(method, args) is { } fault) throw new TargetInvocationException(fault);
            // Shapes are built on several cores; the first one of each kind has to be built alone (see FirstOfKind)
            return method.Name == "Create" && args is { Length: > 0 } && args[0] is Xbim.Common.IPersistEntity item
                ? FirstOfKind.Shared.Run(item, () => method.Invoke(_target, args))
                : method.Invoke(_target, args);
        }
        catch (TargetInvocationException tie) when (tie.InnerException is { } inner)
        {
            switch (method.Name)
            {
                case "Create":
                    // These are already handled by xBIM itself: let them through unchanged.
                    if (inner is XbimGeometryServiceException or XbimGeometryFactoryException
                        || inner.GetType().Name == "XbimGeometryFaceSetTooLargeException")
                        ExceptionDispatchInfo.Capture(inner).Throw();
                    Record(args, inner);
                    throw new XbimGeometryServiceException("Shape could not be built: " + inner.Message, inner);
                case "CreateShapeGeometry":
                    Record(args, inner);
                    return null;
                default:
                    ExceptionDispatchInfo.Capture(inner).Throw();
                    return null; // unreachable
            }
        }
    }

    private void Record(object?[]? args, Exception error)
    {
        int label = args is { Length: > 0 } && args[0] is Xbim.Common.IPersistEntity e ? e.EntityLabel : 0;
        string what = label > 0 ? $"#{label} {args![0]!.GetType().Name}" : "shape";
        _failed[label != 0 ? label : -_failed.Count - 1] = error.Message;
        _log?.Write("SKIP", $"{what}: {error.GetType().Name}: {error.Message}");
    }
}

/// <summary>
/// A small thread-safe logger that collects xBIM warnings and errors in memory and can save them to a file,
/// so a problem with a user's model can be diagnosed afterwards.
/// </summary>
public sealed class GeometryLog : ILoggerFactory, ILogger
{
    private const int MaxLines = 5000;
    private readonly ConcurrentQueue<string> _lines = new();
    private int _count;

    public int Count => _count;
    public IEnumerable<string> Lines => _lines;

    public void Write(string level, string text)
    {
        if (Interlocked.Increment(ref _count) > MaxLines) return;
        _lines.Enqueue($"{DateTime.Now:HH:mm:ss.fff} {level,-5} {text}");
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllLines(path, _lines);
    }

    // ILoggerFactory
    public ILogger CreateLogger(string categoryName) => this;
    public void AddProvider(ILoggerProvider provider) { }
    public void Dispose() { }

    // ILogger
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        if (!IsEnabled(logLevel)) return;
        string text = formatter(state, exception);
        if (exception is not null) text += $" [{exception.GetType().Name}: {exception.Message}]";
        Write(logLevel == LogLevel.Warning ? "WARN" : "ERROR", text);
    }
}
