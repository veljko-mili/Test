using CommunityToolkit.Mvvm.ComponentModel;
using Fm.Ifc;

namespace Fm.App.ViewModels;

/// <summary>A node of the element tree (level, category or element) with a selection check box.</summary>
public sealed partial class TreeNodeVm : ObservableObject
{
    public TreeNodeVm(string name, ElementInfo? element = null, TreeNodeVm? parent = null)
    {
        Name = name;
        Element = element;
        Parent = parent;
    }

    public string Name { get; }
    public ElementInfo? Element { get; }
    public TreeNodeVm? Parent { get; }
    public List<TreeNodeVm> Children { get; } = new();
    public bool IsElement => Element is not null;
    public bool IsTopLevel => Parent is null && Element is null;

    /// <summary>Number of elements below this node (computed once the tree is built).</summary>
    public int Count { get; set; }
    public string CountText => IsElement ? "" : Count.ToString();

    /// <summary>true = selected, false = not, null = some of the elements below are selected.</summary>
    [ObservableProperty] private bool? _isChecked = false;
    [ObservableProperty] private bool _isExpanded;
    [ObservableProperty] private bool _isVisible = true;
    [ObservableProperty] private bool _isSelected;

    public IEnumerable<TreeNodeVm> Descendants()
    {
        foreach (var c in Children)
        {
            yield return c;
            foreach (var d in c.Descendants()) yield return d;
        }
    }

    public IEnumerable<ElementInfo> Elements() =>
        IsElement ? new[] { Element! } : Descendants().Where(d => d.IsElement).Select(d => d.Element!);

    /// <summary>Builds the view-model tree from the model's level → category → element tree.</summary>
    public static List<TreeNodeVm> Build(IEnumerable<StoreyNode> levels, TreeNodeVm? parent = null)
    {
        var roots = new List<TreeNodeVm>();
        foreach (var s in levels)
        {
            var level = new TreeNodeVm(s.Name, null, parent);
            foreach (var c in s.Categories)
            {
                var cat = new TreeNodeVm(c.Name, null, level);
                foreach (var e in c.Elements) cat.Children.Add(new TreeNodeVm(e.DisplayName, e, cat) { Count = 1 });
                cat.Count = cat.Children.Count;
                level.Children.Add(cat);
            }
            level.Count = level.Children.Sum(c => c.Count);
            roots.Add(level);
        }
        return roots;
    }

    /// <summary>A model as a branch of the tree (when several models are shown), with its levels below it.</summary>
    public static TreeNodeVm Group(string name, IEnumerable<StoreyNode> levels)
    {
        var node = new TreeNodeVm(name);
        node.Children.AddRange(Build(levels, node));
        node.Count = node.Children.Sum(c => c.Count);
        return node;
    }
}
