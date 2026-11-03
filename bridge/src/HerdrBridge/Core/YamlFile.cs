using System.Text;
using HerdrBridge.Rules;

namespace HerdrBridge;

/// <summary>Datei größer als <see cref="YamlGuard.MaxBytes"/>. Ein <see cref="IOException"/>, damit alle bisherigen Lesefehler-Pfade sie fangen.</summary>
public sealed class YamlFileTooLargeException(string name) : IOException($"{name} ist größer als 64 KB")
{
}

/// <summary>Liest YAML-Dateien (projects.yaml, workflow.yaml, jobs.yaml, bridge.yaml) mit Größengrenze 64 KB, bevor der Inhalt in den Speicher kommt.</summary>
public static class YamlFile
{
    public static string ReadAllText(string path)
    {
        var info = new FileInfo(path);
        if (info.Exists && info.Length > YamlGuard.MaxBytes)
        {
            throw new YamlFileTooLargeException(info.Name);
        }

        return File.ReadAllText(path, Encoding.UTF8);
    }
}
