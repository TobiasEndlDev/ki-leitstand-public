using System.Text;
using HerdrBridge.Rules;

namespace HerdrBridge.Workflow;

/// <summary>
/// Liest <c>config\ausnahmen.yaml</c> (workflow-v1 §9a) bei jeder Vorprüfung. Fehlt die Datei: keine Ausnahmen.
/// Zu groß (&gt; 8 KB), Reparse-Point, unlesbar oder ungültig: <see cref="AusnahmenSet.Invalid"/> plus Warnung (ohne Dateiinhalt).
/// </summary>
public static class AusnahmenReader
{
    public static AusnahmenSet Read(string path, Action<string> warn)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                return AusnahmenSet.Empty;
            }

            if (info.Attributes.HasFlag(FileAttributes.ReparsePoint) || info.LinkTarget is not null)
            {
                warn("ausnahmen.yaml ist ein Link – keine Ausnahmen");
                return AusnahmenSet.Invalid;
            }

            if (info.Length > AusnahmenSet.MaxBytes)
            {
                warn("ausnahmen.yaml größer als 8 KB – keine Ausnahmen");
                return AusnahmenSet.Invalid;
            }

            var bytes = File.ReadAllBytes(path);
            if (bytes.Length > AusnahmenSet.MaxBytes)
            {
                warn("ausnahmen.yaml größer als 8 KB – keine Ausnahmen");
                return AusnahmenSet.Invalid;
            }

            var offset = bytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }) ? 3 : 0;
            var set = AusnahmenSet.Parse(new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes, offset, bytes.Length - offset));
            if (!set.Valid)
            {
                warn("ausnahmen.yaml ungültig – keine Ausnahmen");
            }

            return set;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            warn("ausnahmen.yaml nicht lesbar (" + ex.GetType().Name + ") – keine Ausnahmen");
            return AusnahmenSet.Invalid;
        }
    }
}
