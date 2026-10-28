using HerdrBridge.Agents;
using HerdrBridge.Herdr;
using static HerdrBridge.Tests.TestData;

namespace HerdrBridge.Tests;

public class AgentIdTests
{
    [Fact]
    public void Stage1_PaneLabel_IsStable()
    {
        var tracker = new AgentTracker();
        tracker.ApplySnapshot(new SnapshotBuilder().Workspace("w1", "KI Leitstand Bau").Tab("w1:t1", "w1", 1)
            .Pane("w1:p1", "claude", "working", label: "Bridge Dev", name: "other").Build(), T0);

        var a = Assert.Single(tracker.BuildAllViews());
        Assert.Equal("ki-leitstand-bau/bridge-dev", a.Id);
        Assert.True(a.IdStable);
        Assert.Equal("KI Leitstand Bau", a.Workspace);
        Assert.Equal("Bridge Dev", a.Label);
    }

    [Fact]
    public void Stage2_AgentName_IsStable()
    {
        var tracker = new AgentTracker();
        tracker.ApplySnapshot(new SnapshotBuilder().Workspace("w1", "Haushaltsbuch").Tab("w1:t1", "w1", 1)
            .Pane("w1:p1", "codex", "idle", name: "reviewer").Build(), T0);

        var a = Assert.Single(tracker.BuildAllViews());
        Assert.Equal("haushaltsbuch/reviewer", a.Id);
        Assert.True(a.IdStable);
        Assert.Equal("reviewer", a.Label);
    }

    [Fact]
    public void Stage3_Fallback_AgentKindAndTabNumber_IsNotStable()
    {
        var tracker = new AgentTracker();
        tracker.ApplySnapshot(new SnapshotBuilder().Workspace("w1", "Größe Test").Tab("w1:t7", "w1", 2)
            .PaneInTab("w1:p1", "w1:t7", "claude", "idle").Build(), T0);

        var a = Assert.Single(tracker.BuildAllViews());
        Assert.Equal("groesse-test/claude-t2", a.Id);
        Assert.False(a.IdStable);
        Assert.Equal("claude-t2", a.Label);
    }

    [Fact]
    public void BlankLabel_FallsThroughToNextStage()
    {
        var tracker = new AgentTracker();
        tracker.ApplySnapshot(new SnapshotBuilder().Workspace("w1", "ws").Tab("w1:t1", "w1", 1)
            .Pane("w1:p1", "claude", "idle", label: "   ", name: "nm").Build(), T0);

        Assert.Equal("ws/nm", Assert.Single(tracker.BuildAllViews()).Id);
    }

    [Fact]
    public void Collision_AppendsSuffix_OrderedByTabThenPane_AndMarksUnstable()
    {
        var tracker = new AgentTracker();
        tracker.ApplySnapshot(new SnapshotBuilder().Workspace("w1", "ws")
            .Tab("w1:t1", "w1", 1).Tab("w1:t2", "w1", 2)
            .PaneInTab("w1:p9", "w1:t2", "claude", "idle", label: "dev")
            .PaneInTab("w1:p5", "w1:t1", "claude", "idle", label: "Dev")
            .PaneInTab("w1:p2", "w1:t1", "claude", "idle", label: "DEV")
            .Build(), T0);

        var byPane = tracker.BuildAllViews().ToDictionary(v => v.PaneId);
        Assert.Equal("ws/dev", byPane["w1:p2"].Id);
        Assert.True(byPane["w1:p2"].IdStable);
        Assert.Equal("ws/dev~2", byPane["w1:p5"].Id);
        Assert.False(byPane["w1:p5"].IdStable);
        Assert.Equal("ws/dev~3", byPane["w1:p9"].Id);
        Assert.False(byPane["w1:p9"].IdStable);
    }

