using System.Text;

namespace Gcs.Logging;

/// <summary>
/// Windows-1252, the encoding the legacy GUI wrote its flight logs with.
///
/// .NET Core only ships the built-in encodings, so the code-page provider has to be
/// registered once before <c>Encoding.GetEncoding(1252)</c> will answer — the type lives
/// in the in-box System.Text.Encoding.CodePages assembly, no package needed.
/// </summary>
public static class Cp1252
{
    /// <summary>
    /// Note the ordering trap: static field initializers run before the static constructor,
    /// so the provider has to be registered inside the factory that produces the value.
    /// </summary>
    public static Encoding Instance { get; } = Create();

    private static Encoding Create()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(1252);
    }
}
