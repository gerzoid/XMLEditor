using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using XmlEditor.Core.Statistics;

namespace XmlEditor.App.Mvvm;

public sealed partial class StatisticsViewModel : ObservableObject
{
    [ObservableProperty] private int _totalElements;
    [ObservableProperty] private int _uniqueTags;
    [ObservableProperty] private int _maxDepth;
    [ObservableProperty] private double _averageDepth;
    [ObservableProperty] private long _totalAttributes;
    [ObservableProperty] private long _totalTextChars;

    public ObservableCollection<TagCountRow> TagCounts { get; } = new();
    public ObservableCollection<TagCountRow> AttributeCounts { get; } = new();
    public ObservableCollection<TagCountRow> TopValues { get; } = new();

    public void Update(XmlStatistics stats)
    {
        TotalElements = stats.TotalElements;
        UniqueTags = stats.UniqueTags;
        MaxDepth = stats.MaxDepth;
        AverageDepth = stats.AverageDepth;
        TotalAttributes = stats.TotalAttributes;
        TotalTextChars = stats.TotalTextChars;

        TagCounts.Clear();
        foreach (var kv in stats.TagCounts.OrderByDescending(k => k.Value).Take(200))
            TagCounts.Add(new TagCountRow { Name = kv.Key, Count = kv.Value });

        AttributeCounts.Clear();
        foreach (var kv in stats.AttributeCounts.OrderByDescending(k => k.Value).Take(200))
            AttributeCounts.Add(new TagCountRow { Name = kv.Key, Count = kv.Value });

        TopValues.Clear();
        foreach (var kv in stats.TopValueFrequencies)
            TopValues.Add(new TagCountRow { Name = kv.Key, Count = kv.Value });
    }
}

public sealed class TagCountRow
{
    public string Name { get; set; } = "";
    public int Count { get; set; }
}
