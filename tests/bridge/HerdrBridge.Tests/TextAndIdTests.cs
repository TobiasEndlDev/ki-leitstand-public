using HerdrBridge.Core;

namespace HerdrBridge.Tests;

public class IdNormalizerTests
{
    [Theory]
    [InlineData("Haushaltsbuch", "haushaltsbuch")]
    [InlineData("ki-leitstand-bau", "ki-leitstand-bau")]
    [InlineData("Größe Test", "groesse-test")]
    [InlineData("ÄÖÜ äöü ß", "aeoeue-aeoeue-ss")]
    [InlineData("  --Foo__Bar!!  ", "foo-bar")]
    [InlineData("a///b", "a-b")]
    [InlineData("Café", "caf")]
    [InlineData("", "unbenannt")]
    [InlineData(null, "unbenannt")]
    [InlineData("!!!", "unbenannt")]
    [InlineData("日本語", "unbenannt")]
    public void Normalize_FollowsContract(string? input, string expected)
    {
        Assert.Equal(expected, IdNormalizer.Normalize(input));
    }

    [Fact]
    public void Normalize_LimitsTo32Chars_WithoutTrailingDash()
    {
        var result = IdNormalizer.Normalize(new string('a', 31) + " bcdef");
        Assert.True(result.Length <= 32);
        Assert.Equal(new string('a', 31), result);

        Assert.Equal(new string('x', 32), IdNormalizer.Normalize(new string('x', 50)));
    }
}

public class ForeignTextTests
{
    [Fact]
    public void Clean_RemovesAnsiSequences()
    {
        Assert.Equal("rot normal", ForeignText.Clean("\u001b[31mrot\u001b[0m normal", 120));
        Assert.Equal("Titel", ForeignText.Clean("\u001b]0;Fenster\u0007Titel", 120));
        Assert.Equal("Titel", ForeignText.Clean("\u001b]8;;http://x\u001b\\Titel", 120));
        Assert.Equal("ab", ForeignText.Clean("a\u009b2Jb", 120));
    }

    [Fact]
    public void Clean_RemovesControlAndFormatCharacters()
    {
        Assert.Equal("a b c", ForeignText.Clean("a\tb\nc", 120));
        Assert.Equal("abc", ForeignText.Clean("a\u0000b\u0007c", 120));
        Assert.Equal("evil", ForeignText.Clean((char)0x202E + "evil" + (char)0x200B, 120)); // Bidi-Override, Zero-Width
        Assert.Equal("x", ForeignText.Clean((char)0x85 + "x" + (char)0x2028, 120));
    }

    [Fact]
    public void Clean_EmptyAfterCleaning_IsNull()
    {
        Assert.Null(ForeignText.Clean(null, 10));
        Assert.Null(ForeignText.Clean("", 10));
        Assert.Null(ForeignText.Clean("\u001b[0m\u0007  ", 10));
    }

    [Fact]
    public void Clean_TruncatesToMaxLength()
    {
        var result = ForeignText.Clean(new string('x', 500), 120);
        Assert.Equal(120, result!.Length);
    }

    [Fact]
    public void Clean_DoesNotSplitSurrogatePairs()
    {
        var text = new string('a', 119) + "😀";
        var result = ForeignText.Clean(text, 120)!;
        Assert.Equal(new string('a', 119), result);
        Assert.False(char.IsHighSurrogate(result[^1]));
    }

    [Fact]
    public void Clean_KeepsUmlautsAndCollapsesSpaces()
    {
        Assert.Equal("Größe   Test".Replace("   ", " "), ForeignText.Clean("Größe   Test", 120));
    }

    [Fact]
    public void Clean_TextIsNeverInterpreted()
    {
        // Vorlagen-/JSON-Syntax bleibt reiner Text (die JSON-Serialisierung escaped ihn).
        Assert.Equal("{{ states('x') }} \"quote\"", ForeignText.Clean("{{ states('x') }} \"quote\"", 120));
    }
}
