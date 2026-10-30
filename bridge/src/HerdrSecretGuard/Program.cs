using System.Text;
using HerdrApprove;
using HerdrBridge.SecretGuard;

namespace HerdrSecretGuard;

/// <summary>
/// Hook <c>UserPromptSubmit</c> (contracts/secret-guard.md §1): Ereignis auf stdin, bei Treffer
/// <c>{"decision":"block","reason":…}</c> auf stdout. Kein Treffer oder Fehler → keine Ausgabe, Exit 0.
/// Registrierung (nur über bridge/scripts/register-secret-guard.ps1):
///   herdr-secret-guard --settings-add &lt;ein.json&gt; &lt;aus.json&gt; &lt;pfad-zur-exe&gt;
///   herdr-secret-guard --settings-remove &lt;ein.json&gt; &lt;aus.json&gt; &lt;pfad-zur-exe&gt;
/// Exit 3 bei fremden UserPromptSubmit-Hooks (Abbruch, nichts geschrieben).
/// </summary>
public static class Program
{
    public const string HookEvent = "UserPromptSubmit";
    public const int TimeoutSeconds = 10;

    public static int Main(string[] args)
    {
        if (args.Length > 0)
        {
            return Settings(args);
        }

        try
        {
            using var reader = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
            var buffer = new char[SecretGuardHook.MaxPromptChars * 2];
            var read = reader.ReadBlock(buffer, 0, buffer.Length);
            var output = SecretGuardHook.Evaluate(new string(buffer, 0, read), SecretPatterns.Load(null, SecretGuardHook.Log), SecretGuardHook.Log);
            if (output.Length > 0)
            {
                using var stdout = Console.OpenStandardOutput();
                stdout.Write(new UTF8Encoding(false).GetBytes(output + "\n"));
            }
        }
        catch (Exception ex)
        {
            // Hilfe gegen Versehen, keine Sicherheitsgrenze: nie die Arbeit blockieren.
            SecretGuardHook.Log("interner Fehler: " + ex.GetType().Name);
        }

        return 0;
    }

    private static int Settings(string[] args)
    {
        try
        {
            switch (args[0])
            {
                case "--settings-add" when args.Length == 4:
                    File.WriteAllText(args[2], SettingsEditor.Add(ReadOrEmpty(args[1]), args[3], HookEvent, TimeoutSeconds, matcher: null),
                        new UTF8Encoding(false));
                    return 0;
                case "--settings-remove" when args.Length == 4:
                    File.WriteAllText(args[2], SettingsEditor.Remove(ReadOrEmpty(args[1]), args[3], HookEvent), new UTF8Encoding(false));
                    return 0;
                default:
                    Console.Error.WriteLine("Aufruf: herdr-secret-guard < ereignis.json | --settings-add <ein> <aus> <exe> | --settings-remove <ein> <aus> <exe>");
                    return 2;
            }
        }
        catch (ForeignHookException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 3;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException)
        {
            Console.Error.WriteLine("Fehler: " + ex.Message);
            return 1;
        }
    }

    private static string ReadOrEmpty(string path) => File.Exists(path) ? File.ReadAllText(path) : "";
}
