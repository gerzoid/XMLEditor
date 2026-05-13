using System;
using System.Collections.Generic;
using System.Linq;
using XmlEditor.Core.Parsing;

namespace XmlEditor.Core.Statistics;

public sealed class StatisticsService
{
    /// <summary>
    /// Computes aggregate stats over <paramref name="index"/>. When
    /// <paramref name="visibility"/> is supplied, only nodes for which it
    /// returns true are counted — letting callers scope statistics to the
    /// currently filtered subtree without rebuilding the index.
    /// </summary>
    public XmlStatistics Compute(XmlIndex index, Func<long, bool>? visibility = null)
    {
        var stats = new XmlStatistics();
        var depthByTag = new Dictionary<string, (int min, int max, int count)>();
        var valueFreq = new Dictionary<string, int>();
        long depthSum = 0;

        foreach (var n in index.EnumerateAll())
        {
            if (visibility is not null && !visibility(n.Id)) continue;
            stats.TotalElements++;
            depthSum += n.Depth;
            if (n.Depth > stats.MaxDepth) stats.MaxDepth = n.Depth;

            stats.TagCounts.TryGetValue(n.LocalName, out var c);
            stats.TagCounts[n.LocalName] = c + 1;

            if (depthByTag.TryGetValue(n.LocalName, out var dt))
                depthByTag[n.LocalName] = (System.Math.Min(dt.min, n.Depth), System.Math.Max(dt.max, n.Depth), dt.count + 1);
            else
                depthByTag[n.LocalName] = (n.Depth, n.Depth, 1);

            stats.TotalAttributes += n.Attributes.Count;
            foreach (var a in n.Attributes)
            {
                stats.AttributeCounts.TryGetValue(a.QualifiedName, out var ac);
                stats.AttributeCounts[a.QualifiedName] = ac + 1;
            }

            if (!string.IsNullOrEmpty(n.InlineText))
            {
                stats.TotalTextChars += n.InlineText.Length;
                if (n.InlineText.Length <= 64)
                {
                    valueFreq.TryGetValue(n.InlineText, out var vc);
                    valueFreq[n.InlineText] = vc + 1;
                }
            }
        }

        stats.UniqueTags = stats.TagCounts.Count;
        stats.AverageDepth = stats.TotalElements > 0 ? (double)depthSum / stats.TotalElements : 0;

        foreach (var kv in depthByTag)
            stats.TagDepths.Add(new TagDepthInfo
            {
                Tag = kv.Key,
                MinDepth = kv.Value.min,
                MaxDepth = kv.Value.max,
                Count = kv.Value.count,
            });

        stats.TopValueFrequencies.AddRange(
            valueFreq.OrderByDescending(kv => kv.Value).Take(50));

        return stats;
    }
}
