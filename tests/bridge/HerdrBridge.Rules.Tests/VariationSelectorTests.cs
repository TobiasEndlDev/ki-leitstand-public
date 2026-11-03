namespace HerdrBridge.Rules.Tests;

/// <summary>workflow-v1 §4.2 C_unsichtbar: ein einzelner Variationsselektor direkt nach einem Nicht-ASCII-Zeichen ist erlaubt.</summary>
public sealed class VariationSelectorTests
{
    private static bool Fehler(string text)
    {
        var briefing = "---\nbriefing: 1\nid: demo\n---\n\n## 1. Ziel\n" + text + "\n";
        var r = PreCheck.Run(new PreCheckInput(briefing, ProjectRegister.Empty, [], _ => false, DateTimeOffset.UnixEpoch, "x"));
        return r.Punkte.Any(p => p.Code == "C_unsichtbar" && p.Stufe == "fehler");
    }

    [Theory]
    [InlineData("Achtung ⚠️ hier")] // Warnzeichen mit Emoji-Selektor
    [InlineData("Herz ❤️ und ⚠️")]
    [InlineData("⚠︎")] // Textdarstellung
    public void Einzelner_Selektor_nach_Nicht_ASCII_ist_erlaubt(string text) => Assert.False(Fehler(text));

    [Theory]
    [InlineData("A️")] // nach ASCII
    [InlineData("1️⃣x️")] // zweiter Selektor nach ASCII
    [InlineData("⚠️️")] // zwei Selektoren
    [InlineData("⚠️︀️")]
    [InlineData("️")] // am Zeilenanfang
    [InlineData("⚠\U000E0100\U000E0101\U000E0102")] // Folge aus dem Ergänzungsblock
    [InlineData("⚠️\U000E0100")] // gemischte Folge
    [InlineData("A\U000E0100")]
    [InlineData("ä\U000E0100")] // N-11: nur FE0E/FE0F, sonst verdeckter Kanal
    [InlineData("ä︁")]
    [InlineData("⚠\U000E0100")]
    [InlineData("⚠​")] // andere unsichtbare Zeichen bleiben Fehler
    public void Folgen_oder_Selektor_nach_ASCII_bleiben_Fehler(string text) => Assert.True(Fehler(text));

    [Fact]
    public void Bereinigung_laesst_den_erlaubten_Selektor_stehen_und_entfernt_den_Rest()
    {
        Assert.Equal("Achtung ⚠️ ok", SessionDone.Clean("Achtung ⚠️ ok"));
        Assert.Equal("Ax", SessionDone.Clean("A️x"));
        Assert.Equal("⚠ x", SessionDone.Clean("⚠️️ x"));
    }
}
