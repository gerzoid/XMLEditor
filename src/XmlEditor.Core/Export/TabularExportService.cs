using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ClosedXML.Excel;
using XmlEditor.Core.Model;
using XmlEditor.Core.Parsing;

namespace XmlEditor.Core.Export;

/// <summary>
/// Flattens an XML tree into rows for Excel/CSV. Each instance of the chosen
/// "record" element produces one or more rows: same-named repeating children
/// are unfolded into additional rows (parent fields duplicated) rather than
/// suffixed [1]/[2] columns. Multiple repeating groups become a cross product
/// — typical XML records have one dominant repeating axis, so this stays
/// bounded in practice.
/// </summary>
public sealed class TabularExportService
{
    public sealed record Row(IReadOnlyDictionary<string, string> Values);

    public sealed class Sheet
    {
        public required string RecordElement { get; init; }
        public required IReadOnlyList<string> Columns { get; init; }
        public required IReadOnlyList<Row> Rows { get; init; }
    }

    /// <summary>
    /// Auto-detects the most likely record element (the deepest element type
    /// that occurs at least twice and has child elements). Falls back to the
    /// root's primary repeating child, then the root itself.
    /// </summary>
    public string? DetectRecordElement(XmlIndex index, Func<long, bool>? isVisible = null)
    {
        if (index.RootId is not long root) return null;

        var candidates = new Dictionary<string, (int Count, int Depth)>(StringComparer.Ordinal);
        foreach (var n in index.EnumerateAll())
        {
            if (isVisible is not null && !isVisible(n.Id)) continue;
            if (!index.HasChildren(n.Id)) continue;
            if (candidates.TryGetValue(n.LocalName, out var cur))
                candidates[n.LocalName] = (cur.Count + 1, Math.Max(cur.Depth, n.Depth));
            else
                candidates[n.LocalName] = (1, n.Depth);
        }

        var best = candidates
            .Where(kv => kv.Value.Count >= 2)
            .OrderByDescending(kv => kv.Value.Depth)
            .ThenByDescending(kv => kv.Value.Count)
            .Select(kv => kv.Key)
            .FirstOrDefault();

        if (best is not null) return best;

        var rootChildren = index.GetChildren(root)
            .GroupBy(c => c.LocalName)
            .OrderByDescending(g => g.Count())
            .FirstOrDefault();
        if (rootChildren is not null) return rootChildren.Key;

        return index.TryGet(root)?.LocalName;
    }

    public Sheet Build(XmlIndex index, string recordElement, Func<long, bool>? isVisible = null)
    {
        var records = index.EnumerateAll()
            .Where(n => string.Equals(n.LocalName, recordElement, StringComparison.Ordinal))
            .Where(n => isVisible is null || isVisible(n.Id))
            .ToList();

        var columns = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var allRows = new List<Row>();

        foreach (var record in records)
        {
            var rowsForRec = ExpandRecord(index, record, prefix: "", isVisible, columns, seen);
            foreach (var r in rowsForRec)
                allRows.Add(new Row(r));
        }

        return new Sheet
        {
            RecordElement = recordElement,
            Columns = columns,
            Rows = allRows,
        };
    }

    /// <summary>
    /// Vertical/inverted export of a single element subtree: one row per
    /// leaf value, "Тег" column holds the path from <paramref name="root"/>
    /// (with [n] suffixes when same-named siblings repeat) and "Значение"
    /// holds the text / attribute value. Useful for inspecting one record
    /// in detail without flattening the whole document.
    /// </summary>
    public Sheet BuildVertical(XmlIndex index, XmlNodeRecord root, Func<long, bool>? isVisible = null)
    {
        const string KeyTag = "Тег";
        const string KeyValue = "Значение";
        var rows = new List<Row>();

        Walk(root, root.LocalName);

        return new Sheet
        {
            RecordElement = root.LocalName,
            Columns = new[] { KeyTag, KeyValue },
            Rows = rows,
        };

        void Walk(XmlNodeRecord node, string path)
        {
            foreach (var attr in node.Attributes)
                rows.Add(MakeRow(path + "/@" + attr.QualifiedName, attr.Value));

            var children = isVisible is null
                ? index.GetChildren(node.Id).ToList()
                : index.GetChildren(node.Id).Where(c => isVisible(c.Id)).ToList();

            if (children.Count == 0)
            {
                if (!string.IsNullOrEmpty(node.InlineText))
                    rows.Add(MakeRow(path, node.InlineText!));
                return;
            }

            // If the element itself has inline text alongside children
            // (mixed content), still surface it so nothing's lost.
            if (!string.IsNullOrEmpty(node.InlineText))
                rows.Add(MakeRow(path, node.InlineText!));

            var counts = children
                .GroupBy(c => c.LocalName, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
            var seen = new Dictionary<string, int>(StringComparer.Ordinal);

            foreach (var child in children)
            {
                seen.TryGetValue(child.LocalName, out var i);
                seen[child.LocalName] = i + 1;
                var segment = counts[child.LocalName] > 1
                    ? $"{child.LocalName}[{i + 1}]"
                    : child.LocalName;
                Walk(child, path + "/" + segment);
            }
        }

        static Row MakeRow(string tag, string value) =>
            new Row(new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [KeyTag] = tag,
                [KeyValue] = value,
            });
    }

