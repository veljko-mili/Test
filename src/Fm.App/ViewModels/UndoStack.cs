using CommunityToolkit.Mvvm.ComponentModel;

namespace Fm.App.ViewModels;

/// <summary>
/// Undo and redo for everything but the camera: changes in the project (kept by <see cref="Fm.Core.ProjectChanges"/>) and
/// what is only in the view (selection, hidden elements, sections, the level of the plan). Kept until the project is closed.
/// </summary>
public sealed class UndoStack : ObservableObject
{
    public const int Limit = 100;

    /// <summary>A step. Its actions return false when they were not done (e.g. you did not want to overwrite a colleague's change).</summary>
    private sealed class Entry
    {
        public required string Name { get; init; }
        public required Func<bool> Undo { get; init; }
        public required Func<bool> Redo { get; init; }
        /// <summary>Only in the view of the loaded models: gone when they are loaded again.</summary>
        public bool IsView { get; init; }
        public string? MergeKey { get; init; }
        public long Step { get; init; }
        public DateTime At { get; set; } = DateTime.UtcNow;
    }

    private readonly List<Entry> _undo = new(), _redo = new();
    private List<Entry>? _group;

    /// <summary>True while a step is taken back or done again: what changes then is not a new step.</summary>
    public bool IsApplying { get; private set; }

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public string UndoText => CanUndo ? $"Undo: {_undo[^1].Name}  (Ctrl+Z)" : "Nothing to undo  (Ctrl+Z)";
    public string RedoText => CanRedo ? $"Redo: {_redo[^1].Name}  (Ctrl+Y)" : "Nothing to redo  (Ctrl+Y)";
    public string? NextUndo => CanUndo ? _undo[^1].Name : null;
    public int Count => _undo.Count;

    /// <summary>Tells what was undone or done again.</summary>
    public event Action<string>? Done;

    public void Push(string name, Func<bool> undo, Func<bool> redo, bool isView = false, string? mergeKey = null, long step = 0)
    {
        if (IsApplying) return;
        var e = new Entry { Name = name, Undo = undo, Redo = redo, IsView = isView, MergeKey = mergeKey, Step = step };
        if (_group is not null) { _group.Add(e); return; }
        Add(e);
    }

    public void PushView(string name, Action undo, Action redo) => Push(name, () => { undo(); return true; }, () => { redo(); return true; }, isView: true);

    private void Add(Entry e)
    {
        _undo.Add(e);
        if (_undo.Count > Limit) _undo.RemoveAt(0);
        _redo.Clear();
        Changed();
    }

    /// <summary>Everything pushed until the end of the using block is one step.</summary>
    public IDisposable Group(string name)
    {
        if (_group is not null || IsApplying) return new Ending(() => { });
        var list = _group = new();
        return new Ending(() =>
        {
            _group = null;
            if (list.Count == 0) return;
            if (list.Count == 1 && list[0].Name == name) { Add(list[0]); return; }
            Add(new Entry
            {
                Name = name, IsView = list.All(x => x.IsView),
                Undo = () => list.AsEnumerable().Reverse().All(x => x.Undo()),
                Redo = () => list.All(x => x.Redo()),
            });
        });
    }

    private sealed class Ending(Action end) : IDisposable
    {
        private Action? _end = end;
        public void Dispose() { _end?.Invoke(); _end = null; }
    }

    /// <summary>The project step that a change made just after it can go on (a slider that is still being dragged).</summary>
    public long StepToGoOn(string mergeKey)
    {
        if (IsApplying || _group is not null || _undo.Count == 0 || _redo.Count > 0) return 0;
        var last = _undo[^1];
        if (last.MergeKey != mergeKey || DateTime.UtcNow - last.At > TimeSpan.FromSeconds(2)) return 0;
        last.At = DateTime.UtcNow;
        return last.Step;
    }

    public bool Undo() => Apply(_undo, _redo, e => e.Undo(), "Undone");
    public bool Redo() => Apply(_redo, _undo, e => e.Redo(), "Done again");

    private bool Apply(List<Entry> from, List<Entry> to, Func<Entry, bool> act, string text)
    {
        if (from.Count == 0 || IsApplying || _group is not null) return false;
        var e = from[^1];
        IsApplying = true;
        try
        {
            if (!act(e)) return false;
        }
        catch
        {
            from.Remove(e); // it cannot be done, now or later
            throw;
        }
        finally { IsApplying = false; Changed(); }
        from.Remove(e);
        e.At = DateTime.MinValue; // nothing goes on with it
        to.Add(e);
        Changed();
        Done?.Invoke($"{text}: {e.Name}");
        return true;
    }

    /// <summary>The models are loaded again: steps about the view of the old ones mean nothing any more.</summary>
    public void ForgetView()
    {
        if (IsApplying) return;
        _undo.RemoveAll(e => e.IsView);
        _redo.RemoveAll(e => e.IsView);
        Changed();
    }

    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
        _group = null;
        Changed();
    }

    private void Changed()
    {
        foreach (var n in new[] { nameof(CanUndo), nameof(CanRedo), nameof(UndoText), nameof(RedoText) }) OnPropertyChanged(n);
    }
}
