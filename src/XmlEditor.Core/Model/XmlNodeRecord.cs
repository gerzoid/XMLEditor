using System.Collections.Generic;

namespace XmlEditor.Core.Model;

public sealed class XmlNodeRecord
{
    public long Id { get; init; }
    public long? ParentId { get; set; }
    public int Depth { get; init; }

    public required string LocalName { get; set; }
    public string? Prefix { get; set; }
    public string? NamespaceUri { get; set; }

    public long StartOffset { get; init; }
    public long EndOffset { get; set; }

    public bool IsEmpty { get; set; }
    public bool IsSynthetic { get; init; }

    public string? InlineText { get; set; }
    public bool TextTruncated { get; set; }

    public List<XmlAttributeRecord> Attributes { get; } = new();

    public string QualifiedName => string.IsNullOrEmpty(Prefix) ? LocalName : $"{Prefix}:{LocalName}";

    public string? GetAttribute(string name)
    {
        foreach (var a in Attributes)
            if (string.Equals(a.QualifiedName, name, System.StringComparison.OrdinalIgnoreCase) ||
                string.Equals(a.Name, name, System.StringComparison.OrdinalIgnoreCase))
                return a.Value;
        return null;
    }
}
