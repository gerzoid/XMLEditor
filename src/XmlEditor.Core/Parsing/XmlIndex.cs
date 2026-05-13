using System;
using System.Collections.Generic;
using System.Linq;
using XmlEditor.Core.Model;

namespace XmlEditor.Core.Parsing;

/// <summary>
/// In-memory hierarchical index of XML nodes. Nodes hold offsets so heavy text
/// content can be re-read from the underlying file on demand.
/// </summary>
public sealed class XmlIndex
{
    private readonly Dictionary<long, XmlNodeRecord> _byId = new();
    private readonly Dictionary<long, List<long>> _children = new();
    private long _nextId;

    public string? FilePath { get; init; }
    public long FileSize { get; init; }
    public long? RootId { get; private set; }

    public IReadOnlyDictionary<long, XmlNodeRecord> Nodes => _byId;
    public int Count => _byId.Count;

    public long AllocateId() => System.Threading.Interlocked.Increment(ref _nextId) - 1;

    public XmlNodeRecord AddNode(XmlNodeRecord node)
    {
        _byId[node.Id] = node;
        if (node.ParentId is long pid)
        {
            if (!_children.TryGetValue(pid, out var list))
                _children[pid] = list = new List<long>();
            list.Add(node.Id);
        }
        else
        {
            RootId ??= node.Id;
        }
        return node;
    }

    public void RemoveNode(long id)
    {
        if (!_byId.TryGetValue(id, out var node)) return;
        if (node.ParentId is long pid && _children.TryGetValue(pid, out var siblings))
            siblings.Remove(id);
        if (_children.TryGetValue(id, out var kids))
        {
            foreach (var k in kids.ToList()) RemoveNode(k);
            _children.Remove(id);
        }
        _byId.Remove(id);
    }

    public IReadOnlyList<long> GetChildIds(long parentId) =>
        _children.TryGetValue(parentId, out var list) ? list : Array.Empty<long>();

    public IEnumerable<XmlNodeRecord> GetChildren(long parentId)
    {
        foreach (var id in GetChildIds(parentId))
            if (_byId.TryGetValue(id, out var n)) yield return n;
    }

    public XmlNodeRecord? TryGet(long id) => _byId.GetValueOrDefault(id);

    public bool HasChildren(long id) => _children.TryGetValue(id, out var l) && l.Count > 0;

    public IEnumerable<XmlNodeRecord> EnumerateAll()
    {
        if (RootId is not long root) yield break;
        var stack = new Stack<long>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var id = stack.Pop();
            if (!_byId.TryGetValue(id, out var rec)) continue;
            yield return rec;
            if (_children.TryGetValue(id, out var kids))
                for (int i = kids.Count - 1; i >= 0; i--) stack.Push(kids[i]);
        }
    }

    public void InsertChild(long parentId, XmlNodeRecord child, int index = -1)
    {
        child.ParentId = parentId;
        _byId[child.Id] = child;
        if (!_children.TryGetValue(parentId, out var list))
            _children[parentId] = list = new List<long>();
        if (index < 0 || index >= list.Count) list.Add(child.Id);
        else list.Insert(index, child.Id);
    }
}
