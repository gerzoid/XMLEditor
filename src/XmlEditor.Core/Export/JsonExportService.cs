using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using XmlEditor.Core.Model;
using XmlEditor.Core.Parsing;

namespace XmlEditor.Core.Export;

/// <summary>
/// Serializes an XmlIndex (or a single subtree) to JSON. Conventions:
/// attributes become "@name" keys, repeating same-named children collapse
/// into arrays, leaf elements with only text become plain strings, and
/// mixed content puts the text under "$".
/// </summary>
public sealed class JsonExportService
{
    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        // ASCII-only escapes are unfriendly to Russian text and bloat the
        // file; ship UTF-8 directly.
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public string Serialize(XmlIndex index, Func<long, bool>? isVisible = null)
    {
        if (index.RootId is not long rid) return "{}";
        var root = index.TryGet(rid);
        if (root is null) return "{}";
        return SerializeSubtree(index, root, isVisible);
    }

    public string SerializeSubtree(XmlIndex index, XmlNodeRecord root, Func<long, bool>? isVisible = null)
    {
        var node = BuildNode(index, root, isVisible);
        var doc = new JsonObject { [root.QualifiedName] = node };
        return doc.ToJsonString(WriteOptions);
    }

    public async Task WriteAsync(string json, string path, CancellationToken ct = default)
    {
        // UTF-8 without BOM — standard for JSON files.
        var enc = new UTF8Encoding(false);
        await using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None,
            bufferSize: 1 << 16, useAsync: true);
        await using var w = new StreamWriter(fs, enc);
        await w.WriteAsync(json).ConfigureAwait(false);
    }

    private static JsonNode BuildNode(XmlIndex index, XmlNodeRecord node, Func<long, bool>? isVisible)
    {
        var children = isVisible is null
            ? index.GetChildren(node.Id).ToList()
            : index.GetChildren(node.Id).Where(c => isVisible(c.Id)).ToList();

        // Pure leaf with text (and no attributes): emit as a plain string so
        // typical "<title>foo</title>" maps to "title": "foo" rather than an
        // unnecessary { "$": "foo" } wrapper.
        if (children.Count == 0 && node.Attributes.Count == 0)
            return JsonValue.Create(node.InlineText ?? "");

        var obj = new JsonObject();
        foreach (var attr in node.Attributes)
            obj["@" + attr.QualifiedName] = attr.Value;

        // Group children by qualified name. JsonObject can't hold duplicate
        // keys, so same-named siblings have to collapse into an array.
        var groups = children
            .GroupBy(c => c.QualifiedName, StringComparer.Ordinal)
            .ToList();
        foreach (var group in groups)
        {
            var items = group.ToList();
            if (items.Count == 1)
            {
                obj[group.Key] = BuildNode(index, items[0], isVisible);
            }
            else
            {
                var arr = new JsonArray();
                foreach (var item in items) arr.Add(BuildNode(index, item, isVisible));
                obj[group.Key] = arr;
            }
        }

        if (!string.IsNullOrEmpty(node.InlineText))
            obj["$"] = node.InlineText;

        return obj;
    }
}
