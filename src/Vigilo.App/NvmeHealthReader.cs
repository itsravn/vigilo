using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Vigilo.Core.Health;

namespace Vigilo.App;

/// <summary>
/// Reads the health log of NVMe drives through Windows' own storage driver (IOCTL_STORAGE_QUERY_PROPERTY,
/// protocol-specific query; stornvme). No extra library, background thread or driver; a few DeviceIoControl calls per
/// read. Only drives on the NVMe bus get a health query; HDD/SATA drives are only seen through the descriptor query for
/// the bus type (answered from cache) and are never woken up. Without administrator rights the disk cannot be opened
/// and the list is empty.
/// </summary>
internal static partial class NvmeHealthReader
{
    private const int MaxDrives = 16;
    private const uint IoctlStorageQueryProperty = 0x2D1400;
    private const uint GenericRead = 0x80000000, GenericWrite = 0x40000000;
    private const uint FileShareReadWrite = 3, OpenExisting = 3;
    private const int StorageDeviceProperty = 0, StorageAdapterProtocolSpecificProperty = 49, StorageDeviceProtocolSpecificProperty = 50;
    private const int ProtocolTypeNvme = 3, NvmeDataTypeIdentify = 1, NvmeDataTypeLogPage = 2;
    // STORAGE_BUS_TYPE: NVMe; NVMe drives behind Intel VMD/RST may show up as RAID or SCSI (the query is still tried).
    // SATA/ATA drives (HDDs included) are never queried.
    private const int BusTypeScsi = 1, BusTypeRaid = 8, BusTypeNvme = 17;
    private const int NvmeLogHealth = 2, NvmeIdentifyController = 1;
    private const int ProtocolDataSize = 40; // STORAGE_PROTOCOL_SPECIFIC_DATA

    public static IReadOnlyList<DiskSnapshot> Read() => Read(null);

    /// <summary>Reads; if <paramref name="diagnostics"/> is given, writes why each drive could not be read (self-test).</summary>
    public static IReadOnlyList<DiskSnapshot> Read(List<string>? diagnostics)
    {
        var result = new List<DiskSnapshot>();
        for (int n = 0; n < MaxDrives; n++)
        {
            using var handle = CreateFileW(@"\\.\PhysicalDrive" + n, GenericRead | GenericWrite, FileShareReadWrite, 0, OpenExisting, 0, 0);
            if (handle.IsInvalid)
            {
                int error = Marshal.GetLastPInvokeError();
                if (error != 2) // ERROR_FILE_NOT_FOUND: no disk at this number
                {
                    diagnostics?.Add("disk " + n + ": açılamadı (hata " + error + ")");
                }

                continue;
            }

            int bus = BusType(handle, out string model);
            if (bus is not (BusTypeNvme or BusTypeRaid or BusTypeScsi))
            {
                diagnostics?.Add("disk " + n + ": veri yolu " + bus + ", NVMe değil");
                continue;
            }

            var log = Query(handle, NvmeDataTypeLogPage, NvmeLogHealth, NvmeHealthLog.LogSize);
            if (log is null)
            {
                diagnostics?.Add("disk " + n + " (" + model + ", veri yolu " + bus + "): sağlık sayfası okunamadı (hata " + Marshal.GetLastPInvokeError() + ")");
                continue;
            }

            var identify = Query(handle, NvmeDataTypeIdentify, NvmeIdentifyController, NvmeHealthLog.IdentifySize) ?? [];
            result.Add(NvmeHealthLog.Parse("/nvme/" + n, model, log, identify));
        }

        return result;
    }

    /// <summary>STORAGE_DEVICE_DESCRIPTOR: ProductIdOffset byte 16, BusType byte 28. Returns -1 if unreadable.</summary>
    private static int BusType(SafeFileHandle handle, out string model)
    {
        model = "";
        Span<byte> query = stackalloc byte[12];
        query.Clear(); // PropertyId = StorageDeviceProperty, QueryType = PropertyStandardQuery
        BinaryPrimitives.WriteInt32LittleEndian(query, StorageDeviceProperty);
        var output = new byte[1024];
        if (!DeviceIoControl(handle, IoctlStorageQueryProperty, query, query.Length, output, output.Length, out int returned, 0) || returned < 32)
        {
            return -1;
        }

        int productOffset = BinaryPrimitives.ReadInt32LittleEndian(output.AsSpan(16));
        if (productOffset > 0 && productOffset < returned)
        {
            int end = Array.IndexOf(output, (byte)0, productOffset, returned - productOffset);
            model = Encoding.ASCII.GetString(output, productOffset, (end < 0 ? returned : end) - productOffset).Trim();
        }

        return BinaryPrimitives.ReadInt32LittleEndian(output.AsSpan(28));
    }

    /// <summary>Protocol-specific NVMe query; tried with the device property first, then with the adapter property.</summary>
    private static byte[]? Query(SafeFileHandle handle, int dataType, int requestValue, int length)
    {
        int[] properties = dataType == NvmeDataTypeLogPage
            ? [StorageDeviceProtocolSpecificProperty, StorageAdapterProtocolSpecificProperty]
            : [StorageAdapterProtocolSpecificProperty, StorageDeviceProtocolSpecificProperty];
        int size = 8 + ProtocolDataSize + length;
        foreach (int property in properties)
        {
            var buffer = new byte[size];
            var span = buffer.AsSpan();
            BinaryPrimitives.WriteInt32LittleEndian(span, property);
            BinaryPrimitives.WriteInt32LittleEndian(span[4..], 0); // PropertyStandardQuery
            var data = span[8..];
            BinaryPrimitives.WriteInt32LittleEndian(data, ProtocolTypeNvme);
            BinaryPrimitives.WriteInt32LittleEndian(data[4..], dataType);
            BinaryPrimitives.WriteInt32LittleEndian(data[8..], requestValue);
            BinaryPrimitives.WriteInt32LittleEndian(data[16..], ProtocolDataSize); // ProtocolDataOffset
            BinaryPrimitives.WriteInt32LittleEndian(data[20..], length); // ProtocolDataLength
            if (!DeviceIoControl(handle, IoctlStorageQueryProperty, buffer, size, buffer, size, out int returned, 0) || returned < 8 + ProtocolDataSize)
            {
                continue;
            }

            // Response: STORAGE_PROTOCOL_DATA_DESCRIPTOR = Version, Size, STORAGE_PROTOCOL_SPECIFIC_DATA.
            int offset = BinaryPrimitives.ReadInt32LittleEndian(span[(8 + 16)..]);
            int dataLength = BinaryPrimitives.ReadInt32LittleEndian(span[(8 + 20)..]);
            int start = 8 + offset;
            if (offset <= 0 || dataLength <= 0 || start + dataLength > returned)
            {
                continue;
            }

            return buffer.AsSpan(start, dataLength).ToArray();
        }

        return null;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint creation, uint flags, nint template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeviceIoControl(SafeFileHandle device, uint code, ReadOnlySpan<byte> input, int inputSize,
        Span<byte> output, int outputSize, out int returned, nint overlapped);
}
