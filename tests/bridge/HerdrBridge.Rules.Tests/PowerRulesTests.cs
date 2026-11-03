using System.Text;
using HerdrBridge.Rules;

namespace HerdrBridge.Rules.Tests;

public class PowerRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 3, 10, 0, 0, TimeSpan.Zero);

    private static PowerRuleResult Check(string json) => PowerRules.Validate(Encoding.UTF8.GetBytes(json), Now);

    private static string Rule(string v = "1", string policy = "\"schlafen_erlaubt\"", string idle = "30", string gruende = "[\"leerlauf\"]",
        string ts = "\"2026-11-03T10:00:00Z\"", string extra = "") =>
        $"{{\"v\":{v},\"policy\":{policy},\"idle_min\":{idle},\"gruende\":{gruende},\"ts\":{ts}{extra}}}";

    [Fact]
    public void ValidRule_IsAccepted()
    {
        var r = Check(Rule());
        Assert.True(r.Ok);
        Assert.Equal(30, r.Rule!.IdleMin);
        Assert.True(r.Rule.SleepAllowed);
        Assert.True(Check(Rule(policy: "\"wach_halten\"", idle: "10", gruende: "[\"ki_immer\",\"ki_zeitplan\",\"pc_immer\",\"pc_zeitplan\"]")).Ok);
        Assert.True(Check(Rule(policy: "\"wach_halten\"", gruende: "[\"unlesbar\"]")).Ok); // v1.1
        Assert.True(Check(Rule(idle: "240", ts: "\"2026-11-03T10:04:59Z\"")).Ok);
    }

    [Theory]
    [InlineData("v", "2", "bad_version")]
    [InlineData("v", "\"1\"", "bad_version")]
    [InlineData("policy", "\"schlafen\"", "bad_policy")]
    [InlineData("policy", "1", "bad_policy")]
    [InlineData("idle", "9", "bad_idle_min")]
    [InlineData("idle", "241", "bad_idle_min")]
    [InlineData("idle", "30.5", "bad_idle_min")]
    [InlineData("idle", "\"30\"", "bad_idle_min")]
    [InlineData("gruende", "[\"leerlauf\",\"leerlauf\"]", "duplicate_grund")]
    [InlineData("gruende", "[\"sonstiges\"]", "unknown_grund")]
    [InlineData("gruende", "[]", "bad_gruende_count")]
    [InlineData("gruende", "[\"unlesbar\"]", "unlesbar_needs_wach_halten")]
    [InlineData("gruende", "[\"ki_immer\",\"ki_zeitplan\",\"pc_immer\",\"pc_zeitplan\",\"leerlauf\"]", "bad_gruende_count")]
    [InlineData("ts", "\"2026-11-03T10:05:01Z\"", "bad_ts")]
    [InlineData("ts", "\"2026-11-03T10:00:00+01:00\"", "bad_ts")]
    [InlineData("ts", "5", "bad_ts")]
    public void InvalidField_IsRejectedWithCode(string field, string value, string code)
    {
        var json = field switch
        {
            "v" => Rule(v: value),
            "policy" => Rule(policy: value),
            "idle" => Rule(idle: value),
            "gruende" => Rule(gruende: value),
            _ => Rule(ts: value),
        };
        var r = Check(json);
        Assert.False(r.Ok);
        Assert.Equal(code, r.Code);
    }

    [Fact]
    public void ExtraField_BrokenJson_AndOversize_AreRejected()
    {
        Assert.Equal("extra_field", Check(Rule(extra: ",\"x\":1")).Code);
        Assert.Equal("bad_json", Check("{\"v\":1,").Code);
        Assert.Equal("bad_json", Check(Rule(extra: ",\"v\":1")).Code); // doppeltes Feld
        Assert.Equal("not_object", Check("[1]").Code);
        Assert.Equal("too_large", Check(Rule(extra: ",\"x\":\"" + new string('a', 600) + "\"")).Code);
    }

    [Fact]
    public void Size_IsMeasuredInBytes()
    {
        // 300 Umlaute = 600 Byte, aber nur 300 Zeichen
        Assert.Equal("too_large", Check(Rule(extra: ",\"x\":\"" + new string('ä', 300) + "\"")).Code);
    }
}

public class PowerHoldTests
{
    private static PowerHoldResult Check(string minutes, string extra = "") => PowerHold.Validate(Encoding.UTF8.GetBytes(
        "{\"v\":1,\"action\":\"power_hold\",\"request_id\":\"req-12345678\",\"ts\":\"2026-11-03T10:00:00Z\",\"minutes\":" + minutes + extra + "}"));

    [Theory]
    [InlineData("0", 0)]
    [InlineData("30", 30)]
    [InlineData("60", 60)]
    [InlineData("120", 120)]
    public void ValidMinutes_AreAccepted(string minutes, int expected) => Assert.Equal(expected, Check(minutes).Minutes);

    [Theory]
    [InlineData("45")]
    [InlineData("-1")]
    [InlineData("\"60\"")]
    [InlineData("60.5")]
    [InlineData("null")]
    public void InvalidMinutes_AreRejected(string minutes)
    {
        var r = Check(minutes);
        Assert.False(r.Ok);
        Assert.Equal("bad_minutes", r.Code);
        Assert.Equal("req-12345678", r.RequestId);
    }

    [Fact]
    public void ExtraField_BrokenJson_AndWrongVersionOrAction_AreRejected()
    {
        Assert.Equal("extra_field", Check("60", ",\"x\":1").Code);
        Assert.Equal("bad_json", PowerHold.Validate("{"u8).Code);
        Assert.Equal("bad_version", PowerHold.Validate("{\"v\":2,\"action\":\"power_hold\",\"request_id\":\"req-12345678\",\"ts\":\"x\",\"minutes\":0}"u8).Code);
        Assert.Equal("bad_action", PowerHold.Validate("{\"v\":1,\"action\":\"local_ai_mode\",\"request_id\":\"req-12345678\",\"ts\":\"x\",\"minutes\":0}"u8).Code);
        Assert.Equal("bad_request_id", PowerHold.Validate("{\"v\":1,\"action\":\"power_hold\",\"request_id\":\"kurz\",\"ts\":\"x\",\"minutes\":0}"u8).Code);
    }
}
