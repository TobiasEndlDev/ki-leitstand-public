using HerdrBridge.Strata;
using static HerdrBridge.Tests.TestData;

namespace HerdrBridge.Tests;

internal sealed class FakeStrataProbe : IStrataProbe
{
    public HttpProbeResult Health { get; set; } = HttpProbeResult.Unreachable;
    public HttpProbeResult Metrics { get; set; } = HttpProbeResult.Unreachable;
    public CommandProbeResult Status { get; set; } = Launch("[]");
    public int MetricsCalls { get; private set; }
    public string? LastKey { get; private set; }
    public Exception? ThrowOnHealth { get; set; }

    public static CommandProbeResult Launch(string runningJson, int exit = 0) =>
        new(ProbeOutcome.Ok, exit, "{\"schema_version\":1,\"ok\":true,\"running\":" + runningJson + "}\nsummary line: ready at http://<x>\n");

    public static HttpProbeResult Http(int code, string body) => new(ProbeOutcome.Ok, code, body);

    public Task<HttpProbeResult> GetHealthAsync(CancellationToken ct) =>
        ThrowOnHealth is { } ex ? Task.FromException<HttpProbeResult>(ex) : Task.FromResult(Health);

    public Task<HttpProbeResult> GetMetricsAsync(string apiKey, CancellationToken ct)
    {
        MetricsCalls++;
        LastKey = apiKey;
        return Task.FromResult(Metrics);
    }

    public Task<CommandProbeResult> GetLaunchStatusAsync(CancellationToken ct) => Task.FromResult(Status);
}

public class StrataEvaluatorTests
{
    private const string Key = "test-key-not-real-0123456789";
    private const string HealthLoaded = """{"status":"ok","loaded":true,"model":"qwen3.8-flash-next-iq2_xs","max_context":65536,"api_key":true}""";
    private const string Ready = """[{"name":"iq2_xs-64k","state":"ready"}]""";

    private static Task<LocalAiState> Eval(FakeStrataProbe p, string? key = Key) =>
        StrataEvaluator.EvaluateAsync(p, key, T0, CancellationToken.None);

    private static FakeStrataProbe Serving(string metricsBody, int metricsCode = 200) => new()
    {
        Health = FakeStrataProbe.Http(200, HealthLoaded),
        Status = FakeStrataProbe.Launch(Ready),
        Metrics = FakeStrataProbe.Http(metricsCode, metricsBody),
    };

    [Fact]
    public async Task HealthUnreachable_NothingRunning_IsOff()
    {
        var s = await Eval(new FakeStrataProbe());
        Assert.Equal(LocalAiStatus.Off, s.Status);
        Assert.Null(s.Detail);
        Assert.Null(s.Model);
        Assert.Equal(T0, s.LastCheck);
    }

    [Fact]
    public async Task Off_IsDetectableWithoutKey()
    {
        var p = new FakeStrataProbe();
        var s = await Eval(p, key: null);
        Assert.Equal(LocalAiStatus.Off, s.Status);
        Assert.Equal(0, p.MetricsCalls);
    }

    [Fact]
    public async Task RunningNotReady_IsLoading()
    {
        var s = await Eval(new FakeStrataProbe { Status = FakeStrataProbe.Launch("""[{"name":"x","state":"loading"}]""") });
        Assert.Equal(LocalAiStatus.Loading, s.Status);
    }

    [Fact]
    public async Task HealthNotLoaded_LaunchReady_IsResting()
    {
        var p = new FakeStrataProbe
        {
            Health = FakeStrataProbe.Http(200, """{"status":"ok","loaded":false,"max_context":65536}"""),
            Status = FakeStrataProbe.Launch(Ready),
        };
        var s = await Eval(p);
        Assert.Equal(LocalAiStatus.Resting, s.Status); // mqtt-v1 §14.2
        Assert.Equal(65536, s.MaxContext);
        Assert.Null(s.Queued);
    }

    [Fact]
    public async Task IdleAndQueueEmpty_IsReady()
    {
        var p = Serving("""{"live":{"state":"idle","queued":0},"engine":{"model":"m"}}""");
        var s = await Eval(p);
        Assert.Equal(LocalAiStatus.Ready, s.Status);
        Assert.Equal("qwen3.8-flash-next-iq2_xs", s.Model);
        Assert.Equal(65536, s.MaxContext);
        Assert.Equal(0, s.Queued);
        Assert.Null(s.Detail);
        Assert.Equal(Key, p.LastKey);
    }

    [Theory]
    [InlineData("""{"live":{"state":"generating","queued":0}}""", 0L)]
    [InlineData("""{"live":{"state":"reading","queued":0}}""", 0L)]
    [InlineData("""{"live":{"state":"idle","queued":2}}""", 2L)]
    [InlineData("""{"live":{"state":"brand-new-state","queued":0}}""", 0L)]
    public async Task NotIdleOrQueued_IsBusy(string metrics, long queued)
    {
        var s = await Eval(Serving(metrics));
        Assert.Equal(LocalAiStatus.Busy, s.Status);
        Assert.Equal(queued, s.Queued);
    }

    [Fact]
    public async Task NotIdle_WithoutQueue_IsBusy_QueueNull()
    {
        var s = await Eval(Serving("""{"live":{"state":"generating"}}"""));
        Assert.Equal(LocalAiStatus.Busy, s.Status);
        Assert.Null(s.Queued);
    }

