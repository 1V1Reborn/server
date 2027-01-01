using System.Buffers.Binary;
using System.Text;

namespace OneVOne.Photon;

/// <summary>A value the server never looks inside. Kept as the exact bytes the client sent, type byte included.</summary>
sealed record Raw(byte[] Bytes);

/// <summary>Photon Hashtable. Keys are byte (built-in properties), string (custom properties) or int (actor numbers).</summary>
sealed class Table : Dictionary<object, object?>
{
    public Table() { }
    public Table(Table other) : base(other) { }
}

/// <summary>Reads Photon's GpBinary 1.8. Only types the server routes on are decoded, the rest come back as <see cref="Raw"/>.</summary>
ref struct GpReader(ReadOnlySpan<byte> data)
{
    const int MaxDepth = 32;
    readonly ReadOnlySpan<byte> _data = data;
    public int Pos;

    public byte Byte() => Take(1)[0];

    public ReadOnlySpan<byte> Take(long count)
    {
        if (count < 0 || count > _data.Length - Pos) throw new FormatException("Photon message is truncated");
        var slice = _data.Slice(Pos, (int)count);
        Pos += (int)count;
        return slice;
    }

    ulong VarInt()
    {
        ulong value = 0;
        for (var shift = 0; shift < 64; shift += 7)
        {
            var b = Byte();
            value |= (ulong)(b & 0x7F) << shift;
            if (b < 0x80) return value;
        }
        throw new FormatException("Photon varint is too long");
    }

    int Count()
    {
        var count = VarInt();
        if (count > (ulong)(_data.Length - Pos)) throw new FormatException("Photon array is longer than its message");
        return (int)count;
    }

    int Int()
    {
        var v = (uint)VarInt();
        return (int)(v >> 1) ^ -(int)(v & 1);
    }

    string Str() => Encoding.UTF8.GetString(Take(Count()));

    public Dictionary<byte, object?> Params(byte? rawKey = null)
    {
        var count = Byte();
        var result = new Dictionary<byte, object?>(count);
        for (var i = 0; i < count; i++)
        {
            var key = Byte();
            result[key] = key == rawKey ? ReadRaw() : Read();
        }
        return result;
    }

    Raw ReadRaw()
    {
        var start = Pos;
        Skip(Byte(), 0);
        return new Raw(_data[start..Pos].ToArray());
    }

    public object? Read(int depth = 0)
    {
        if (depth > MaxDepth) throw new FormatException("Photon value is nested too deep");
        var start = Pos;
        var type = Byte();
        switch (type)
        {
            case 2: return Byte() != 0;
            case 27: return false;
            case 28: return true;
            case 3: return Byte();
            case 34: return (byte)0;
            case 7: return Str();
            case 8: return null;
            case 9: return Int();
            case 11: return (int)Byte();
            case 12: return -Byte();
            case 13: return (int)BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
            case 14: return -BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
            case 30: return 0;
            case 21:
                var table = new Table();
                for (var n = Count(); n > 0; n--)
                {
                    var key = Read(depth + 1) ?? throw new FormatException("Photon hashtable has a null key");
                    table[key] = Read(depth + 1);
                }
                return table;
            case 67: return Take(Count()).ToArray();
            case 71:
                var strings = new string[Count()];
                for (var i = 0; i < strings.Length; i++) strings[i] = Str();
                return strings;
            case 73:
                var ints = new int[Count()];
                for (var i = 0; i < ints.Length; i++) ints[i] = Int();
                return ints;
            default:
                Skip(type, depth);
                return new Raw(_data[start..Pos].ToArray());
        }
    }

    void Skip(byte type, int depth)
    {
        if (depth > MaxDepth) throw new FormatException("Photon value is nested too deep");
        switch (type)
        {
            case 8 or (>= 27 and <= 34): break;
            case 2 or 3 or 11 or 12 or 15 or 16: Take(1); break;
            case 4 or 13 or 14 or 17 or 18: Take(2); break;
            case 5: Take(4); break;
            case 6: Take(8); break;
            case 9 or 10: VarInt(); break;
            case 7 or 67: Take(Count()); break;
            case 19: Byte(); Take(Count()); break;
            case >= 128 and <= 228: Take(Count()); break;
            case 20:
                var (key, value) = DictionaryTypes(depth);
                SkipPairs(key, value, depth);
                break;
            case 84:
                var (arrayKey, arrayValue) = DictionaryTypes(depth);
                for (var n = Count(); n > 0; n--) SkipPairs(arrayKey, arrayValue, depth);
                break;
            case 21: SkipPairs(0, 0, depth); break;
            case 85: for (var n = Count(); n > 0; n--) SkipPairs(0, 0, depth); break;
            case 23 or 64: for (var n = Count(); n > 0; n--) Skip(Byte(), depth + 1); break;
            case 66: Take((long)((VarInt() + 7) / 8)); break;
            case 68: Take(Count() * 2L); break;
            case 69: Take(Count() * 4L); break;
            case 70: Take(Count() * 8L); break;
            case 71: for (var n = Count(); n > 0; n--) Take(Count()); break;
            case 73 or 74: for (var n = Count(); n > 0; n--) VarInt(); break;
            case 83:
                var items = Count();
                Byte();
                for (; items > 0; items--) Take(Count());
                break;
            default: throw new FormatException($"Unknown Photon type {type}");
        }
    }

    // Type 0 means "each element carries its own type byte".
    (byte Key, byte Value) DictionaryTypes(int depth)
    {
        if (depth > MaxDepth) throw new FormatException("Photon value is nested too deep");
        var key = Byte();
        var value = Byte();
        if (value == 20) DictionaryTypes(depth + 1);
        else if (value == 64)
        {
            while (Byte() == 64) { }
            value = 0;
        }
        return (key, value);
    }

    void SkipPairs(byte key, byte value, int depth)
    {
        for (var n = Count(); n > 0; n--)
        {
            Skip(key == 0 ? Byte() : key, depth + 1);
            Skip(value == 0 ? Byte() : value, depth + 1);
        }
    }
}

