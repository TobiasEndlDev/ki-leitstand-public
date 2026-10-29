using System.Text;

namespace HerdrApprove;

/// <summary>
/// herdr-approve – Hook für Claude Codes <c>PermissionRequest</c>.
/// Ohne Argumente: liest das Ereignis von stdin, gibt höchstens eine Entscheidung aus (approval-v1 §4), Exit immer 0.
/// Hilfsmodus für register-approve-hook.ps1 (schreibt nur in die angegebene Ausgabedatei):
///   herdr-approve --settings-add &lt;ein.json&gt; &lt;aus.json&gt; &lt;pfad-zur-exe&gt;
///   herdr-approve --settings-remove &lt;ein.json&gt; &lt;aus.json&gt; &lt;pfad-zur-exe&gt;
/// Exit 3 bei fremden PermissionRequest-Hooks (Abbruch, nichts geschrieben).
/// </summary>
public static class Program
{
    private const int MaxStdinBytes = 4 * 1024 * 1024;

    public static async Task<int> Main(string[] args)
    {
        if (args.Length > 0)
        {
            return RunSettingsTool(args);
        }

        try
        {
            var stdin = await ReadStdinAsync().ConfigureAwait(false);
            if (stdin is null)
            {
                return 0;
            }

            var output = await HookRunner.RunAsync(stdin, new HookOptions(), CancellationToken.None).ConfigureAwait(false);
            if (output is not null)
            {
                var stdout = Console.OpenStandardOutput();
                var bytes = new UTF8Encoding(false).GetBytes(output);
                await stdout.WriteAsync(bytes).ConfigureAwait(false);
                await stdout.FlushAsync().ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
            // ohne Entscheidung
        }

        return 0;
    }

    private static async Task<string?> ReadStdinAsync()
    {
        await using var stdin = Console.OpenStandardInput();
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int n;
        while ((n = await stdin.ReadAsync(chunk).ConfigureAwait(false)) > 0)
        {
            buffer.Write(chunk, 0, n);
            if (buffer.Length > MaxStdinBytes)
            {
                return null;
            }
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static int RunSettingsTool(string[] args)
    {
        try
        {
            switch (args[0])
            {
                case "--settings-add" when args.Length == 4:
                    File.WriteAllText(args[2], SettingsEditor.Add(ReadOrEmpty(args[1]), args[3]), new UTF8Encoding(false));
                    break;
                case "--settings-remove" when args.Length == 4:
                    File.WriteAllText(args[2], SettingsEditor.Remove(ReadOrEmpty(args[1]), args[3]), new UTF8Encoding(false));
                    break;
                default:
                    Console.Error.WriteLine("Aufruf: herdr-approve --settings-add <ein> <aus> <exe> | --settings-remove <ein> <aus> <exe>");
                    return 2;
            }

            return 0;
        }
        catch (ForeignHookException ex)
        {
            // approval-v1 §11.3: abbrechen statt warnen; Ausgabedatei wird nicht geschrieben.
            Console.Error.WriteLine("ABBRUCH: weitere PermissionRequest-Hooks vorhanden (approval-v1 §4/§11.3):");
            foreach (var cmd in ex.Commands)
            {
                Console.Error.WriteLine("  " + cmd);
            }

            return 3;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            Console.Error.WriteLine("Fehler: " + ex.Message);
            return 1;
        }
    }

    private static string ReadOrEmpty(string path) => File.Exists(path) ? File.ReadAllText(path) : "";
}
