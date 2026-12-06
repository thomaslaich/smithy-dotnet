using System.Buffers.Binary;
using System.Numerics;

namespace NSmithy.Aws;

/// <summary>
/// CRC-32C (Castagnoli), which System.IO.Hashing does not provide. Uses the CPU's CRC32C
/// instructions through <see cref="BitOperations.Crc32C(uint, ulong)"/> where present.
/// </summary>
internal static class Crc32C
{
    public const uint Initial = uint.MaxValue;

    /// <summary>Feeds <paramref name="data"/> to a running state that starts at <see cref="Initial"/>.</summary>
    public static uint Append(uint state, ReadOnlySpan<byte> data)
    {
        while (data.Length >= 8)
        {
            state = BitOperations.Crc32C(state, BinaryPrimitives.ReadUInt64LittleEndian(data));
            data = data[8..];
        }

        foreach (var value in data)
        {
            state = BitOperations.Crc32C(state, value);
        }

        return state;
    }

    public static uint Hash(ReadOnlySpan<byte> data) => ~Append(Initial, data);
}
