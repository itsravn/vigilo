using LibreHardwareMonitor.Hardware;
using Vigilo.Core.Sensors;

namespace Vigilo.Tests.Fakes;

internal sealed class FakeLhmHost : ILhmHost
{
    public List<IHardware> Items { get; } = [];
    public bool ThrowOnOpen { get; init; }
    public int OpenCount { get; private set; }
    public int CloseCount { get; private set; }

    public IList<IHardware> Hardware => Items;

    public void Open()
    {
        OpenCount++;
        if (ThrowOnOpen)
        {
            throw new InvalidOperationException("sürücü yok");
        }
    }

    public void Close() => CloseCount++;
}

internal sealed class FakeHardware(string id, string name, HardwareType type) : IHardware
{
    public List<FakeSensor> SensorList { get; } = [];
    public List<FakeHardware> Subs { get; } = [];
    public int UpdateCount { get; private set; }
    public bool ThrowOnUpdate { get; set; }
    public TimeSpan UpdateDelay { get; set; }

    public HardwareType HardwareType => type;
    public Identifier Identifier { get; } = new(id.Trim('/').Split('/'));
    public string Name { get => name; set { } }
    public IHardware? Parent { get; set; }
    public ISensor[] Sensors => [.. SensorList];
    public IHardware[] SubHardware => [.. Subs];
    public IDictionary<string, string> Properties { get; } = new Dictionary<string, string>();

    public event SensorEventHandler? SensorAdded { add { } remove { } }
    public event SensorEventHandler? SensorRemoved { add { } remove { } }

    public FakeSensor AddSensor(string sensorName, SensorType sensorType, int index, float? value)
    {
        var s = new FakeSensor(this, sensorName, sensorType, index) { Value = value };
        SensorList.Add(s);
        return s;
    }

    public FakeHardware AddSub(FakeHardware sub)
    {
        sub.Parent = this;
        Subs.Add(sub);
        return sub;
    }

    public string GetReport() => string.Empty;

    public void Update()
    {
        UpdateCount++;
        if (UpdateDelay > TimeSpan.Zero)
        {
            Thread.Sleep(UpdateDelay);
        }

        if (ThrowOnUpdate)
        {
            throw new InvalidOperationException("okuma hatası");
        }
    }

    public void Accept(IVisitor visitor) { }

    public void Traverse(IVisitor visitor) { }
}

internal sealed class FakeSensor(FakeHardware hardware, string name, SensorType sensorType, int index) : ISensor
{
    public IControl Control => null!;
    public IHardware Hardware => hardware;
    public Identifier Identifier { get; } =
        new([.. hardware.Identifier.ToString().Trim('/').Split('/'), sensorType.ToString().ToLowerInvariant(), index.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
    public int Index => index;
    public bool IsDefaultHidden => false;
    public float? Max => null;
    public float? Min => null;
    public string Name { get => name; set { } }
    public IReadOnlyList<IParameter> Parameters => [];
    public SensorType SensorType => sensorType;
    public float? Value { get; set; }
    public IEnumerable<SensorValue> Values => [];
    public TimeSpan ValuesTimeWindow { get; set; } = TimeSpan.FromDays(1); // LHM varsayılanı

    public void Accept(IVisitor visitor) { }
    public void ClearValues() { }
    public void ResetMax() { }
    public void ResetMin() { }
    public void Traverse(IVisitor visitor) { }
}
