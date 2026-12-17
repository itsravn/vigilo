using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace Vigilo.Storage;

/// <summary>Örnek satırlarının BLOB biçimi: little-endian float32 ve int64 dizileri.</summary>
internal static class SampleCodec
{
    public static byte[] EncodeFloats(ReadOnlySpan<float> values)
    {
        var bytes = new byte[values.Length * sizeof(float)];
        if (BitConverter.IsLittleEndian)
        {
            MemoryMarshal.AsBytes(values).CopyTo(bytes);
        }
        else
        {
            for (int i = 0; i < values.Length; i++)
            {
                BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * sizeof(float)), values[i]);
            }
        }

        return bytes;
    }

    public static float ReadFloat(ReadOnlySpan<byte> data, int index) =>
        BinaryPrimitives.ReadSingleLittleEndian(data.Slice(index * sizeof(float), sizeof(float)));

    public static int FloatCount(ReadOnlySpan<byte> data) => data.Length / sizeof(float);

    public static byte[] EncodeIds(ReadOnlySpan<long> ids)
    {
        var bytes = new byte[ids.Length * sizeof(long)];
        for (int i = 0; i < ids.Length; i++)
        {
            BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(i * sizeof(long)), ids[i]);
        }

        return bytes;
    }

    public static long[] DecodeIds(ReadOnlySpan<byte> data)
    {
        var ids = new long[data.Length / sizeof(long)];
        for (int i = 0; i < ids.Length; i++)
        {
            ids[i] = BinaryPrimitives.ReadInt64LittleEndian(data.Slice(i * sizeof(long), sizeof(long)));
        }

        return ids;
    }
}
