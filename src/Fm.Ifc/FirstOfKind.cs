using System.Collections;
using Xbim.Common;

namespace Fm.Ifc;

/// <summary>
/// Lets the first shape of every kind be built alone, and the others at the same time as before.
/// <para>
/// xBIM builds shapes on all processor cores, but its native part (OpenCascade) is not safe when a kind of shape or
/// curve is used for the first time on two cores at once: memory gets damaged and the whole program closes
/// without a message (0xc0000374). That happened now and then while the first models were being opened.
/// Once a kind has been built, building many of them at the same time is safe.
/// </para>
/// </summary>
internal sealed class FirstOfKind
{
    /// <summary>The native part is one for the whole program, and so is this.</summary>
    public static readonly FirstOfKind Shared = new();

    private const int MaxDepth = 8, CurveItems = 50, OtherItems = 3;
    private readonly HashSet<string> _seen = new();
    private readonly ReaderWriterLockSlim _gate = new(LockRecursionPolicy.SupportsRecursion);

    public T Run<T>(IPersistEntity? item, Func<T> build)
    {
        var kinds = new HashSet<string>();
        if (item is not null) AddKinds(item, kinds, 0);
        bool alone;
        lock (_seen) alone = !kinds.IsSubsetOf(_seen);
        if (!alone)
        {
            _gate.EnterReadLock();
            try { return build(); }
            finally { _gate.ExitReadLock(); }
        }
        _gate.EnterWriteLock();
        try { return build(); }
        finally
        {
            lock (_seen) _seen.UnionWith(kinds);
            _gate.ExitWriteLock();
        }
    }

    /// <summary>The kinds of everything the shape is made of (profiles, curves, operands of cuts...).</summary>
    internal static void AddKinds(IPersistEntity entity, HashSet<string> kinds, int depth)
    {
        var type = entity.ExpressType;
        kinds.Add(type.ExpressName);
        if (depth >= MaxDepth) return;
        // A curve can mix lines and arcs; a long list of faces or points is all of one kind
        int take = type.ExpressName.Contains("Curve", StringComparison.Ordinal) ? CurveItems : OtherItems;
        foreach (var p in type.Properties.Values)
        {
            object? value;
            try { value = p.PropertyInfo.GetValue(entity); }
            catch (Exception) { continue; } // a damaged reference: the engine reports it
            if (value is IPersistEntity one) AddKinds(one, kinds, depth + 1);
            else if (value is IEnumerable list and not string)
                foreach (var e in list.Cast<object?>().Take(take).OfType<IPersistEntity>()) AddKinds(e, kinds, depth + 1);
        }
    }
}
