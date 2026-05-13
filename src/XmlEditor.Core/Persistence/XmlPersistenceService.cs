using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using XmlEditor.Core.Parsing;

namespace XmlEditor.Core.Persistence;

public sealed class XmlPersistenceService
{
    /// <summary>
    /// Writes the in-memory index back to <paramref name="filePath"/>. Note: any
    /// inline text that was truncated during load will be persisted in its
    /// truncated form. Callers that require fidelity for text-heavy nodes
    /// should re-load the file with <c>MaxInlineTextLength</c> raised, or fall
    /// back to a streaming patch save (future work).
    /// </summary>
    public async Task SaveAsync(XmlIndex index, string filePath, CancellationToken ct = default)
    {
        if (index.RootId is not long root) return;

        var settings = new XmlWriterSettings
        {
            Async = true,
            Indent = true,
            IndentChars = "  ",
            Encoding = new System.Text.UTF8Encoding(false),
            OmitXmlDeclaration = false,
            CloseOutput = true,
        };

        var tempPath = filePath + ".tmp";
        await using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None,
            bufferSize: 1 << 16, useAsync: true))
        await using (var writer = XmlWriter.Create(fs, settings))
        {
            await writer.WriteStartDocumentAsync().ConfigureAwait(false);
            await WriteNodeAsync(writer, index, root, ct).ConfigureAwait(false);
            await writer.WriteEndDocumentAsync().ConfigureAwait(false);
            await writer.FlushAsync().ConfigureAwait(false);
        }

        if (File.Exists(filePath))
            File.Replace(tempPath, filePath, filePath + ".bak", ignoreMetadataErrors: true);
        else
            File.Move(tempPath, filePath);
    }

    private static async Task WriteNodeAsync(XmlWriter w, XmlIndex index, long nodeId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var n = index.TryGet(nodeId);
        if (n is null) return;

        await w.WriteStartElementAsync(n.Prefix, n.LocalName, n.NamespaceUri).ConfigureAwait(false);
        foreach (var a in n.Attributes)
            await w.WriteAttributeStringAsync(a.Prefix, a.Name, a.NamespaceUri, a.Value).ConfigureAwait(false);

        if (!string.IsNullOrEmpty(n.InlineText))
            await w.WriteStringAsync(n.InlineText).ConfigureAwait(false);

        foreach (var childId in index.GetChildIds(n.Id))
            await WriteNodeAsync(w, index, childId, ct).ConfigureAwait(false);

        await w.WriteEndElementAsync().ConfigureAwait(false);
    }
}
