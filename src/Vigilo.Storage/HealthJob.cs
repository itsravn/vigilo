using Microsoft.Data.Sqlite;
using Vigilo.Core.Health;

namespace Vigilo.Storage;

/// <summary>
/// One health evaluation: runs the rules, records events and states, and returns the pending (including postponed)
/// events that should be shown now. Runs on the storage thread (StorageWorker.Post). Rule states are read from the
/// database on the first run and kept in memory.
/// </summary>
public sealed class HealthJob(IReadOnlyList<IHealthRule> rules)
{
    internal const string NormalClockMetaKey = "gpu_normal_clock_x10";
    internal const string MaxPowerMetaKey = "gpu_max_power_x10";

    private Dictionary<string, RuleState>? _states;
    private long _lastDailyDay = -1;
    private bool _baselinesLoaded;
    private long _savedNormalClockX10;
    private long _savedMaxPowerX10;

    /// <summary>
    /// A postponed warning is shown at most this late; older ones only stay in the log. Idle load describes a momentary
    /// state ("idle right now but ..."), which would be misleading hours later, so the limit is short.
    /// </summary>
    public static TimeSpan DeferLimit(HealthKind kind) => kind == HealthKind.IdleLoad ? TimeSpan.FromHours(1) : TimeSpan.FromHours(12);

    /// <param name="localNow">Local time for the quiet-hours check.</param>
    /// <returns>Events to show now; they are marked as shown.</returns>
    public IReadOnlyList<HealthEvent> Run(VigiloDatabase db, HealthInput input, NotificationSettings settings, TimeOnly localNow)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(settings);
        var store = new HealthStore(db);
        _states ??= store.LoadStates();
        RestoreThrottleBaselines(db);

        // Daily rules (temperature drift) run once a day with the minute history. While fullscreen (a game) this read is
        // postponed; a day only counts as done after a successful evaluation. If the clock is set back
        // (day < _lastDailyDay) it runs again; that is harmless.
        long day = input.NowUnix / 86_400;
        bool daily = day != _lastDailyDay && !input.FullScreen
            && input.Sensors.GpuKey is not null && input.Sensors.GpuTempKey is not null;
        if (daily)
        {
            long from = input.NowUnix - (Core.Health.Rules.TempDriftRule.ReferenceDays * 86_400L);
            input = input with
            {
                GpuMinutes = MinuteHistory.LoadTempPairs(db.Connection, input.Sensors.GpuKey!, input.Sensors.GpuTempKey!, from, input.NowUnix),
            };
        }

        var findings = new List<HealthFinding>();
        bool dailyFailed = false;
        foreach (var rule in rules)
        {
            int before = findings.Count;
            try
            {
                rule.Evaluate(input, findings);
            }
            catch (SqliteException) when (daily)
            {
                // History could not be read: only this rule's findings are dropped, other rules are unaffected; retried next round.
                findings.RemoveRange(before, findings.Count - before);
                dailyFailed = true;
            }
        }

        if (daily && !dailyFailed)
        {
            _lastDailyDay = day;
        }

        SaveThrottleBaselines(db);

        var result = HealthEngine.Process(findings, _states, input.NowUnix);
        store.Save(result);
        foreach (var state in result.States)
        {
            _states[state.RuleKey] = state;
        }

        var show = new List<HealthEvent>();
        var done = new List<long>();
        foreach (var (id, e) in store.Unnotified())
        {
            if (input.NowUnix - e.Ts > (long)DeferLimit(e.Kind).TotalSeconds)
            {
                done.Add(id); // Stale: stays in the log, not shown.
                continue;
            }

            switch (NotificationPolicy.Decide(e, settings, localNow, input.FullScreen))
            {
                case NotifyDecision.Show:
                    done.Add(id);
                    show.Add(e);
                    break;
                case NotifyDecision.Drop:
                    done.Add(id);
                    break;
            }
        }

        // Marked in one transaction; if it fails halfway none are marked and it is retried next round.
        store.MarkNotified(done);
        return show;
    }

    private void RestoreThrottleBaselines(VigiloDatabase db)
    {
        if (_baselinesLoaded)
        {
            return;
        }

        _baselinesLoaded = true;
        _savedNormalClockX10 = db.GetMeta(NormalClockMetaKey, 0);
        _savedMaxPowerX10 = db.GetMeta(MaxPowerMetaKey, 0);
        float clock = _savedNormalClockX10 > 0 ? _savedNormalClockX10 / 10f : float.NaN;
        float power = _savedMaxPowerX10 > 0 ? _savedMaxPowerX10 / 10f : float.NaN;
        foreach (var rule in rules)
        {
            if (rule is Core.Health.Rules.GpuThrottleRule throttle)
            {
                throttle.RestoreBaseline(clock, power);
            }
        }
    }

    private void SaveThrottleBaselines(VigiloDatabase db)
    {
        foreach (var rule in rules)
        {
            if (rule is not Core.Health.Rules.GpuThrottleRule throttle)
            {
                continue;
            }

            if (throttle.NormalClock > 0)
            {
                long encoded = (long)Math.Round(throttle.NormalClock * 10f);
                if (encoded > _savedNormalClockX10)
                {
                    db.SetMeta(NormalClockMetaKey, encoded);
                    _savedNormalClockX10 = encoded;
                }
            }

            if (throttle.MaxPower > 0)
            {
                long encoded = (long)Math.Round(throttle.MaxPower * 10f);
                if (encoded > _savedMaxPowerX10)
                {
                    db.SetMeta(MaxPowerMetaKey, encoded);
                    _savedMaxPowerX10 = encoded;
                }
            }
        }
    }
}
