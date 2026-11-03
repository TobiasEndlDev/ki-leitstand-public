using System.Text;
using System.Text.Json;

namespace HerdrBridge.Rules.Tests;

/// <summary>workflow-v1 §6: Prüfung von session-done.json, Bereinigung, wirksame Ampel.</summary>
public sealed class SessionDoneTests
{
    private static Dictionary<string, object?> Valid() => new()
    {
        ["v"] = 1, ["ereignis"] = "briefing_neu", ["id"] = "demo", ["ergebnis"] = "fertig", ["ampel"] = "gelb",
        ["push_text"] = "Demo · gelb", ["befunde"] = new[] { "Port kollidiert" }, ["plan"] = true, ["ts"] = "2026-11-03T12:10:00Z",
    };

    private static SessionDoneResult Check(Dictionary<string, object?> doc, string id = "demo") =>
        SessionDone.Validate(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(doc)), id);

    private static SessionDoneResult Mutate(string key, object? value)
    {
        var doc = Valid();
        if (value is null)
        {
            doc.Remove(key);
        }
        else
        {
            doc[key] = value;
        }

        return Check(doc);
    }

    [Fact]
    public void Gueltig()
    {
        var r = Check(Valid());
        Assert.True(r.Valid);
        Assert.Equal("fertig", r.Data!.Ergebnis);
        Assert.Equal("gelb", r.Data.Ampel);
        Assert.Single(r.Data.Befunde);
        Assert.True(r.Data.Plan);
    }

    [Theory]
    [InlineData("v", 2, "v")]
    [InlineData("ereignis", "anders", "ereignis")]
    [InlineData("id", "anderes", "id")]
    [InlineData("ergebnis", "zeitlimit", "ergebnis")]
    [InlineData("ampel", "blau", "ampel")]
    [InlineData("plan", "ja", "plan")]
    [InlineData("ts", "2026-11-03T12:10:00", "ts")] // ohne Zeitzone
    [InlineData("ts", "gestern", "ts")]
    [InlineData("push_text", "", "push_text")]
    [InlineData("push_text", "zwei\nZeilen", "push_text")]
    [InlineData("befunde", "kein Array", "befunde")]
    public void FalscherWert_WirdAbgelehnt(string key, object value, string code) => Assert.Equal(code, Mutate(key, value).Code);

    [Fact]
    public void PushText_Grenzen()
    {
        Assert.True(Mutate("push_text", new string('x', 300)).Valid);
        Assert.Equal("push_text", Mutate("push_text", new string('x', 301)).Code);
    }

    [Fact]
    public void Befunde_Grenzen()
    {
        Assert.True(Mutate("befunde", Array.Empty<string>()).Valid);
        Assert.True(Mutate("befunde", Enumerable.Repeat("a", 5).ToArray()).Valid);
        Assert.Equal("befunde", Mutate("befunde", Enumerable.Repeat("a", 6).ToArray()).Code);
        Assert.Equal("befund", Mutate("befunde", new[] { "" }).Code);
        Assert.Equal("befund", Mutate("befunde", new[] { new string('x', 121) }).Code);
        Assert.Equal("befund", Mutate("befunde", new[] { "a\nb" }).Code);
        Assert.Equal("befund", Mutate("befunde", new object[] { 5 }).Code);
    }

    [Theory]
    [InlineData("v")]
    [InlineData("ereignis")]
    [InlineData("id")]
    [InlineData("ergebnis")]
    [InlineData("ampel")]
    [InlineData("push_text")]
    [InlineData("befunde")]
    [InlineData("plan")]
    [InlineData("ts")]
    public void FehlendesFeld_WirdAbgelehnt(string key) => Assert.Equal("feld_fehlt", Mutate(key, null).Code);

    [Fact]
    public void ZusatzfeldUndFormfehler()
    {
        var extra = Valid();
        extra["zusatz"] = "x";
        Assert.Equal("zusatzfeld", Check(extra).Code);
        Assert.Equal("kein_json", SessionDone.Validate("{nicht json"u8, "demo").Code);
        Assert.Equal("kein_objekt", SessionDone.Validate("[1]"u8, "demo").Code);
        Assert.Equal("kein_json", SessionDone.Validate("{\"v\":1,\"v\":1}"u8, "demo").Code); // doppelter Schlüssel
        var big = Valid();
        big["push_text"] = new string('x', 300);
        big["befunde"] = Enumerable.Repeat(new string('y', 120), 5).ToArray();
        Assert.Equal("zu_gross", SessionDone.Validate(new byte[SessionDone.MaxBytes + 1], "demo").Code);
        Assert.True(Check(big).Valid); // knapp unter 4 KB
    }

    [Fact]
    public void Bereinigung_EntferntSteuerzeichenUnsichtbaresUndLinks()
    {
        var doc = Valid();
        doc["push_text"] = "Demo\u0007 ​gelb http://boese.example/x https://a.b ende";
        doc["befunde"] = new[] { "Siehe ftp://x.y/z und ‮umgekehrt" };
        var data = Check(doc).Data!;
        Assert.Equal("Demo gelb ende", data.PushText);
        Assert.Equal("Siehe und umgekehrt", data.Befunde[0]);
        Assert.DoesNotContain("://", data.PushText);
        Assert.Equal("a b", SessionDone.Clean("a\u0001 ⁠b"));
    }

    [Fact]
    public void LeerNachBereinigung_IstUngueltig()
    {
        var doc = Valid();
        doc["push_text"] = "https://boese.example/x";
        Assert.Equal("leer_nach_bereinigung", Check(doc).Code);
        doc = Valid();
        doc["befunde"] = new[] { "​​" };
        Assert.Equal("leer_nach_bereinigung", Check(doc).Code);
    }

    [Theory]
    [InlineData("gruen", "gruen", "gruen")]
    [InlineData("gruen", "gelb", "gelb")]
    [InlineData("gelb", "gruen", "gelb")]
    [InlineData("gelb", "rot", "rot")]
    [InlineData("rot", "gruen", "rot")]
    public void WirksameAmpel_IstDieSchlechtere(string vor, string sitzung, string erwartet) =>
        Assert.Equal(erwartet, SessionDone.EffectiveAmpel(vor, sitzung));

    [Theory]
    [InlineData("gruen", "fertig", true, true)]
    [InlineData("gelb", "fertig", true, true)]
    [InlineData("rot", "fertig", true, false)]
    [InlineData("gruen", "abgebrochen", true, false)]
    [InlineData("gruen", "fertig", false, false)]
    [InlineData("gruen", null, true, false)]
    public void AnnehmenErlaubt(string ampel, string? ergebnis, bool valid, bool erwartet) =>
        Assert.Equal(erwartet, SessionDone.AnnehmenErlaubt(ampel, ergebnis, valid));
}
