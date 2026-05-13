using System.Text.Json;

namespace XmlEditor.Core.Filtering;

public static class FilterSerializer
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static string ToJson(FilterCondition condition) =>
        JsonSerializer.Serialize(condition, Options);

    public static FilterCondition FromJson(string json) =>
        JsonSerializer.Deserialize<FilterCondition>(json, Options)
        ?? throw new System.FormatException("Invalid filter JSON");
}
