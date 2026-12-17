using Vigilo.Core.Health;
using Vigilo.Storage;
using Vigilo.Tests.Fakes;
using Vigilo.Tests.Storage;

namespace Vigilo.Tests.Health;

public sealed class HealthStoreTests
{
    private const long T0 = StorageFixture.T0;

    private static HealthEvent Event(long ts, string? sensorKey = null) =>
        new(ts, null, HealthKind.RamPressure, HealthSeverity.Warning, "ram-pressure", sensorKey, 92.5f, float.NaN, "RAM dolu");

    [Fact]
    public void Version_1_database_upgrades_to_version_2_without_data_loss()
    {
        using var temp = new TempDatabase();
        using (var v1 = VigiloDatabase.Open(temp.Path, targetVersion: 1))
        {
            Assert.Equal(1, v1.UserVersion);
            VigiloDatabase.Execute(v1.Connection, $"INSERT INTO events(ts, kind, severity, message) VALUES({T0}, 'Eski', 1, 'eski olay');");
            v1.SetMeta("rollup_upto", 42);
        }

        using var db = VigiloDatabase.Open(temp.Path);
        Assert.Equal(VigiloDatabase.LatestVersion, db.UserVersion);
        Assert.Equal(42, db.GetMeta("rollup_upto", -1));
        Assert.Equal(1, StorageFixture.Scalar(db.Connection, "SELECT COUNT(*) FROM events WHERE message = 'eski olay' AND notified = 0 AND rule_key IS NULL;"));
        Assert.Empty(new HealthStore(db).Unnotified()); // an old event without a rule key is not notified
    }

    [Fact]
    public void Event_and_state_are_saved_and_read_on_reopen()
    {
        using var temp = new TempDatabase();
        var state = new RuleState("ram-pressure", true, T0, T0, 0);
        using (var db = VigiloDatabase.Open(temp.Path))
        {
            new HealthStore(db).Save(new HealthRunResult([Event(T0)], [state]));
        }

        using var reopened = VigiloDatabase.Open(temp.Path);
        var store = new HealthStore(reopened);
        Assert.Equal(state, store.LoadStates()["ram-pressure"]);
        var pending = Assert.Single(store.Unnotified());
        Assert.Equal(T0, pending.Event.Ts);
        Assert.Equal(92.5f, pending.Event.Value);
        Assert.True(float.IsNaN(pending.Event.Reference));
        Assert.Equal("RAM dolu", pending.Event.Message);

        store.MarkNotified(pending.Id);
        Assert.Empty(store.Unnotified());
    }

    [Fact]
    public void State_is_updated_and_sensor_key_is_linked()
    {
        using var temp = new TempDatabase();
        using var db = VigiloDatabase.Open(temp.Path);
        var sensors = StorageFixture.Temperatures(1);
        SensorRegistry.Register(db, sensors);
        var store = new HealthStore(db);

        store.Save(new HealthRunResult([Event(T0, sensors[0].Id), Event(T0 + 1, "/yok/0")], [new RuleState("k", true, T0, T0, 0)]));
        store.Save(new HealthRunResult([], [new RuleState("k", false, T0, T0, 0)]));

        Assert.False(store.LoadStates()["k"].Active);
        var events = store.Unnotified();
        Assert.Equal(sensors[0].Id, events[0].Event.SensorKey);
        Assert.Null(events[1].Event.SensorKey);
    }

    [Fact]
    public void Empty_result_writes_nothing()
    {
        using var temp = new TempDatabase();
        using var db = VigiloDatabase.Open(temp.Path);
        new HealthStore(db).Save(new HealthRunResult([], []));
        Assert.Equal(0, StorageFixture.Scalar(db.Connection, "SELECT COUNT(*) FROM events;"));
    }
}
