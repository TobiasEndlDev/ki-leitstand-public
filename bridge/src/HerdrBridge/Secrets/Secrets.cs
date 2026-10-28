using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace HerdrBridge.Secrets;

/// <summary>Quelle für Secrets. Werte werden beim Lesen im <see cref="SecretRedactor"/> registriert.</summary>
public interface ISecretSource
{
    /// <summary>Strata-Key aus der Benutzer-Umgebungsvariable STRATA_API_KEY (zur Laufzeit gelesen) oder null.</summary>
    string? GetStrataApiKey();

    /// <summary>MQTT-Passwort aus dem Windows-Anmeldeinformationsspeicher oder null.</summary>
    string? GetMqttPassword(string credentialTarget);
}

public sealed class WindowsSecretSource : ISecretSource
{
    public string? GetStrataApiKey()
    {
        var key = Environment.GetEnvironmentVariable("STRATA_API_KEY", EnvironmentVariableTarget.User);
        if (string.IsNullOrWhiteSpace(key))
        {
            return null;
        }

        SecretRedactor.Register(key);
        return key;
    }

    public string? GetMqttPassword(string credentialTarget)
    {
        var password = CredentialManager.ReadGenericPassword(credentialTarget);
        if (password is not null)
        {
            SecretRedactor.Register(password);
        }

        return password;
    }
}

/// <summary>Lesen einer generischen Anmeldeinformation per CredReadW (advapi32), ohne externes Paket.</summary>
internal static class CredentialManager
{
    private const int CredTypeGeneric = 1;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public int Flags;
        public int Type;
        public IntPtr TargetName;
        public IntPtr Comment;
        public FILETIME LastWritten;
        public int CredentialBlobSize;
        public IntPtr CredentialBlob;
        public int Persist;
        public int AttributeCount;
        public IntPtr Attributes;
        public IntPtr TargetAlias;
        public IntPtr UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(string target, int type, int reservedFlag, out IntPtr credential);

    [DllImport("advapi32.dll", SetLastError = false)]
    private static extern void CredFree(IntPtr buffer);

    public static string? ReadGenericPassword(string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        if (!CredRead(target, CredTypeGeneric, 0, out var ptr))
        {
            return null;
        }

        try
        {
            var cred = Marshal.PtrToStructure<Credential>(ptr);
            if (cred.CredentialBlobSize <= 0 || cred.CredentialBlob == IntPtr.Zero)
            {
                return null;
            }

            // cmdkey und die Anmeldeinformationsverwaltung speichern UTF-16LE.
            var value = Marshal.PtrToStringUni(cred.CredentialBlob, cred.CredentialBlobSize / 2);
            return string.IsNullOrEmpty(value) ? null : value;
        }
        finally
        {
            CredFree(ptr);
        }
    }
}

/// <summary>
/// Letzte Verteidigungslinie: bekannte Secret-Werte werden aus jeder Logzeile entfernt.
/// Der Code loggt Secrets ohnehin nie; das hier fängt Fehlertexte Dritter ab.
/// </summary>
public static class SecretRedactor
{
    private static volatile string[] _secrets = [];
    private static readonly Lock Gate = new();

    public const string Mask = "***";

    public static void Register(string? secret)
    {
        if (string.IsNullOrEmpty(secret) || secret.Length < 4)
        {
            return;
        }

        lock (Gate)
        {
            if (_secrets.Contains(secret, StringComparer.Ordinal))
            {
                return;
            }

            // Längere zuerst, damit Teilstrings nicht übrig bleiben.
            _secrets = _secrets.Append(secret).OrderByDescending(s => s.Length).ToArray();
        }
    }

    public static string Redact(string text)
    {
        var secrets = _secrets;
        foreach (var secret in secrets)
        {
            if (text.Contains(secret, StringComparison.Ordinal))
            {
                text = text.Replace(secret, Mask, StringComparison.Ordinal);
            }

            // Auch den Key-Anfang (10 Zeichen, wie ihn strata launch ausgibt) maskieren.
            if (secret.Length >= 16)
            {
                var prefix = secret[..10];
                if (text.Contains(prefix, StringComparison.Ordinal))
                {
                    text = text.Replace(prefix, Mask, StringComparison.Ordinal);
                }
            }
        }

        return text;
    }

    internal static void ResetForTests()
    {
        lock (Gate)
        {
            _secrets = [];
        }
    }
}
