using System;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Threading;
using YamlDotNet.Core;

namespace HerdrBridge.Rules;

/// <summary>
/// Schutz vor tief verschachteltem YAML: YamlDotNet rekursiert, ein StackOverflow ist nicht fangbar und beendet die Bridge.
/// Tragend ist <see cref="Run{T}"/> (Größengrenze + eigener Thread mit 256 MB Stack); <see cref="IsTooDeep"/> ist nur ein Frühfilter.
/// </summary>
public static class YamlGuard
{
    public const int MaxDepth = 64;

    /// <summary>Obergrenze für jede YAML-Datei und jeden Kopf, die durch YamlDotNet läuft (Bytes, UTF-8).</summary>
    public const int MaxBytes = 64 * 1024;

    public const int StackBytes = 256 * 1024 * 1024;

    /// <summary>
    /// Führt <paramref name="parse"/> (alle YamlDotNet-Aufrufe auf <paramref name="yaml"/>) aus, nachdem Größe und Tiefe geprüft sind,
    /// auf einem eigenen Thread mit großem Stack. Ausnahmen kommen unverändert beim Aufrufer an. Zu groß oder zu tief → <see cref="YamlException"/>.
    /// </summary>
    public static T Run<T>(string? yaml, Func<T> parse)
    {
        EnsureShallow(yaml);
        T? result = default;
        ExceptionDispatchInfo? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                result = parse();
            }
            catch (Exception ex)
            {
                error = ExceptionDispatchInfo.Capture(ex);
            }
        }, StackBytes) { IsBackground = true, Name = "yaml" };
        thread.Start();
        thread.Join();
        error?.Throw();
        return result!;
    }

    /// <summary>Größe (&gt; 64 KB) und Tiefe (Frühfilter) prüfen; wirft <see cref="YamlException"/>.</summary>
    public static void EnsureShallow(string? yaml)
    {
        if (yaml is not null && (yaml.Length > MaxBytes || Encoding.UTF8.GetByteCount(yaml) > MaxBytes))
        {
            throw new YamlException("YAML größer als 64 KB");
        }

        if (IsTooDeep(yaml))
        {
            throw new YamlException("YAML zu tief verschachtelt");
        }
    }

    /// <summary>
    /// Frühfilter, linear: Tiefe je Zeile = offene Flow-Klammern (<c>[</c>/<c>{</c> minus <c>]</c>/<c>}</c>, nie unter 0; Kommentare und
    /// Zeichenketten in Anführungszeichen zählen nicht) + Einrückung + alle Indikatoren <c>- </c> und <c>? </c> der Zeile. Maximum 64.
    /// </summary>
    public static bool IsTooDeep(string? yaml, int max = MaxDepth)
    {
        if (string.IsNullOrEmpty(yaml))
        {
            return false;
        }

        var flow = 0;
        var i = 0;
        while (i < yaml.Length)
        {
            var indent = 0;
            while (i < yaml.Length && yaml[i] == ' ')
            {
                indent++;
                i++;
            }

            var indicators = 0;
            var quote = (char)0;
            var prevBreak = true; // Zeilenanfang oder nach Leerraum bzw. Flow-Zeichen
            while (i < yaml.Length && yaml[i] != '\n')
            {
                var ch = yaml[i];
                if (quote != 0)
                {
                    if (ch == '\\' && quote == '"')
                    {
                        i++; // Escape überspringen
                    }
                    else if (ch == quote)
                    {
                        quote = (char)0;
                    }
                }
                else if (ch == '#' && prevBreak)
                {
                    while (i < yaml.Length && yaml[i] != '\n')
                    {
                        i++;
                    }

                    break;
                }
                else if ((ch == '"' || ch == (char)39) && prevBreak)
                {
                    quote = ch;
                }
                else if (ch is '[' or '{')
                {
                    flow++;
                }
                else if (ch is ']' or '}')
                {
                    if (flow > 0)
                    {
                        flow--;
                    }
                }
                else if ((ch == '-' || ch == '?') && prevBreak && (i + 1 >= yaml.Length || yaml[i + 1] is ' ' or '\t' or '\r' or '\n'))
                {
                    indicators++;
                }

                if (flow + indent + indicators > max)
                {
                    return true;
                }

                prevBreak = ch is ' ' or '\t' or '[' or '{' or ',' or ':';
                i++;
            }

            i++; // '\n'
        }

        return false;
    }
}
