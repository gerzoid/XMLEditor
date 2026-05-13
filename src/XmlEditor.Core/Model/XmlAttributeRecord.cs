namespace XmlEditor.Core.Model;

public sealed class XmlAttributeRecord
{
    public required string Name { get; set; }
    public string? Prefix { get; set; }
    public string? NamespaceUri { get; set; }
    public required string Value { get; set; }

    public string QualifiedName => string.IsNullOrEmpty(Prefix) ? Name : $"{Prefix}:{Name}";

    public XmlAttributeRecord Clone() => new()
    {
        Name = Name,
        Prefix = Prefix,
        NamespaceUri = NamespaceUri,
        Value = Value,
    };
}
