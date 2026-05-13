using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using XmlEditor.Core.Model;

namespace XmlEditor.Core.Parsing;

public sealed class XmlIndexBuildOptions
{
    public int MaxInlineTextLength { get; init; } = 1024;
    public bool CollapseWhitespace { get; init; } = true;
    public int ProgressIntervalElements { get; init; } = 5_000;
}

/// <summary>
/// Streaming parser that walks the XML file with <see cref="XmlReader"/> and
/// produces an <see cref="XmlIndex"/>. Text content is captured as a truncated
/// inline snippet so the working set stays bounded; the file path is preserved
/// for on-demand re-reads.
/// </summary>
public sealed class XmlIndexBuilder
{
    public XmlIndexBuildOptions Options { get; }

    public XmlIndexBuilder(XmlIndexBuildOptions? options = null)
    {
        Options = options ?? new XmlIndexBuildOptions();
    }

    public async Task<XmlIndex> BuildAsync(
        string filePath,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(filePath))
            throw new FileNotFoundException("XML file not found", filePath);

        var fileSize = new FileInfo(filePath).Length;
        var index = new XmlIndex { FilePath = filePath, FileSize = fileSize };

        await using var fs = new FileStream(
            filePath, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 1 << 16, useAsync: true);

        var settings = new XmlReaderSettings
        {
            Async = true,
            DtdProcessing = DtdProcessing.Ignore,
            IgnoreComments = false,
            IgnoreProcessingInstructions = false,
            IgnoreWhitespace = false,
            CloseInput = false,
        };

        using var reader = XmlReader.Create(fs, settings);

        var stack = new Stack<XmlNodeRecord>();
        long? rootCandidate = null;
        int elementCount = 0;
        var textBuffer = new System.Text.StringBuilder();
        XmlNodeRecord? lastElement = null;

        while (await reader.ReadAsync().ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();

            switch (reader.NodeType)
            {
                case XmlNodeType.Element:
                {
                    FlushText();
                    var parent = stack.Count > 0 ? stack.Peek() : null;
                    var node = new XmlNodeRecord
                    {
                        Id = index.AllocateId(),
                        ParentId = parent?.Id,
                        Depth = stack.Count,
                        LocalName = reader.LocalName,
                        Prefix = string.IsNullOrEmpty(reader.Prefix) ? null : reader.Prefix,
                        NamespaceUri = string.IsNullOrEmpty(reader.NamespaceURI) ? null : reader.NamespaceURI,
                        StartOffset = -1,
                    };

                    if (reader.HasAttributes)
                    {
                        for (int i = 0; i < reader.AttributeCount; i++)
                        {
                            reader.MoveToAttribute(i);
                            node.Attributes.Add(new XmlAttributeRecord
                            {
                                Name = reader.LocalName,
                                Prefix = string.IsNullOrEmpty(reader.Prefix) ? null : reader.Prefix,
                                NamespaceUri = string.IsNullOrEmpty(reader.NamespaceURI) ? null : reader.NamespaceURI,
                                Value = reader.Value,
                            });
                        }
                        reader.MoveToElement();
                    }

                    var isEmpty = reader.IsEmptyElement;
                    node.IsEmpty = isEmpty;

                    index.AddNode(node);
                    rootCandidate ??= node.Id;
                    lastElement = node;

                    if (!isEmpty)
                        stack.Push(node);

                    elementCount++;
                    if (elementCount % Options.ProgressIntervalElements == 0)
                        progress?.Report(fileSize > 0 ? (double)fs.Position / fileSize : 0);
                    break;
                }
                case XmlNodeType.EndElement:
                {
                    FlushText();
                    if (stack.Count > 0) stack.Pop();
                    break;
                }
                case XmlNodeType.Text:
                case XmlNodeType.CDATA:
                case XmlNodeType.SignificantWhitespace:
                {
                    if (Options.MaxInlineTextLength <= 0) break;
                    var remaining = Options.MaxInlineTextLength - textBuffer.Length;
                    if (remaining <= 0) break;
                    var v = reader.Value;
                    if (v.Length <= remaining) textBuffer.Append(v);
                    else textBuffer.Append(v, 0, remaining);
                    break;
                }
            }
        }

        progress?.Report(1.0);
        return index;

        void FlushText()
        {
            if (textBuffer.Length == 0 || lastElement is null) return;
            var s = Options.CollapseWhitespace
                ? CollapseWhitespace(textBuffer.ToString())
                : textBuffer.ToString();
            if (!string.IsNullOrEmpty(s))
            {
                if (lastElement!.InlineText is null)
                    lastElement.InlineText = s;
                else
                    lastElement.InlineText += s;
            }
            textBuffer.Clear();
        }
    }

    private static string CollapseWhitespace(string s)
    {
        var sb = new System.Text.StringBuilder(s.Length);
        bool inWs = false;
        foreach (var c in s)
        {
            if (char.IsWhiteSpace(c))
            {
                if (!inWs) { sb.Append(' '); inWs = true; }
            }
            else { sb.Append(c); inWs = false; }
        }
        return sb.ToString().Trim();
    }
}