    [Fact]
    public void Fallback_TwoAgentsInSameTab_Collide()
    {
        var tracker = new AgentTracker();
        tracker.ApplySnapshot(new SnapshotBuilder().Workspace("w4", "ki-leitstand-bau").Tab("w4:t1", "w4", 1)
            .Pane("w4:p1", "claude", "idle").Pane("w4:p2", "claude", "working").Build(), T0);

        var ids = tracker.BuildAllViews().ToDictionary(v => v.PaneId, v => v.Id);
        Assert.Equal("ki-leitstand-bau/claude-t1", ids["w4:p1"]);
        Assert.Equal("ki-leitstand-bau/claude-t1~2", ids["w4:p2"]);
    }

    [Fact]
    public void PanesWithoutAgent_AreNotListed()
    {
        var tracker = new AgentTracker();
        tracker.ApplySnapshot(new SnapshotBuilder().Workspace("w1", "Haushaltsbuch").Tab("w1:t1", "w1", 1)
            .Pane("w1:p1", null, "unknown").Pane("w1:p2", "claude", "idle").Build(), T0);

        Assert.Single(tracker.BuildAllViews());
        Assert.Equal(2, tracker.PaneIds.Count);
    }

    [Fact]
    public void FixtureSnapshot_ProducesExpectedIds()
    {
        var tracker = new AgentTracker();
        tracker.ApplySnapshot(LoadFixtureSnapshot(), T0);
        var ids = tracker.BuildAllViews().Select(v => (v.Id, v.IdStable)).OrderBy(x => x.Id).ToList();
        Assert.Equal(
            [("leitstand-bau/helper", true), ("leitstand-bau/lead", true), ("leitstand-bau/worker", true)],
            ids);
    }
}

public class AgentStateTests
{
    [Theory]
    [InlineData("idle", AgentState.Idle)]
    [InlineData("working", AgentState.Working)]
    [InlineData("blocked", AgentState.Blocked)]
    [InlineData("done", AgentState.Done)]
    [InlineData("unknown", AgentState.Unknown)]
    [InlineData("sleeping", AgentState.Unknown)]
    [InlineData("WORKING", AgentState.Unknown)]
    [InlineData(null, AgentState.Unknown)]
    public void UnknownHerdrStates_MapToUnknown(string? raw, AgentState expected)
    {
        Assert.Equal(expected, AgentStates.Parse(raw));
    }

    [Fact]
    public void Sorting_ByStatusThenSince()
    {
        var tracker = new AgentTracker();
        tracker.ApplySnapshot(new SnapshotBuilder().Workspace("w1", "ws").Tab("w1:t1", "w1", 1)
            .Pane("w1:p1", "claude", "idle", label: "i")
            .Pane("w1:p2", "claude", "working", label: "w")
            .Pane("w1:p3", "claude", "blocked", label: "b1")
            .Pane("w1:p4", "claude", "done", label: "d")
            .Pane("w1:p5", "claude", "weird", label: "u")
            .Pane("w1:p6", "claude", "working", label: "b2")
            .Build(), T0);

        // b2 wechselt später nach blocked → since später als b1
        tracker.ApplyStatusEvent(new PaneAgentStatusChangedEvent { PaneId = "w1:p6", WorkspaceId = "w1", AgentStatus = "blocked" }, T0.AddMinutes(5));

        var order = tracker.BuildAllViews().Select(v => v.Label).ToList();
        Assert.Equal(["b1", "b2", "d", "w", "u", "i"], order);
    }

    [Fact]
    public void Seen_IsFalseOnlyForDone()
    {
        var tracker = new AgentTracker();
        tracker.ApplySnapshot(new SnapshotBuilder().Workspace("w1", "ws").Tab("w1:t1", "w1", 1)
            .Pane("w1:p1", "claude", "done", label: "d").Pane("w1:p2", "claude", "idle", label: "i").Build(), T0);

        var views = tracker.BuildAllViews().ToDictionary(v => v.Label);
        Assert.False(views["d"].Seen);
        Assert.True(views["i"].Seen);
    }

