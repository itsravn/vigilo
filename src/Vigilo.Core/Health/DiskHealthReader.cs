namespace Vigilo.Core.Health;

/// <summary>
/// Slow tier: reads disk health values every 10 min on the storage thread; never touches the sampling loop.
/// The read function is platform specific (App: NVMe health log, Windows IOCTL). If a read fails, disk monitoring is
/// turned off for this session; no crash. Values are not written to the database; only events produced by rules remain.
/// </summary>
public sealed class DiskHealthReader(Func<IReadOnlyList<DiskSnapshot>> read)
{
    private bool _failed;

    /// <summary>Whether disk monitoring has been turned off for this session.</summary>
    public bool Failed => _failed;

    /// <summary>Reads the disks; null if monitoring is off.</summary>
    public IReadOnlyList<DiskSnapshot>? Read()
    {
        if (_failed)
        {
            return null;
        }

        try
        {
            return read();
        }
#pragma warning disable CA1031 // A driver/IOCTL error only turns this feature off; the app must not crash.
        catch (Exception)
#pragma warning restore CA1031
        {
            _failed = true;
            return null;
        }
    }
}
