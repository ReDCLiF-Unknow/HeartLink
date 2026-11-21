using System.Buffers.Binary;
using System.Text;

namespace HeartLink.Core;

/// <summary>Minimal OSC 1.0 message encoder/decoder (int, float, string, bool).</summary>
public static class Osc
{
    public static byte[] Message(string address, params object[] args)
    {
        using var ms = new MemoryStream();
        WriteString(ms, address);
        var tags = new StringBuilder(",");
        foreach (var a in args)
        {
            tags.Append(a switch
            {
                int => 'i',
                float or double => 'f',
                string => 's',
                bool b => b ? 'T' : 'F',
                _ => throw new ArgumentException($"OSC: unsupported argument type {a?.GetType().Name}"),
            });
        }
        WriteString(ms, tags.ToString());
        Span<byte> buf = stackalloc byte[4];
        foreach (var a in args)
        {
            switch (a)
            {
                case int i:
                    BinaryPrimitives.WriteInt32BigEndian(buf, i);
                    ms.Write(buf);
                    break;
                case float f:
                    BinaryPrimitives.WriteSingleBigEndian(buf, f);
                    ms.Write(buf);
                    break;
                case double d:
                    BinaryPrimitives.WriteSingleBigEndian(buf, (float)d);
                    ms.Write(buf);
                    break;
                case string s:
                    WriteString(ms, s);
                    break;
            }
        }
        return ms.ToArray();
    }

    static void WriteString(Stream s, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        s.Write(bytes);
        int pad = 4 - bytes.Length % 4; // always at least one null terminator
        for (int i = 0; i < pad; i++) s.WriteByte(0);
    }

    /// <summary>Decodes a single OSC message (bundles are not supported). Returns false if malformed.</summary>
    public static bool TryParse(ReadOnlySpan<byte> data, out string address, out List<object> args)
    {
        address = "";
        args = new List<object>();
        try
        {
            int pos = 0;
            address = ReadString(data, ref pos);
            if (pos >= data.Length) return true;
            var tags = ReadString(data, ref pos);
            if (!tags.StartsWith(',')) return false;
            foreach (var t in tags.AsSpan(1))
            {
                switch (t)
                {
                    case 'i': args.Add(BinaryPrimitives.ReadInt32BigEndian(data[pos..])); pos += 4; break;
                    case 'f': args.Add(BinaryPrimitives.ReadSingleBigEndian(data[pos..])); pos += 4; break;
                    case 's': args.Add(ReadString(data, ref pos)); break;
                    case 'T': args.Add(true); break;
                    case 'F': args.Add(false); break;
                    default: return false;
                }
            }
            return true;
        }
        catch (ArgumentOutOfRangeException) { return false; }
    }

    static string ReadString(ReadOnlySpan<byte> data, ref int pos)
    {
        int end = data[pos..].IndexOf((byte)0);
        if (end < 0) throw new ArgumentOutOfRangeException(nameof(data));
        var s = Encoding.UTF8.GetString(data.Slice(pos, end));
        pos += (end / 4 + 1) * 4;
        return s;
    }
}