    [Fact]
    public void Title_IsCleanedAndTruncated()
    {
        var tracker = new AgentTracker();
        tracker.ApplySnapshot(new SnapshotBuilder().Workspace("w1", "ws").Tab("w1:t1", "w1", 1)
            .Pane("w1:p1", "claude", "idle", label: "x", title: "\u001b[1m" + new string('t', 300) + "\u0007").Build(), T0);

        var title = Assert.Single(tracker.BuildAllViews()).Title!;
        Assert.Equal(120, title.Length);
        Assert.DoesNotContain('\u001b', title);
    }
}

public class SinceAndTransitionTests
{
    private static SessionSnapshot Snap(string status) =>
        new SnapshotBuilder().Workspace("w1", "ws").Tab("w1:t1", "w1", 1).Pane("w1:p1", "claude", status, label: "a").Build();

    private static PaneAgentStatusChangedEvent Ev(string status) =>
        new() { PaneId = "w1:p1", WorkspaceId = "w1", Agent = "claude", AgentStatus = status };

    [Fact]
    public void AfterResync_SinceIsResyncTime_NotExact()
    {
        var tracker = new AgentTracker();
        tracker.ApplySnapshot(Snap("working"), T0);
        var a = Assert.Single(tracker.BuildAllViews());
        Assert.Equal(T0, a.Since);
        Assert.False(a.SinceExact);
    }

    [Fact]
    public void AfterEvent_SinceIsEventTime_Exact()
    {
        var tracker = new AgentTracker();
        tracker.ApplySnapshot(Snap("working"), T0);
        var t = tracker.ApplyStatusEvent(Ev("blocked"), T0.AddSeconds(42));

        Assert.NotNull(t);
        Assert.Equal(AgentState.Working, t!.Previous);
        Assert.Equal(TransitionSources.Event, t.Source);
        var a = Assert.Single(tracker.BuildAllViews());
        Assert.Equal(T0.AddSeconds(42), a.Since);
        Assert.True(a.SinceExact);
    }

    [Fact]
    public void Resync_WithUnchangedState_KeepsExactSince()
    {
        var tracker = new AgentTracker();
        tracker.ApplySnapshot(Snap("working"), T0);
        tracker.ApplyStatusEvent(Ev("blocked"), T0.AddSeconds(10));
        var transitions = tracker.ApplySnapshot(Snap("blocked"), T0.AddMinutes(10));

        Assert.Empty(transitions);
        var a = Assert.Single(tracker.BuildAllViews());
        Assert.Equal(T0.AddSeconds(10), a.Since);
        Assert.True(a.SinceExact);
    }

    [Fact]
    public void Resync_WithChangedState_ReportsResyncTransition_NotExact()
    {
        var tracker = new AgentTracker();
        tracker.ApplySnapshot(Snap("working"), T0);
        var transitions = tracker.ApplySnapshot(Snap("done"), T0.AddMinutes(10));

        var t = Assert.Single(transitions);
        Assert.Equal(TransitionSources.Resync, t.Source);
        Assert.Equal(AgentState.Working, t.Previous);
        Assert.Equal(AgentState.Done, t.Agent.Status);
        Assert.Equal(T0.AddMinutes(10), t.Agent.Since);
        Assert.False(t.Agent.SinceExact);
        Assert.Equal(Topics.EventAgentDone, AgentPayloads.EventTopic(t));
    }

    [Fact]
    public void FirstResync_BlockedAgent_YieldsEventWithPreviousNull()
    {
        var tracker = new AgentTracker();
        var t = Assert.Single(tracker.ApplySnapshot(Snap("blocked"), T0));
        Assert.Null(t.Previous);
        Assert.Equal(TransitionSources.Resync, t.Source);
        Assert.Equal(Topics.EventAgentBlocked, AgentPayloads.EventTopic(t));
    }

    [Fact]
    public void FirstResync_IdleAgent_YieldsNoEvent()
    {
        var tracker = new AgentTracker();
        var t = Assert.Single(tracker.ApplySnapshot(Snap("idle"), T0));
        Assert.Null(AgentPayloads.EventTopic(t));
    }

