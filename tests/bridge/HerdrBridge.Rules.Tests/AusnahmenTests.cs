namespace HerdrBridge.Rules.Tests;

/// <summary>workflow-v1 1.2 (§4.2 C_ausnahme, §9a): Parser und Wirkung auf C_rot_cloud.</summary>
public sealed class AusnahmenTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 4, 12, 0, 0, TimeSpan.Zero);

    private const string Yaml = "v: 1\nausnahmen:\n  - {ausnahme: A-1, projekt: demo, klasse: rot, route: cloud, bis: 2027-03-31}\n";

    private static string Briefing(string klasse = "rot", string route = "cloud", string? ausnahme = "A-1", string extra = "")
    {
        var data = $"  class: {klasse}\n  route: {route}\n" + (ausnahme is null ? "" : $"  ausnahme: {ausnahme}\n");
        return "---\nbriefing: 1\nid: demo\ntitle: \"Demo\"\ncreated: 2026-11-04\nrepo: demo-repo\nworkspace: demo-bau\ndata:\n" + data
            + "budget:\n  total_pct: 20\n  models: {koordinator: opus, umsetzung: opus, review: opus}\n"
            + "capabilities:\n  ha: none\n  internet: none\n  ports: []\n  secrets: []\n  admin_steps: []\n  hardware: []\n  external_services: []\n"
            + "tobias_tasks: []\napprovals: [annahme]\nabort_if:\n  - \"x\"\n---\n\n# Demo\n" + extra + "\n";
    }

    private static PreCheckResult Run(string text, AusnahmenSet? set, Func<string, bool>? secret = null) =>
        PreCheck.Run(new PreCheckInput(text, ProjectRegister.Empty, [], secret ?? (_ => false), Now, "abc", set));

    private static string? Stufe(PreCheckResult r, string code) => r.Punkte.FirstOrDefault(p => p.Code == code)?.Stufe;

    [Fact]
    public void Gueltig_RotCloudWirdHinweis()
    {
        var r = Run(Briefing(), AusnahmenSet.Parse(Yaml));
        Assert.Equal("hinweis", Stufe(r, "C_ausnahme"));
        Assert.Equal("hinweis", Stufe(r, "C_rot_cloud"));
        Assert.Contains(r.Punkte, p => p.Code == "C_ausnahme" && p.Text == "Ausnahme A-1 aktiv bis 2027-03-31");
        Assert.DoesNotContain(r.Punkte, p => p.Code == "A_pflichtfeld");
    }

    [Fact]
    public void OhneKopfFeld_KeinC_ausnahme_UndRotCloudBleibtFehler()
    {
        var r = Run(Briefing(ausnahme: null), AusnahmenSet.Parse(Yaml));
        Assert.Null(Stufe(r, "C_ausnahme"));
        Assert.Equal("fehler", Stufe(r, "C_rot_cloud"));
    }

    [Fact]
    public void BisHeute_GiltNochAbgelaufenNicht()
    {
        var heute = Yaml.Replace("2027-03-31", "2026-11-04", StringComparison.Ordinal);
        Assert.Equal("hinweis", Stufe(Run(Briefing(), AusnahmenSet.Parse(heute)), "C_ausnahme"));
        var gestern = Yaml.Replace("2027-03-31", "2026-11-03", StringComparison.Ordinal);
        var r = Run(Briefing(), AusnahmenSet.Parse(gestern));
        Assert.Equal("fehler", Stufe(r, "C_ausnahme"));
        Assert.Equal("fehler", Stufe(r, "C_rot_cloud"));
    }

    [Fact]
    public void AnderesProjekt_Fehler()
    {
        var r = Run(Briefing(), AusnahmenSet.Parse(Yaml.Replace("projekt: demo", "projekt: anderes", StringComparison.Ordinal)));
        Assert.Equal("fehler", Stufe(r, "C_ausnahme"));
        Assert.Equal("fehler", Stufe(r, "C_rot_cloud"));
    }

    [Theory]
    [InlineData("klasse: rot", "klasse: gelb")]
    [InlineData("route: cloud", "route: gemischt")]
    public void FalscheKlasseOderRouteImEintrag_Fehler(string from, string to)
    {
        var r = Run(Briefing(), AusnahmenSet.Parse(Yaml.Replace(from, to, StringComparison.Ordinal)));
        Assert.Equal("fehler", Stufe(r, "C_ausnahme"));
        Assert.Equal("fehler", Stufe(r, "C_rot_cloud"));
    }

    [Fact]
    public void KopfPasstNichtZumEintrag_Fehler()
    {
        Assert.Equal("fehler", Stufe(Run(Briefing(klasse: "gelb"), AusnahmenSet.Parse(Yaml)), "C_ausnahme"));
        Assert.Equal("fehler", Stufe(Run(Briefing(route: "gemischt"), AusnahmenSet.Parse(Yaml)), "C_ausnahme"));
    }

    [Fact]
    public void DateiFehlt_UndKopfFeldGesetzt_Fehler()
    {
        var r = Run(Briefing(), null);
        Assert.Equal("fehler", Stufe(r, "C_ausnahme"));
        Assert.Equal("fehler", Stufe(r, "C_rot_cloud"));
        Assert.Equal("rot", r.Ampel);
    }

    [Fact]
    public void EintragFehlt_Fehler()
    {
        var r = Run(Briefing(ausnahme: "A-2"), AusnahmenSet.Parse(Yaml));
        Assert.Equal("fehler", Stufe(r, "C_ausnahme"));
        Assert.Equal("fehler", Stufe(r, "C_rot_cloud"));
    }

    [Theory]
    [InlineData("a-1")]
    [InlineData("A-1234")]
    [InlineData("A-")]
    [InlineData("\"\"")]
    [InlineData("[A-1]")]
    public void UngueltigesMuster_Fehler(string wert)
    {
        var r = Run(Briefing(ausnahme: wert), AusnahmenSet.Parse(Yaml));
        Assert.Equal("fehler", Stufe(r, "C_ausnahme"));
        Assert.Equal("fehler", Stufe(r, "C_rot_cloud"));
    }

    [Theory]
    [InlineData("v: 2\nausnahmen: []\n")]
    [InlineData("ausnahmen: []\n")]
    [InlineData("v: 1\nausnahmen: {a: b}\n")]
    [InlineData("v: 1\nausnahmen:\n  - {ausnahme: A-1, projekt: demo, klasse: rot, route: cloud, bis: 31.03.2027}\n")]
    [InlineData("v: 1\nausnahmen:\n  - {ausnahme: A-1, projekt: demo, klasse: gruen, route: cloud, bis: 2027-03-31}\n")]
    [InlineData("v: 1\nausnahmen:\n  - {ausnahme: A-1, projekt: demo, klasse: rot, route: local, bis: 2027-03-31}\n")]
    [InlineData("v: 1\nausnahmen:\n  - {ausnahme: A-1, projekt: demo, klasse: rot, route: cloud}\n")]
    [InlineData("v: 1\nv: 1\n")]
    [InlineData("v: 1\nausnahmen: [\n")]
    [InlineData("")]
    public void UngueltigeDatei_KeineAusnahmen(string yaml)
    {
        var set = AusnahmenSet.Parse(yaml);
        Assert.False(set.Valid);
        Assert.Empty(set.Eintraege);
        var r = Run(Briefing(), set);
        Assert.Equal("fehler", Stufe(r, "C_ausnahme"));
        Assert.Equal("fehler", Stufe(r, "C_rot_cloud"));
        Assert.Contains("ungültig", r.Punkte.First(p => p.Code == "C_ausnahme").Text);
    }

    [Fact]
    public void ZuGrosseDatei_UndMehrAlsZwanzigEintraege_Ungueltig()
    {
        Assert.False(AusnahmenSet.Parse(Yaml + "# " + new string('x', 9000) + "\n").Valid);
        var zeile = (int i) => $"  - {{ausnahme: A-{i}, projekt: demo, klasse: rot, route: cloud, bis: 2027-03-31}}\n";
        Assert.False(AusnahmenSet.Parse("v: 1\nausnahmen:\n" + string.Concat(Enumerable.Range(1, 21).Select(zeile))).Valid);
        Assert.True(AusnahmenSet.Parse("v: 1\nausnahmen:\n" + string.Concat(Enumerable.Range(1, 20).Select(zeile))).Valid);
    }

    [Theory]
    [InlineData(4000)]
    [InlineData(8000)]
    public void TiefVerschachteltesYaml_IstUngueltigOhneAbsturz(int tiefe)
    {
        Assert.False(AusnahmenSet.Parse("v: 1\nausnahmen: " + new string('[', tiefe)).Valid);
        Assert.False(AusnahmenSet.Parse("v: 1\nausnahmen: " + new string('{', tiefe)).Valid);
        Assert.False(AusnahmenSet.Parse("v: 1\nausnahmen:\n" + string.Concat(Enumerable.Repeat("- ", tiefe / 2))).Valid);
        Assert.Null(ProjectRegister.Parse("v: 0\nprojekte: " + new string('[', tiefe)));
        Assert.False(WorkflowSettings.Parse("v: 1\nmodel_annahme: " + new string('[', tiefe), out var valid).ModelAnnahme is null && valid);
        Assert.False(valid);
        var r = PreCheck.Run(new PreCheckInput("---\nbriefing: 1\nid: demo\nx: " + new string('[', tiefe) + "\n---\n", ProjectRegister.Empty, [], _ => false, Now, "x"));
        Assert.Contains(r.Punkte, p => p.Code == "A_kopf" && p.Stufe == "fehler");
    }

    [Theory]
    [InlineData("? - ")]
    [InlineData("- ? ")]
    public void VerschachtelteIndikatoren_1900Ebenen_OhneAbsturz(string einheit)
    {
        var tief = string.Concat(Enumerable.Repeat(einheit, 1900)); // 7,6 KB
        Assert.False(AusnahmenSet.Parse("v: 1\nausnahmen:\n" + tief).Valid);
        var r = PreCheck.Run(new PreCheckInput("---\nbriefing: 1\nid: demo\nx: " + tief + "\n---\n", ProjectRegister.Empty, [], _ => false, Now, "x"));
        Assert.Contains(r.Punkte, p => p.Code == "A_kopf" && p.Stufe == "fehler");
        Assert.Null(ProjectRegister.Parse("v: 0\nprojekte:\n" + tief));
    }

    [Fact]
    public void KommentarUndAnfuehrungszeichen_SenkenDenZaehlerNicht()
    {
        // ']' im Kommentar: früher sank der Zähler, die Datei kam durch den Filter
        var kommentar = string.Concat(Enumerable.Repeat("[ # ]]]]\n", 4000));
        Assert.True(YamlGuard.IsTooDeep("projekte: " + kommentar));
        Assert.Null(ProjectRegister.Parse("v: 0\nprojekte: " + kommentar));
        var text = string.Concat(Enumerable.Repeat("[ \"]]]]\"\n", 4000));
        Assert.True(YamlGuard.IsTooDeep("projekte: " + text));
        Assert.False(YamlGuard.IsTooDeep("a: \"[[[[[[\"\nb: 'x ] y'\nc: don't [x]\n# [[[[\n"));
    }

    [Fact]
    public void Run_FuehrtTiefesYamlAufGrossemStackAus_AusnahmenKommenDurch()
    {
        // Der Frühfilter sieht nur den harmlosen Text; die tiefe Struktur parst erst der Delegate (trägt allein der große Stack).
        var tief = string.Concat(Enumerable.Repeat("? - ", 1900));
        var ex = Record.Exception(() => YamlGuard.Run(" ", () =>
        {
            new YamlDotNet.RepresentationModel.YamlStream().Load(new StringReader(tief));
            return 1;
        }));
        Assert.True(ex is null or YamlDotNet.Core.YamlException, ex?.ToString());
        Assert.Throws<InvalidOperationException>(() => YamlGuard.Run<int>(" ", () => throw new InvalidOperationException("x")));
        Assert.Equal(7, YamlGuard.Run(" ", () => 7));
    }

    [Fact]
    public void Ueber64KB_IstFuerAlleParserUngueltig()
    {
        var gross = "# " + new string('x', 70 * 1024) + "\n";
        Assert.Null(ProjectRegister.Parse("v: 0\n" + gross));
        WorkflowSettings.Parse("v: 1\n" + gross, out var valid);
        Assert.False(valid);
        Assert.False(AusnahmenSet.Parse("v: 1\n" + gross).Valid);
        Assert.NotNull(ProjectRegister.Parse("v: 0\n# " + new string('x', 1000) + "\n"));
    }

    [Fact]
    public void FlachesYamlBleibtErlaubt()
    {
        Assert.False(YamlGuard.IsTooDeep(Yaml));
        Assert.False(YamlGuard.IsTooDeep("a: [[[[1, 2], [3]], {b: [c]}]]\nlist:\n  - - - x\n"));
        Assert.False(YamlGuard.IsTooDeep(new string('[', 64) + new string(']', 64)));
        Assert.True(YamlGuard.IsTooDeep(new string('[', 65)));
        Assert.False(YamlGuard.IsTooDeep("]]]]]\n[a]")); // negative Tiefe zählt nicht ins Minus
    }

    [Fact]
    public void DoppelteId_Ungueltig() =>
        Assert.False(AusnahmenSet.Parse(Yaml + "  - {ausnahme: A-1, projekt: x, klasse: rot, route: cloud, bis: 2027-03-31}\n").Valid);

    [Fact]
    public void LeereListeUndFehlenderSchluessel_SindGueltigUndLeer()
    {
        Assert.True(AusnahmenSet.Parse("v: 1\nausnahmen: []\n").Valid);
        Assert.True(AusnahmenSet.Parse("v: 1\n").Valid);
        Assert.Same(AusnahmenSet.Empty, AusnahmenSet.Parse(null));
    }

    [Fact]
    public void AusnahmePlusSecret_BleibtGesperrt()
    {
        var r = Run(Briefing(extra: "token ghp_geheim"), AusnahmenSet.Parse(Yaml), t => t.Contains("ghp_geheim", StringComparison.Ordinal));
        Assert.Equal("fehler", Stufe(r, "C_secret"));
        Assert.Equal("hinweis", Stufe(r, "C_ausnahme"));
        Assert.Equal("rot", r.Ampel);
    }

    [Fact]
    public void AusnahmePlusIpHostMac_BleibenFehler()
    {
        var r = Run(Briefing(extra: "192.168." + "1.5 nas.local aa:bb:cc:dd:ee:ff"), AusnahmenSet.Parse(Yaml));
        Assert.Equal("fehler", Stufe(r, "C_ip"));
        Assert.Equal("fehler", Stufe(r, "C_host"));
        Assert.Equal("fehler", Stufe(r, "C_mac"));
    }

    [Fact]
    public void GueltigeAusnahme_AendertNurRotCloud()
    {
        var mit = Run(Briefing(), AusnahmenSet.Parse(Yaml));
        var ohne = Run(Briefing(ausnahme: null), AusnahmenSet.Parse(Yaml));
        Assert.Equal("fehler", Stufe(ohne, "C_rot_cloud"));
        Assert.Equal("hinweis", Stufe(mit, "C_rot_cloud"));
        List<(string, string, string)> Rest(PreCheckResult r) =>
            r.Punkte.Where(p => p.Code is not ("C_rot_cloud" or "C_ausnahme")).Select(p => (p.Code, p.Stufe, p.Text)).ToList();
        Assert.Equal(Rest(ohne), Rest(mit));
    }
}
