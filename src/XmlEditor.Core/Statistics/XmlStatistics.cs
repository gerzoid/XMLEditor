using System.Collections.Generic;

namespace XmlEditor.Core.Statistics;

public sealed class XmlStatistics
{
    public int TotalElements { get; set; }
    public int UniqueTags { get; set; }
    public int MaxDepth { get; set; }
    public double AverageDepth { get; set; }
    public long TotalAttributes { get; set; }
    public long TotalTextChars { get; set; }
    public Dictionary<string, int> TagCounts { get; } = new();
    public Dictionary<string, int> AttributeCounts { get; } = new();
    public List<TagDepthInfo> TagDepths { get; } = new();
    public List<KeyValuePair<string, int>> TopValueFrequencies { get; } = new();
}

public sealed class TagDepthInfo
{
    public string Tag { get; set; } = "";
    public int MinDepth { get; set; }
    public int MaxDepth { get; set; }
    public int Count { get; set; }
}
