using System;
using System.Collections.Generic;
using XmlEditor.Core.Model;
using XmlEditor.Core.Parsing;

namespace XmlEditor.Core.Editing;

public sealed class SetTextCommand : IEditCommand
{
    private readonly XmlNodeRecord _node;
    private readonly string? _newText;
    private string? _oldText;

    public SetTextCommand(XmlNodeRecord node, string? newText)
    {
        _node = node;
        _newText = newText;
    }

    public string Description => $"Edit text of <{_node.QualifiedName}>";

    public void Apply()
    {
        _oldText = _node.InlineText;
        _node.InlineText = _newText;
        _node.TextTruncated = false;
    }

    public void Undo()
    {
        _node.InlineText = _oldText;
    }
}

public sealed class RenameNodeCommand : IEditCommand
{
    private readonly XmlNodeRecord _node;
    private readonly string _newName;
    private string _oldName = "";

    public RenameNodeCommand(XmlNodeRecord node, string newName)
    {
        _node = node;
        _newName = newName;
    }

    public string Description => $"Rename <{_node.QualifiedName}> → <{_newName}>";

    public void Apply()
    {
        _oldName = _node.LocalName;
        _node.LocalName = _newName;
    }

    public void Undo() => _node.LocalName = _oldName;
}

public sealed class SetAttributeCommand : IEditCommand
{
    private readonly XmlNodeRecord _node;
    private readonly string _name;
    private readonly string? _newValue;
    private XmlAttributeRecord? _previous;
    private bool _wasPresent;

    public SetAttributeCommand(XmlNodeRecord node, string name, string? newValue)
    {
        _node = node;
        _name = name;
        _newValue = newValue;
    }

    public string Description => _newValue is null
        ? $"Remove @{_name} from <{_node.QualifiedName}>"
        : $"Set @{_name}=\"{_newValue}\" on <{_node.QualifiedName}>";

    public void Apply()
    {
        var idx = FindAttr();
        if (idx >= 0)
        {
            _wasPresent = true;
            _previous = _node.Attributes[idx].Clone();
            if (_newValue is null) _node.Attributes.RemoveAt(idx);
            else _node.Attributes[idx].Value = _newValue;
        }
        else
        {
            _wasPresent = false;
            if (_newValue is not null)
                _node.Attributes.Add(new XmlAttributeRecord { Name = _name, Value = _newValue });
        }
    }

    public void Undo()
    {
        var idx = FindAttr();
        if (_wasPresent)
        {
            if (idx >= 0) _node.Attributes[idx] = _previous!.Clone();
            else _node.Attributes.Add(_previous!.Clone());
        }
        else
        {
            if (idx >= 0) _node.Attributes.RemoveAt(idx);
        }
    }

    private int FindAttr()
    {
        for (int i = 0; i < _node.Attributes.Count; i++)
            if (string.Equals(_node.Attributes[i].QualifiedName, _name, StringComparison.OrdinalIgnoreCase))
                return i;
        return -1;
    }
}

public sealed class AddChildNodeCommand : IEditCommand
{
    private readonly XmlIndex _index;
    private readonly XmlNodeRecord _parent;
    private readonly XmlNodeRecord _newNode;
    private readonly int _insertIndex;

    public AddChildNodeCommand(XmlIndex index, XmlNodeRecord parent, string localName, int insertIndex = -1)
    {
        _index = index;
        _parent = parent;
        _insertIndex = insertIndex;
        _newNode = new XmlNodeRecord
        {
            Id = index.AllocateId(),
            ParentId = parent.Id,
            Depth = parent.Depth + 1,
            LocalName = localName,
            IsSynthetic = true,
            StartOffset = -1,
        };
    }

    public XmlNodeRecord NewNode => _newNode;
    public string Description => $"Add <{_newNode.LocalName}> to <{_parent.QualifiedName}>";

    public void Apply() => _index.InsertChild(_parent.Id, _newNode, _insertIndex);
    public void Undo() => _index.RemoveNode(_newNode.Id);
}

public sealed class RemoveNodeCommand : IEditCommand
{
    private readonly XmlIndex _index;
    private readonly XmlNodeRecord _node;
    private long? _parentId;
    private int _siblingIndex;
    private List<XmlNodeRecord>? _snapshotSubtree;

    public RemoveNodeCommand(XmlIndex index, XmlNodeRecord node)
    {
        _index = index;
        _node = node;
    }

    public string Description => $"Remove <{_node.QualifiedName}>";

    public void Apply()
    {
        _parentId = _node.ParentId;
        if (_parentId is long pid)
        {
            var siblings = _index.GetChildIds(pid);
            _siblingIndex = -1;
            for (int i = 0; i < siblings.Count; i++) if (siblings[i] == _node.Id) { _siblingIndex = i; break; }
        }
        _snapshotSubtree = SnapshotSubtree(_node.Id);
        _index.RemoveNode(_node.Id);
    }

    public void Undo()
    {
        if (_snapshotSubtree is null) return;
        // restore root then descendants
        var first = _snapshotSubtree[0];
        if (_parentId is long pid)
            _index.InsertChild(pid, first, _siblingIndex);
        else
            _index.AddNode(first);
        for (int i = 1; i < _snapshotSubtree.Count; i++)
        {
            var n = _snapshotSubtree[i];
            _index.InsertChild(n.ParentId!.Value, n);
        }
    }

    private List<XmlNodeRecord> SnapshotSubtree(long rootId)
    {
        var list = new List<XmlNodeRecord>();
        var stack = new Stack<long>();
        stack.Push(rootId);
        while (stack.Count > 0)
        {
            var id = stack.Pop();
            if (_index.TryGet(id) is not { } n) continue;
            list.Add(n);
            foreach (var c in _index.GetChildIds(id)) stack.Push(c);
        }
        return list;
    }
}
