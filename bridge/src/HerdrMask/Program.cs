using System.Text;
using HerdrBridge.SecretGuard;

namespace HerdrMask;

/// <summary>
/// <c>herdr-mask [--check] [Datei]</c> (contracts/secret-guard.md §2): liest Datei oder stdin, schreibt maskiert nach stdout.
/// <c>--check</c>: nur die Anzahl der Treffer ausgeben, Exit 1 bei Treffern.
/// Zuordnung <c>%APPDATA%\herdr-ha-bridge\mask-names.txt</c> (<c>wert=&lt;NAME&gt;</c>, nur lokal).
/// </summary>
public static class Program
{
    public static int Main(string[] args)
    {
        var check = args.Contains("--check");
        var files = args.Where(a => a != "--check").ToList();
        if (files.Count > 1 || files.Any(f => f.StartsWith("--", StringComparison.Ordinal)))
        {
            Console.Error.WriteLine("Aufruf: herdr-mask [--check] [Datei]");
            return 2;
        }

        try
        {
            var utf8 = new UTF8Encoding(false);
            var input = files.Count == 1 ? File.ReadAllText(files[0], utf8) : new StreamReader(Console.OpenStandardInput(), utf8).ReadToEnd();
            var names = File.Exists(Masker.NamesFile) ? Masker.ParseNames(File.ReadAllText(Masker.NamesFile, utf8)) : [];
            var (masked, count) = Masker.Mask(input, SecretPatterns.Load(null, m => Console.Error.WriteLine(m)), names);
            using var stdout = Console.OpenStandardOutput();
            stdout.Write(utf8.GetBytes(check ? count + "\n" : masked));
            return check && count > 0 ? 1 : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine("Fehler: " + ex.GetType().Name);
            return 2;
        }
    }
}