sealed class GpWriter
{
    readonly MemoryStream _out = new();

    public byte[] ToArray() => _out.ToArray();
    public GpWriter Byte(byte value) { _out.WriteByte(value); return this; }
    public GpWriter Bytes(ReadOnlySpan<byte> value) { _out.Write(value); return this; }

    void VarInt(uint value)
    {
        for (; value >= 0x80; value >>= 7) _out.WriteByte((byte)(value | 0x80));
        _out.WriteByte((byte)value);
    }

    void Int(int value) => VarInt((uint)(value << 1) ^ (uint)(value >> 31));

    void Str(string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        VarInt((uint)bytes.Length);
        _out.Write(bytes);
    }

    public GpWriter Params(Dictionary<byte, object?> parameters)
    {
        Byte((byte)parameters.Count);
        foreach (var (key, value) in parameters) Byte(key).Value(value);
        return this;
    }

    public GpWriter Value(object? value)
    {
        switch (value)
        {
            case null: Byte(8); break;
            case Raw raw: Bytes(raw.Bytes); break;
            case bool b: Byte(b ? (byte)28 : (byte)27); break;
            case byte b: if (b == 0) Byte(34); else Byte(3).Byte(b); break;
            case int i: Byte(9).Int(i); break;
            case string s: Byte(7).Str(s); break;
            case Table table:
                Byte(21).VarInt((uint)table.Count);
                foreach (var (key, item) in table) Value(key).Value(item);
                break;
            case byte[] bytes: Byte(67).VarInt((uint)bytes.Length); Bytes(bytes); break;
            case string[] strings:
                Byte(71).VarInt((uint)strings.Length);
                foreach (var s in strings) Str(s);
                break;
            case int[] ints:
                Byte(73).VarInt((uint)ints.Length);
                foreach (var i in ints) Int(i);
                break;
            case bool[] bools:
                Byte(66).VarInt((uint)bools.Length);
                foreach (var chunk in bools.Chunk(8))
                    Byte((byte)chunk.Select((on, bit) => on ? 1 << bit : 0).Sum());
                break;
            default: throw new NotSupportedException($"Can't write {value.GetType()} to Photon");
        }
        return this;
    }
}
