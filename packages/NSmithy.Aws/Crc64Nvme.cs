using System.Buffers.Binary;

namespace NSmithy.Aws;

/// <summary>
/// CRC-64/NVME (reflected polynomial 0x9A6C9329AC4BC9B5), which System.IO.Hashing does not
/// provide. Slicing-by-8 over a table built once.
/// </summary>
internal static class Crc64Nvme
{
    public const ulong Initial = ulong.MaxValue;

    private const ulong Polynomial = 0x9A6C9329AC4BC9B5;

    private static readonly ulong[] Table = BuildTable();

    /// <summary>Feeds <paramref name="data"/> to a running state that starts at <see cref="Initial"/>.</summary>
    public static ulong Append(ulong state, ReadOnlySpan<byte> data)
    {
        var table = Table;
        while (data.Length >= 8)
        {
            state ^= BinaryPrimitives.ReadUInt64LittleEndian(data);
            state =
                table[(7 * 256) + (byte)state]
                ^ table[(6 * 256) + (byte)(state >> 8)]
                ^ table[(5 * 256) + (byte)(state >> 16)]
                ^ table[(4 * 256) + (byte)(state >> 24)]
                ^ table[(3 * 256) + (byte)(state >> 32)]
                ^ table[(2 * 256) + (byte)(state >> 40)]
                ^ table[256 + (byte)(state >> 48)]
                ^ table[(byte)(state >> 56)];
            data = data[8..];
        }

        foreach (var value in data)
        {
            state = table[(byte)(state ^ value)] ^ (state >> 8);
        }

        return state;
    }

    public static ulong Hash(ReadOnlySpan<byte> data) => ~Append(Initial, data);

    private static ulong[] BuildTable()
    {
        var table = new ulong[8 * 256];
        for (var i = 0; i < 256; i++)
        {
            var crc = (ulong)i;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ Polynomial : crc >> 1;
            }

            table[i] = crc;
        }

        for (var slice = 1; slice < 8; slice++)
        {
            for (var i = 0; i < 256; i++)
            {
                var previous = table[((slice - 1) * 256) + i];
                table[(slice * 256) + i] = (previous >> 8) ^ table[(byte)previous];
            }
        }

        return table;
    }
}
