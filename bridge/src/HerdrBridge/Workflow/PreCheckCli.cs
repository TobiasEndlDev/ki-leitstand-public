using System.Security.Cryptography;
using System.Text;
using HerdrBridge.Rules;
using HerdrBridge.SecretGuard;

namespace HerdrBridge.Workflow;

/// <summary>
/// <c>HerdrBridge --vorpruefen &lt;datei&gt; [--register &lt;projects.yaml&gt;] [--ausnahmen &lt;ausnahmen.yaml&gt;]</c>: gibt <c>vorpruefung.json</c> auf stdout aus.
/// Ohne MQTT, ohne Herdr (Workspace-Liste leer), ohne Schreibzugriff.
/// </summary>
public static class PreCheckCli
{
    public static async Task<int> RunAsync(string file, string? registerFile, string? ausnahmenFile, TextWriter output, TextWriter error, TimeProvider time)
    {
        byte[] bytes;
        string text;
        try
        {
            bytes = await File.ReadAllBytesAsync(file).ConfigureAwait(false);
            var offset = bytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }) ? 3 : 0;
            text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes, offset, bytes.Length - offset);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            await error.WriteLineAsync("Datei nicht lesbar oder kein UTF-8: " + ex.GetType().Name).ConfigureAwait(false);
            return 2;
        }

        ProjectRegister? register = null;
        if (registerFile is not null)
        {
            try
            {
                register = ProjectRegister.Parse(await File.ReadAllTextAsync(registerFile, Encoding.UTF8).ConfigureAwait(false));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                register = null; // B_register = fehler
            }
        }
        else
        {
            register = ProjectRegister.Empty;
        }

        var ausnahmen = ausnahmenFile is null ? AusnahmenSet.Empty : AusnahmenReader.Read(ausnahmenFile, m => error.WriteLine(m));
        var patterns = SecretPatterns.Load(null, m => error.WriteLine(m));
        var result = PreCheck.Run(new PreCheckInput(text, register, [], t => SecretPatterns.Scan(t, patterns).Count > 0, time.GetUtcNow(),
            Convert.ToHexStringLower(SHA256.HashData(bytes)), ausnahmen));
        await output.WriteLineAsync(result.ToJson()).ConfigureAwait(false);
        return 0;
    }
}
