using System.Runtime.CompilerServices;
using System.Text;

namespace XmlEditor.Core;

/// <summary>
/// Registers <see cref="CodePagesEncodingProvider"/> so legacy encodings
/// (windows-1251, koi8-r, cp866, ...) become resolvable by name. Triggered
/// before any XmlReader runs via a module initializer.
/// </summary>
internal static class EncodingBootstrap
{
    private static int _initialized;

    [ModuleInitializer]
    internal static void Initialize()
    {
        if (System.Threading.Interlocked.Exchange(ref _initialized, 1) == 0)
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }
}
