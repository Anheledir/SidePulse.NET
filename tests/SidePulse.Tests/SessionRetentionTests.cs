using SidePulse.Core;
using Xunit;

namespace SidePulse.Tests;

public sealed class SessionRetentionTests
{
    [Theory]
    [InlineData(AgentState.Done)]
    [InlineData(AgentState.Idle)]
    [InlineData(AgentState.Unknown)]
    public void QuietSessionsExpireByHostReceiptTime(AgentState state)
    {
        var clock = new Clock();
        var sessions = new Sessions(clock);
        Assert.True(sessions.Apply(new("session", state, long.MaxValue)));
        clock.Advance(TimeSpan.FromMinutes(29));
        Assert.False(sessions.ExpireQuietSessions());
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.True(sessions.ExpireQuietSessions());
        Assert.Empty(sessions.Snapshot);
        Assert.Equal(AgentState.Unknown, sessions.State);
    }

    [Theory]
    [InlineData(AgentState.Working)]
    [InlineData(AgentState.Waiting)]
    [InlineData(AgentState.Error)]
    public void ActiveOrUnresolvedSessionsSurviveQuietExpiration(AgentState state)
    {
        var clock = new Clock();
        var sessions = new Sessions(clock);
        sessions.Apply(new("same-id", state, 2, AgentProvider.Codex));
        sessions.Apply(new("same-id", AgentState.Done, 1, AgentProvider.Claude));
        clock.Advance(TimeSpan.FromDays(2));
        Assert.True(sessions.ExpireQuietSessions());
        Assert.False(sessions.Apply(new("same-id", AgentState.Idle, 1, AgentProvider.Codex)));
        Assert.Equal(AgentProvider.Codex, Assert.Single(sessions.Snapshot).Provider);
        Assert.Equal(state, sessions.State);
        sessions.Clear();
        Assert.Equal(AgentState.Unknown, sessions.State);
    }

    [Fact]
    public void CapacityEvictsQuietSessionsBeforeRefusingNewSessions()
    {
        var clock = new Clock();
        var sessions = new Sessions(clock);
        sessions.Apply(new("old", AgentState.Done, long.MaxValue));
        clock.Advance(TimeSpan.FromSeconds(1));
        sessions.Apply(new("newer", AgentState.Idle, 1));
        for (var i = 0; i < 1022; i++) Assert.True(sessions.Apply(new($"active-{i}", AgentState.Working, 1)));
        Assert.True(sessions.Apply(new("extra", AgentState.Working, 1)));
        Assert.DoesNotContain(sessions.Snapshot, item => item.Id == "old");
        Assert.Contains(sessions.Snapshot, item => item.Id == "newer");
        Assert.True(sessions.Apply(new("last", AgentState.Working, 1)));
        Assert.False(sessions.Apply(new("overflow", AgentState.Working, 1)));
        Assert.Equal(1024, sessions.Snapshot.Count);
    }

    private sealed class Clock : TimeProvider
    {
        private long now;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => now;
        public void Advance(TimeSpan elapsed) => now += elapsed.Ticks;
    }
}