    [Fact]
    public void SameStatusAgain_IsNoTransition()
    {
        var tracker = new AgentTracker();
        tracker.ApplySnapshot(Snap("blocked"), T0);
        Assert.Null(tracker.ApplyStatusEvent(Ev("blocked"), T0.AddSeconds(5)));
        Assert.Equal(T0, Assert.Single(tracker.BuildAllViews()).Since);
    }

    [Fact]
    public void TransitionToWorking_IsNoEvent()
    {
        var tracker = new AgentTracker();
        tracker.ApplySnapshot(Snap("blocked"), T0);
        var t = tracker.ApplyStatusEvent(Ev("working"), T0.AddSeconds(5));
        Assert.NotNull(t);
        Assert.Null(AgentPayloads.EventTopic(t!));
    }

    [Fact]
    public void StatusEventForPaneWithoutAgent_IsIgnored()
    {
        var tracker = new AgentTracker();
        tracker.ApplySnapshot(new SnapshotBuilder().Workspace("w1", "ws").Tab("w1:t1", "w1", 1).Pane("w1:p1", null, "unknown").Build(), T0);
        Assert.Null(tracker.ApplyStatusEvent(Ev("blocked"), T0));
        Assert.Empty(tracker.BuildAllViews());
    }

    [Fact]
    public void NewAgentViaPaneInfo_FromEvent_IsExact()
    {
        var tracker = new AgentTracker();
        tracker.ApplySnapshot(new SnapshotBuilder().Workspace("w1", "ws").Tab("w1:t1", "w1", 1).Build(), T0);
        var t = tracker.ApplyPaneInfo(new PaneInfo
        {
            PaneId = "w1:p2", WorkspaceId = "w1", TabId = "w1:t1", Agent = "codex", AgentStatus = "blocked", Label = "neu",
        }, T0.AddSeconds(3), TransitionSources.Event);

        Assert.NotNull(t);
        Assert.Null(t!.Previous);
        Assert.Equal("ws/neu", t.Agent.Id);
        Assert.True(t.Agent.SinceExact);
        Assert.Equal(Topics.EventAgentBlocked, AgentPayloads.EventTopic(t));
    }

    [Fact]
    public void ReleasedAgent_DisappearsFromList()
    {
        var tracker = new AgentTracker();
        tracker.ApplySnapshot(Snap("working"), T0);
        tracker.ApplyAgentReleased("w1:p1");
        Assert.Null(tracker.ApplyStatusEvent(Ev("unknown"), T0.AddSeconds(1)));
        Assert.Empty(tracker.BuildAllViews());
    }

    [Fact]
    public void Resync_ReplacesState_RemovedAgentsVanish()
    {
        var tracker = new AgentTracker();
        tracker.ApplySnapshot(Snap("working"), T0);
        tracker.ApplySnapshot(new SnapshotBuilder().Workspace("w1", "ws").Tab("w1:t1", "w1", 1).Build(), T0.AddMinutes(1));
        Assert.Empty(tracker.BuildAllViews());
    }
}

public class EventThrottleTests
{
    [Fact]
    public void SameEventSameAgent_AtMostEvery5Seconds()
    {
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(T0);
        var throttle = new EventThrottle(time, TimeSpan.FromSeconds(5));

        Assert.True(throttle.TryAcquire("ws/a", Topics.EventAgentBlocked));
        Assert.False(throttle.TryAcquire("ws/a", Topics.EventAgentBlocked));
        Assert.True(throttle.TryAcquire("ws/a", Topics.EventAgentDone));   // anderes Ereignis
        Assert.True(throttle.TryAcquire("ws/b", Topics.EventAgentBlocked)); // anderer Agent

        time.Advance(TimeSpan.FromSeconds(4.9));
        Assert.False(throttle.TryAcquire("ws/a", Topics.EventAgentBlocked));
        time.Advance(TimeSpan.FromSeconds(0.2));
        Assert.True(throttle.TryAcquire("ws/a", Topics.EventAgentBlocked));
    }
}
