using HerdrBridge.Rules;
using HerdrBridge.Workflow;

namespace HerdrBridge.Tests;

/// <summary>Fact, der als übersprungen gemeldet wird (nicht still bestanden), wenn hier kein Symlink anlegbar ist (Windows ohne Entwicklermodus/Rechte).</summary>
public sealed class SymlinkFactAttribute : FactAttribute
{
    public SymlinkFactAttribute()
    {
        var dir = Path.Combine(Path.GetTempPath(), "symprobe-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir);
            var target = Path.Combine(dir, "t");
            File.WriteAllText(target, "x");
            File.CreateSymbolicLink(Path.Combine(dir, "l"), target);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        {
            Skip = "Symlink hier nicht anlegbar (fehlende Rechte)";
        }
        finally
        {
            try
            {
                Directory.Delete(dir, true);
            }
            catch (IOException)
            {
            }
        }
    }
}

public sealed class AusnahmenReaderTests : IDisposable
{
    private const string Yaml = "v: 1\nausnahmen:\n  - {ausnahme: A-1, projekt: demo, klasse: rot, route: cloud, bis: 2027-03-31}\n";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ausn-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> _warnings = [];

    public AusnahmenReaderTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, true);

    private AusnahmenSet Read(string path) => AusnahmenReader.Read(path, _warnings.Add);

    [Fact]
    public void Gueltig()
    {
        var p = Path.Combine(_dir, "a.yaml");
        File.WriteAllText(p, Yaml);
        var set = Read(p);
        Assert.True(set.Valid);
        Assert.Single(set.Eintraege);
        Assert.Empty(_warnings);
    }

    [Fact]
    public void DateiWirdBeiJedemLesenNeuGelesen()
    {
        var p = Path.Combine(_dir, "a.yaml");
        File.WriteAllText(p, Yaml);
        Assert.Single(Read(p).Eintraege);
        File.WriteAllText(p, "v: 1\nausnahmen: []\n");
        Assert.Empty(Read(p).Eintraege);
    }

    [Fact]
    public void DateiFehlt_KeineAusnahmenKeineWarnung()
    {
        var set = Read(Path.Combine(_dir, "gibtsnicht.yaml"));
        Assert.True(set.Valid);
        Assert.Empty(set.Eintraege);
        Assert.Empty(_warnings);
    }

    [Fact]
    public void Ungueltig_Warnung()
    {
        var p = Path.Combine(_dir, "a.yaml");
        File.WriteAllText(p, "v: 7\n");
        Assert.False(Read(p).Valid);
        Assert.Single(_warnings);
    }

    [Fact]
    public void ZuGross_Ungueltig()
    {
        var p = Path.Combine(_dir, "a.yaml");
        File.WriteAllText(p, Yaml + "# " + new string('x', 9000));
        Assert.False(Read(p).Valid);
        Assert.Single(_warnings);
    }

    [Fact]
    public void KeinUtf8_Ungueltig()
    {
        var p = Path.Combine(_dir, "a.yaml");
        File.WriteAllBytes(p, [0x76, 0x3A, 0xFF, 0xFE, 0x0A]);
        Assert.False(Read(p).Valid);
    }

    [SymlinkFact]
    public void ReparsePoint_Ungueltig()
    {
        var target = Path.Combine(_dir, "ziel.yaml");
        File.WriteAllText(target, Yaml);
        var link = Path.Combine(_dir, "link.yaml");
        File.CreateSymbolicLink(link, target);
        var set = Read(link);
        Assert.False(set.Valid);
        Assert.Empty(set.Eintraege);
    }

    [Theory]
    [InlineData(4000)]
    [InlineData(8000)]
    public void TiefVerschachtelt_Ungueltig_OhneAbsturz(int tiefe)
    {
        var p = Path.Combine(_dir, "a.yaml");
        File.WriteAllText(p, "v: 1\nausnahmen: " + new string('[', tiefe));
        Assert.False(Read(p).Valid); // <= 8 KB, sonst greift die Größenprüfung; hier zählt die Tiefe
    }

    [Theory]
    [InlineData("? - ")]
    [InlineData("- ? ")]
    public void VerschachtelteIndikatoren_1900Ebenen_Ungueltig_OhneAbsturz(string einheit)
    {
        var p = Path.Combine(_dir, "a.yaml");
        File.WriteAllText(p, "v: 1\nausnahmen:\n" + string.Concat(Enumerable.Repeat(einheit, 1900)));
        Assert.False(Read(p).Valid);
    }

    [Fact]
    public void YamlFile_Ueber64KB_IstEinIOFehler_MitKlarerMeldung()
    {
        var p = Path.Combine(_dir, "bridge.yaml");
        File.WriteAllText(p, "# " + new string('x', 70 * 1024));
        var ex = Assert.Throws<YamlFileTooLargeException>(() => YamlFile.ReadAllText(p));
        Assert.IsAssignableFrom<IOException>(ex);
        Assert.Equal("bridge.yaml ist größer als 64 KB", ex.Message);
        Assert.Throws<YamlFileTooLargeException>(() => HerdrBridge.Config.BridgeConfig.Load(p));
        File.WriteAllText(p, "# klein\n");
        Assert.Equal("# klein\n", YamlFile.ReadAllText(p));
    }

    [Fact]
    public void Kommentar_Variante_4000_Ebenen_in_projects_yaml_ohne_Absturz()
    {
        var p = Path.Combine(_dir, "projects.yaml");
        File.WriteAllText(p, "v: 0\nprojekte: " + string.Concat(Enumerable.Repeat("[ # ]]]]\n", 4000)));
        Assert.Null(ProjectRegister.Parse(YamlFile.ReadAllText(p)));
    }

    [Fact]
    public async Task Cli_MitUndOhneAusnahmenDatei()
    {
        var briefing = Path.Combine(_dir, "b.md");
        File.WriteAllText(briefing, "---\nbriefing: 1\nid: demo\ntitle: \"Demo\"\ndata:\n  class: rot\n  route: cloud\n  ausnahme: A-1\n---\n");
        var ausn = Path.Combine(_dir, "ausnahmen.yaml");
        File.WriteAllText(ausn, Yaml);

        async Task<string> Run(string? file)
        {
            var o = new StringWriter();
            Assert.Equal(0, await PreCheckCli.RunAsync(briefing, null, file, o, new StringWriter(), TimeProvider.System));
            return o.ToString().Replace(" ", "", StringComparison.Ordinal);
        }

        var mit = await Run(ausn);
        Assert.Contains("\"code\":\"C_ausnahme\",\"stufe\":\"hinweis\"", mit, StringComparison.Ordinal);
        Assert.Contains("\"code\":\"C_rot_cloud\",\"stufe\":\"hinweis\"", mit, StringComparison.Ordinal);
        var ohne = await Run(null);
        Assert.Contains("\"code\":\"C_ausnahme\",\"stufe\":\"fehler\"", ohne, StringComparison.Ordinal);
        Assert.Contains("\"code\":\"C_rot_cloud\",\"stufe\":\"fehler\"", ohne, StringComparison.Ordinal);
    }
}