    /// <summary>
    /// Returns one-or-more row dictionaries for <paramref name="node"/>. A
    /// singleton child contributes its value to every row. A repeating
    /// child group multiplies the current rows by the count of instances,
    /// so each instance ends up on its own row with the singleton fields
    /// duplicated. Path prefixes encode the full descent so headers like
    /// "Z_SL/SL/POL" carry the parent-tag context the user asked for.
    /// </summary>
    private static List<Dictionary<string, string>> ExpandRecord(
        XmlIndex index,
        XmlNodeRecord node,
        string prefix,
        Func<long, bool>? isVisible,
        List<string> columns,
        HashSet<string> seen)
    {
        var rows = new List<Dictionary<string, string>>
        {
            new Dictionary<string, string>(StringComparer.Ordinal),
        };

        foreach (var attr in node.Attributes)
        {
            var key = Combine(prefix, "@" + attr.QualifiedName);
            EnsureColumn(columns, seen, key);
            foreach (var r in rows) r[key] = attr.Value;
        }

        var children = isVisible is null
            ? index.GetChildren(node.Id).ToList()
            : index.GetChildren(node.Id).Where(c => isVisible(c.Id)).ToList();

        // Group same-named siblings — these are the "repeats" the user wants
        // to unfold into rows.
        var groups = children
            .GroupBy(c => c.LocalName, StringComparer.Ordinal)
            .ToList();

        foreach (var group in groups)
        {
            var items = group.ToList();
            var name = group.Key;
            var childPath = Combine(prefix, name);

            if (items.Count == 1)
            {
                rows = MergeIntoRows(rows, EmitFor(index, items[0], childPath, isVisible, columns, seen));
            }
            else
            {
                // Repeating: union all instances' rows, then cross-join with
                // the existing rows to multiply them out.
                var union = new List<Dictionary<string, string>>();
                foreach (var inst in items)
                    union.AddRange(EmitFor(index, inst, childPath, isVisible, columns, seen));
                rows = MergeIntoRows(rows, union);
            }
        }

        return rows;
    }

    private static List<Dictionary<string, string>> EmitFor(
        XmlIndex index,
        XmlNodeRecord node,
        string path,
        Func<long, bool>? isVisible,
        List<string> columns,
        HashSet<string> seen)
    {
        if (!index.HasChildren(node.Id))
        {
            // Leaf — single row carrying its text plus any attributes.
            var row = new Dictionary<string, string>(StringComparer.Ordinal);
            if (!string.IsNullOrEmpty(node.InlineText))
            {
                EnsureColumn(columns, seen, path);
                row[path] = node.InlineText!;
            }
            foreach (var attr in node.Attributes)
            {
                var attrKey = path + "/@" + attr.QualifiedName;
                EnsureColumn(columns, seen, attrKey);
                row[attrKey] = attr.Value;
            }
            return new List<Dictionary<string, string>> { row };
        }
        return ExpandRecord(index, node, path, isVisible, columns, seen);
    }

