using System.Collections.Generic;

namespace XmlEditor.App.Mvvm;

/// <summary>
/// Snapshot of a filter result. Stored on each <see cref="TreeNodeViewModel"/>
/// so lazy materialization can skip filtered-out children up front rather than
/// creating VMs and then hiding them.
/// </summary>
public sealed class FilterContext
{
    public required HashSet<long> VisibleIds { get; init; }
    public required HashSet<long> AncestorIds { get; init; }
    public required HashSet<long> MatchIds { get; init; }
    public int MatchCount => MatchIds.Count;

    public bool IsVisible(long id) => VisibleIds.Contains(id);
    public bool IsAncestor(long id) => AncestorIds.Contains(id);
    public bool IsMatch(long id) => MatchIds.Contains(id);
}
