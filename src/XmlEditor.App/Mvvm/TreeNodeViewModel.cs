using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using XmlEditor.Core.Model;
using XmlEditor.Core.Parsing;

namespace XmlEditor.App.Mvvm;

public sealed partial class TreeNodeViewModel : ObservableObject
{
    private static readonly TreeNodeViewModel Placeholder = new();

    private readonly XmlIndex? _index;
    private readonly FilterContext? _filter;
    private bool _childrenLoaded;

    public XmlNodeRecord? Node { get; }
    public TreeNodeViewModel? Parent { get; }

    /// <summary>
    /// When true, this VM is a virtual row representing one attribute of
    /// <see cref="Node"/>. Mirrors XMLViewer2's ModelXML.isAttribute approach,
    /// where attributes are listed as their own rows under the owning element.
    /// </summary>
    public bool IsAttribute { get; }
    public XmlAttributeRecord? Attribute { get; }

    public ObservableCollection<TreeNodeViewModel> Children { get; } = new();

    [ObservableProperty] private bool _isExpanded;
    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private bool _isVisible = true;
    [ObservableProperty] private bool _matchesFilter;

    private TreeNodeViewModel() { }

    public TreeNodeViewModel(XmlIndex index, XmlNodeRecord node, TreeNodeViewModel? parent, FilterContext? filter = null)
    {
        _index = index;
        Node = node;
        Parent = parent;
        _filter = filter ?? parent?._filter;

        if (_filter is not null)
        {
            _isVisible = _filter.IsVisible(node.Id);
            _matchesFilter = _filter.IsMatch(node.Id);
        }

        if (HasAnyVisibleChild() || node.Attributes.Count > 0)
            Children.Add(Placeholder);
    }

    /// <summary>Constructs a virtual attribute row owned by <paramref name="parent"/>.</summary>
    private TreeNodeViewModel(TreeNodeViewModel parent, XmlAttributeRecord attribute)
    {
        Parent = parent;
        Node = parent.Node;
        IsAttribute = true;
        Attribute = attribute;
        _index = parent._index;
        _filter = parent._filter;
        // Attributes inherit visibility from their owning element.
        _isVisible = parent.IsVisible;
    }

    public string Header
    {
        get
        {
            // Default-view rendering: attributes inline on the element row so
            // a single line carries the full element shape. In split view we
            // use TagOnly/ValueOnly instead and surface attributes as their
            // own rows.
            if (IsAttribute)
                return $"@{Attribute!.QualifiedName} = {Truncate(Attribute.Value, 64)}";
            if (Node is null) return "";
            var attrs = Node.Attributes.Count > 0
                ? " " + string.Join(" ", Node.Attributes.Select(a => $"{a.QualifiedName}=\"{Truncate(a.Value, 32)}\""))
                : "";
            var text = string.IsNullOrEmpty(Node.InlineText) ? "" : $"  ⟶ {Truncate(Node.InlineText, 64)}";
            return $"<{Node.QualifiedName}{attrs}>{text}";
        }
    }

    /// <summary>
    /// Tag/attribute name for the left column of the split view. Mirrors
    /// XMLViewer2's AspectGetterNames: attribute rows show the attribute name,
    /// element rows show just the qualified element name (attributes appear
    /// as their own rows underneath, not inline).
    /// </summary>
    public string TagOnly
    {
        get
        {
            if (IsAttribute) return $"@{Attribute!.QualifiedName}";
            if (Node is null) return "";
            return Node.QualifiedName;
        }
    }

    /// <summary>
    /// Value cell for the right column. Mirrors XMLViewer2's
    /// AspectGetterValues: attributes show their value; element rows show
    /// inline text only when they have no element children (leaf elements).
    /// Container elements show empty (they are group headers).
    /// </summary>
    public string ValueOnly
    {
        get
        {
            if (IsAttribute) return Attribute!.Value;
            if (Node is null) return "";
            if (_index is not null && _index.HasChildren(Node.Id)) return "";
            return string.IsNullOrEmpty(Node.InlineText) ? "" : Truncate(Node.InlineText, 200);
        }
    }

    public void RefreshHeader()
    {
        OnPropertyChanged(nameof(Header));
        OnPropertyChanged(nameof(TagOnly));
        OnPropertyChanged(nameof(ValueOnly));
    }

    partial void OnIsExpandedChanged(bool value)
    {
        if (value) EnsureChildrenLoaded();
    }

    public void EnsureChildrenLoaded()
    {
        if (_childrenLoaded || _index is null || Node is null || IsAttribute) return;
        Children.Clear();

        // Attributes first — XMLViewer2 ordering: ModelXML.GetChildrens() emits
        // attributes before element children. Their Visibility is gated by the
        // TreeViewItem style so they only render in split (Со значениями) mode.
        foreach (var a in Node.Attributes)
            Children.Add(new TreeNodeViewModel(this, a));

        foreach (var c in _index.GetChildren(Node.Id))
        {
            if (_filter is not null && !_filter.IsVisible(c.Id)) continue;
            Children.Add(new TreeNodeViewModel(_index, c, this));
        }
        _childrenLoaded = true;

        // Cascade auto-expand only along the ancestor path. Non-ancestor visible
        // nodes (matches and their descendants) wait for explicit user expansion,
        // which keeps the materialization bounded by O(ancestor path width).
        if (_filter is not null)
        {
            foreach (var ch in Children)
                if (ch.Node is not null && !ch.IsAttribute && _filter.IsAncestor(ch.Node.Id))
                    ch.IsExpanded = true;
        }
    }

    public void ReloadChildren()
    {
        if (_index is null || Node is null || IsAttribute) return;
        Children.Clear();
        if (_childrenLoaded)
        {
            foreach (var a in Node.Attributes)
                Children.Add(new TreeNodeViewModel(this, a));
            foreach (var c in _index.GetChildren(Node.Id))
            {
                if (_filter is not null && !_filter.IsVisible(c.Id)) continue;
                Children.Add(new TreeNodeViewModel(_index, c, this));
            }
        }
        else if (HasAnyVisibleChild() || Node.Attributes.Count > 0)
        {
            Children.Add(Placeholder);
        }
    }

    public void ExpandToRoot()
    {
        var p = Parent;
        while (p is not null) { p.IsExpanded = true; p = p.Parent; }
    }

    private bool HasAnyVisibleChild()
    {
        if (_index is null || Node is null) return false;
        if (_filter is null) return _index.HasChildren(Node.Id);
        foreach (var c in _index.GetChildIds(Node.Id))
            if (_filter.IsVisible(c)) return true;
        return false;
    }

    private static string Truncate(string s, int n) =>
        s.Length <= n ? s : s.Substring(0, n) + "…";
}
