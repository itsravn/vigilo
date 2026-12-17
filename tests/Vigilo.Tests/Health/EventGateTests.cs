using Vigilo.Core.Health;

namespace Vigilo.Tests.Health;

public sealed class EventGateTests
{
    private const long T0 = 1_767_225_600;
    private static readonly TimeSpan Day = TimeSpan.FromDays(1);
    private static readonly TimeSpan TenMinutes = TimeSpan.FromMinutes(10);

    internal static HealthFinding Finding(bool active, string key = "ram-pressure", TimeSpan? cooldown = null, TimeSpan? clearAfter = null) =>
        new(key, HealthKind.RamPressure, active, HealthSeverity.Warning, null, 92f, 90f, "RAM dolu", cooldown ?? Day, clearAfter ?? TenMinutes);

    [Fact]
    public void Problem_turning_on_for_first_time_warns()
    {
        var (state, emit) = EventGate.Apply(Finding(true), null, T0);

        Assert.NotNull(emit);
        Assert.Equal(T0, emit.Ts);
        Assert.Equal(HealthKind.RamPressure, emit.Kind);
        Assert.True(state.Active);
        Assert.Equal(T0, state.LastFiredTs);
    }

    [Fact]
    public void Nothing_happens_without_a_problem_now_or_before()
    {
        var (state, emit) = EventGate.Apply(Finding(false), null, T0);
        Assert.Null(emit);
        Assert.False(state.Active);
    }

    [Fact]
    public void No_repeat_warning_while_it_stays_on()
    {
        var (s1, _) = EventGate.Apply(Finding(true), null, T0);
        var (s2, emit) = EventGate.Apply(Finding(true), s1, T0 + 600);
        Assert.Null(emit);
        Assert.True(s2.Active);
    }

    [Fact]
    public void Short_interruption_does_not_clear_or_rewarn()
    {
        var (s1, _) = EventGate.Apply(Finding(true), null, T0);
        var (s2, _) = EventGate.Apply(Finding(false), s1, T0 + 60);
        Assert.True(s2.Active);
        Assert.Equal(T0 + 60, s2.InactiveSince);

        var (s3, emit) = EventGate.Apply(Finding(true), s2, T0 + 120);
        Assert.Null(emit);
        Assert.True(s3.Active);
        Assert.Equal(0, s3.InactiveSince);
    }

    [Fact]
    public void Clears_if_not_seen_for_ClearAfter()
    {
        var (s1, _) = EventGate.Apply(Finding(true), null, T0);
        var (s2, _) = EventGate.Apply(Finding(false), s1, T0 + 60);
        var (s3, _) = EventGate.Apply(Finding(false), s2, T0 + 60 + 599);
        Assert.True(s3.Active);
        var (s4, _) = EventGate.Apply(Finding(false), s3, T0 + 60 + 600);
        Assert.False(s4.Active);
    }

    [Fact]
    public void Reopening_within_cooldown_does_not_warn_after_cooldown_does()
    {
        var (s1, _) = EventGate.Apply(Finding(true), null, T0);
        var (s2, _) = EventGate.Apply(Finding(false), s1, T0 + 60);
        var (s3, _) = EventGate.Apply(Finding(false), s2, T0 + 60 + 600);
        Assert.False(s3.Active);

        var (s4, early) = EventGate.Apply(Finding(true), s3, T0 + 3600);
        Assert.Null(early);
        Assert.True(s4.Active);
        Assert.Equal(T0, s4.LastFiredTs);

        var (s5, _) = EventGate.Apply(Finding(false), s4, T0 + 3700);
        var (s6, _) = EventGate.Apply(Finding(false), s5, T0 + 3700 + 600);
        var (_, late) = EventGate.Apply(Finding(true), s6, T0 + 86_400);
        Assert.NotNull(late);
    }

    [Fact]
    public void Engine_returns_only_changed_states_and_warnings()
    {
        var first = HealthEngine.Process([Finding(true, "a"), Finding(false, "b")], new Dictionary<string, RuleState>(), T0);
        Assert.Single(first.Events);
        Assert.Equal("a", first.Events[0].RuleKey);
        Assert.Single(first.States); // "b" never turned on, its state is not written

        var states = first.States.ToDictionary(s => s.RuleKey);
        var second = HealthEngine.Process([Finding(true, "a")], states, T0 + 600);
        Assert.Empty(second.Events);
        Assert.Empty(second.States);
    }
}