    /// <summary>
    /// Cross-joins existing rows with a set of incoming sub-rows. The
    /// incoming set models "one row per instance" of a repeating element.
    /// Only the FIRST cross-joined row for each existing base row carries
    /// the base values; subsequent rows leave those cells blank, giving a
    /// report-grouping look where parent/sibling values aren't duplicated
    /// down every row produced by an inner repeat.
    /// </summary>
    private static List<Dictionary<string, string>> MergeIntoRows(
        List<Dictionary<string, string>> existing,
        List<Dictionary<string, string>> incoming)
    {
        if (incoming.Count == 0) return existing;
        if (incoming.Count == 1)
        {
            // Singleton: just fold values into each existing row. No row
            // multiplication, so there's nothing to "blank" — the existing
            // row genuinely owns these values.
            var add = incoming[0];
            foreach (var r in existing)
                foreach (var kv in add)
                    r[kv.Key] = kv.Value;
            return existing;
        }

        var result = new List<Dictionary<string, string>>(existing.Count * incoming.Count);
        foreach (var baseRow in existing)
        {
            for (int j = 0; j < incoming.Count; j++)
            {
                Dictionary<string, string> merged;
                if (j == 0)
                {
                    // First sub-row keeps the parent context.
                    merged = new Dictionary<string, string>(baseRow, StringComparer.Ordinal);
                    foreach (var kv in incoming[j]) merged[kv.Key] = kv.Value;
                }
                else
                {
                    // Continuation rows: just the new repeat's data; parent
                    // columns stay empty so the value isn't repeated.
                    merged = new Dictionary<string, string>(incoming[j], StringComparer.Ordinal);
                }
                result.Add(merged);
            }
        }
        return result;
    }

    private static void EnsureColumn(List<string> columns, HashSet<string> seen, string key)
    {
        if (seen.Add(key)) columns.Add(key);
    }

    private static string Combine(string prefix, string segment) =>
        prefix.Length == 0 ? segment : prefix + "/" + segment;

    /// <summary>
    /// Writes the sheet to a real .xlsx file via ClosedXML. The first row is
    /// the path-based header, formatted bold; subsequent rows carry the
    /// flattened values. Auto-filter is enabled and columns are auto-sized.
    /// </summary>
    public async Task WriteExcelAsync(Sheet sheet, string path, CancellationToken ct = default)
    {
        await Task.Run(() =>
        {
            using var wb = new XLWorkbook();
            // Excel sheet name limit is 31 chars and disallows []:*?/\\.
            var name = SanitizeSheetName(sheet.RecordElement);
            var ws = wb.Worksheets.Add(name);

            for (int c = 0; c < sheet.Columns.Count; c++)
                ws.Cell(1, c + 1).Value = sheet.Columns[c];

            var headerRange = ws.Range(1, 1, 1, Math.Max(1, sheet.Columns.Count));
            headerRange.Style.Font.Bold = true;
            headerRange.Style.Fill.BackgroundColor = XLColor.LightGray;

            int row = 2;
            foreach (var r in sheet.Rows)
            {
                ct.ThrowIfCancellationRequested();
                for (int c = 0; c < sheet.Columns.Count; c++)
                {
                    if (r.Values.TryGetValue(sheet.Columns[c], out var v) && !string.IsNullOrEmpty(v))
                        ws.Cell(row, c + 1).SetValue(v);
                }
                row++;
            }

            if (sheet.Rows.Count > 0)
                ws.RangeUsed()!.SetAutoFilter();
            ws.SheetView.FreezeRows(1);
            ws.Columns().AdjustToContents(1, 200);

            wb.SaveAs(path);
        }, ct).ConfigureAwait(false);
    }

    private static string SanitizeSheetName(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (var ch in name)
            sb.Append(ch is '[' or ']' or '*' or '?' or '/' or '\\' or ':' ? '_' : ch);
        var clean = sb.ToString();
        return clean.Length > 31 ? clean.Substring(0, 31) : clean;
    }

    public async Task WriteCsvAsync(Sheet sheet, string path, CancellationToken ct = default)
    {
        var enc = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
        await using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None,
            bufferSize: 1 << 16, useAsync: true);
        await using var w = new StreamWriter(fs, enc);

        await w.WriteLineAsync(string.Join(';', sheet.Columns.Select(EscapeCsv))).ConfigureAwait(false);
        foreach (var row in sheet.Rows)
        {
            ct.ThrowIfCancellationRequested();
            var cells = sheet.Columns.Select(c => EscapeCsv(row.Values.TryGetValue(c, out var v) ? v : ""));
            await w.WriteLineAsync(string.Join(';', cells)).ConfigureAwait(false);
        }
    }

    private static string EscapeCsv(string value)
    {
        if (value.Length == 0) return "";
        bool needsQuotes = false;
        for (int i = 0; i < value.Length; i++)
        {
            var ch = value[i];
            if (ch is '"' or ';' or ',' or '\n' or '\r') { needsQuotes = true; break; }
        }
        if (!needsQuotes) return value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }
}