    [Fact]
    public async Task Metrics401_IsUnknown()
    {
        var s = await Eval(Serving("""{"error":"unauthorized"}""", 401));
        Assert.Equal(LocalAiStatus.Unknown, s.Status);
        Assert.Equal("http_401", s.Detail);
        Assert.Null(s.Queued);
    }

    [Fact]
    public async Task MetricsTimeout_IsUnknown()
    {
        var p = Serving("{}");
        p.Metrics = HttpProbeResult.TimedOut;
        var s = await Eval(p);
        Assert.Equal(LocalAiStatus.Unknown, s.Status);
        Assert.Equal("timeout", s.Detail);
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("""{"live":"nope"}""")]
    [InlineData("""{"live":{"queued":0}}""")]
    [InlineData("""{"live":{"state":"idle"}}""")]
    [InlineData("[]")]
    public async Task BrokenOrIncompleteMetrics_IsUnknown_NeverReady(string body)
    {
        var s = await Eval(Serving(body));
        Assert.Equal(LocalAiStatus.Unknown, s.Status);
        Assert.Equal("bad_json", s.Detail);
        Assert.Null(s.Queued);
    }

    [Fact]
    public async Task NoKey_WhileServing_IsUnknownNoKey()
    {
        var p = Serving("{}");
        var s = await Eval(p, key: null);
        Assert.Equal(LocalAiStatus.Unknown, s.Status);
        Assert.Equal("no_key", s.Detail);
        Assert.Equal(0, p.MetricsCalls);
        Assert.Equal("qwen3.8-flash-next-iq2_xs", s.Model);
    }

    [Fact]
    public async Task HealthTimeout_IsUnknown()
    {
        var s = await Eval(new FakeStrataProbe { Health = HttpProbeResult.TimedOut });
        Assert.Equal(LocalAiStatus.Unknown, s.Status);
        Assert.Equal("health_timeout", s.Detail);
    }

    [Fact]
    public async Task HealthBrokenJson_IsUnknown()
    {
        var s = await Eval(new FakeStrataProbe { Health = FakeStrataProbe.Http(200, "<html>"), Status = FakeStrataProbe.Launch(Ready) });
        Assert.Equal(LocalAiStatus.Unknown, s.Status);
        Assert.Equal("health_bad_json", s.Detail);
    }

    [Fact]
    public async Task HealthHttpError_IsUnknown()
    {
        var s = await Eval(new FakeStrataProbe { Health = FakeStrataProbe.Http(500, "{}"), Status = FakeStrataProbe.Launch(Ready) });
        Assert.Equal("health_http_500", s.Detail);
    }

    [Theory]
    [InlineData(ProbeOutcome.Timeout, 0, null, "status_timeout")]
    [InlineData(ProbeOutcome.Failed, null, null, "status_failed")]
    [InlineData(ProbeOutcome.Ok, 1, "{}", "status_exit_code")]
    [InlineData(ProbeOutcome.Ok, 0, "garbage", "status_bad_json")]
    [InlineData(ProbeOutcome.Ok, 0, """{"schema_version":2,"ok":true,"running":[]}""", "status_bad_json")]
    [InlineData(ProbeOutcome.Ok, 0, """{"schema_version":1,"ok":false,"running":[]}""", "status_bad_json")]
    [InlineData(ProbeOutcome.Ok, 0, """{"schema_version":1,"ok":true,"running":[{"name":"x"}]}""", "status_bad_json")]
    public async Task LaunchStatusProblems_AreUnknown(ProbeOutcome outcome, int? exit, string? stdout, string detail)
    {
        var p = new FakeStrataProbe { Status = new CommandProbeResult(outcome, exit, stdout) };
        var s = await Eval(p);
        Assert.Equal(LocalAiStatus.Unknown, s.Status);
        Assert.Equal(detail, s.Detail);

        // auch wenn /health antwortet
        p.Health = FakeStrataProbe.Http(200, HealthLoaded);
        s = await Eval(p);
        Assert.Equal(LocalAiStatus.Unknown, s.Status);
        Assert.Equal(detail, s.Detail);
    }

    [Fact]
    public async Task HealthUnreachable_ButRunningReady_IsUnknown()
    {
        var s = await Eval(new FakeStrataProbe { Status = FakeStrataProbe.Launch(Ready) });
        Assert.Equal(LocalAiStatus.Unknown, s.Status);
        Assert.Equal("health_unreachable", s.Detail);
    }

    [Fact]
    public async Task HealthUp_ButNothingLaunched_IsUnknown()
    {
        var s = await Eval(new FakeStrataProbe { Health = FakeStrataProbe.Http(200, HealthLoaded), Status = FakeStrataProbe.Launch("[]") });
        Assert.Equal(LocalAiStatus.Unknown, s.Status);
        Assert.Equal("not_launched", s.Detail);
    }

    [Fact]
    public void LaunchStatus_ParsesFirstJsonLineOnly()
    {
        var states = StrataEvaluator.ParseLaunchStatus(FakeStrataProbe.Launch(Ready), out var error);
        Assert.Null(error);
        Assert.Equal(["ready"], states);
    }
}
