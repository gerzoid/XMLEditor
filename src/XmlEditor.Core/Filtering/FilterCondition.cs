using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace XmlEditor.Core.Filtering;

/// <summary>
/// Hierarchical condition tree. Concrete types are tagged via the JSON
/// <c>kind</c> discriminator so saved filters round-trip through configuration.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(TagCondition), "tag")]
[JsonDerivedType(typeof(ValueCondition), "value")]
[JsonDerivedType(typeof(AttributeCondition), "attribute")]
[JsonDerivedType(typeof(ChildValueCondition), "childValue")]
[JsonDerivedType(typeof(AndCondition), "and")]
[JsonDerivedType(typeof(OrCondition), "or")]
[JsonDerivedType(typeof(NotCondition), "not")]
public abstract class FilterCondition
{
    public abstract string Describe();
}

public enum FilterOperator
{
    Equals,
    NotEquals,
    Contains,
    StartsWith,
    EndsWith,
    Matches,
    Less,
    LessOrEqual,
    Greater,
    GreaterOrEqual,
    Exists,
}

public sealed class TagCondition : FilterCondition
{
    public FilterOperator Operator { get; set; } = FilterOperator.Equals;
    public string Value { get; set; } = "";
    public override string Describe() => $"tag {OpString(Operator)} \"{Value}\"";

    internal static string OpString(FilterOperator op) => op switch
    {
        FilterOperator.Equals => "=",
        FilterOperator.NotEquals => "!=",
        FilterOperator.Contains => "CONTAINS",
        FilterOperator.StartsWith => "STARTSWITH",
        FilterOperator.EndsWith => "ENDSWITH",
        FilterOperator.Matches => "MATCHES",
        FilterOperator.Less => "<",
        FilterOperator.LessOrEqual => "<=",
        FilterOperator.Greater => ">",
        FilterOperator.GreaterOrEqual => ">=",
        FilterOperator.Exists => "EXISTS",
        _ => "?",
    };
}

public sealed class ValueCondition : FilterCondition
{
    public FilterOperator Operator { get; set; } = FilterOperator.Contains;
    public string Value { get; set; } = "";
    public override string Describe() => $"value {TagCondition.OpString(Operator)} \"{Value}\"";
}

public sealed class AttributeCondition : FilterCondition
{
    public string AttributeName { get; set; } = "";
    public FilterOperator Operator { get; set; } = FilterOperator.Equals;
    public string Value { get; set; } = "";
    public override string Describe() => $"@{AttributeName} {TagCondition.OpString(Operator)} \"{Value}\"";
}

/// <summary>Matches when a direct child element with a given name has a value
/// satisfying the comparison.</summary>
public sealed class ChildValueCondition : FilterCondition
{
    public string ChildName { get; set; } = "";
    public FilterOperator Operator { get; set; } = FilterOperator.Equals;
    public string Value { get; set; } = "";
    public override string Describe() => $"{ChildName} {TagCondition.OpString(Operator)} \"{Value}\"";
}

public sealed class AndCondition : FilterCondition
{
    public List<FilterCondition> Children { get; set; } = new();
    public override string Describe() =>
        "(" + string.Join(" AND ", Children.Select(c => c.Describe())) + ")";
}

public sealed class OrCondition : FilterCondition
{
    public List<FilterCondition> Children { get; set; } = new();
    public override string Describe() =>
        "(" + string.Join(" OR ", Children.Select(c => c.Describe())) + ")";
}

public sealed class NotCondition : FilterCondition
{
    public FilterCondition? Inner { get; set; }
    public override string Describe() => "NOT (" + (Inner?.Describe() ?? "") + ")";
}
