using System.Buffers.Binary;
using System.Text;

namespace FishingGame.Core.Net;

/// <summary>Little-endian writer with a hard size cap. Overflow is a bug in our own encoder, so it throws.</summary>
public sealed class PacketWriter(int capacity = ProtocolLimits.MaxMessageBytes)
{
    private readonly byte[] _buffer = new byte[capacity];
    public int Length { get; private set; }

    private Span<byte> Take(int n)
    {
        if (Length + n > _buffer.Length)
            throw new InvalidOperationException($"Message exceeds {_buffer.Length} bytes");
        var span = _buffer.AsSpan(Length, n);
        Length += n;
        return span;
    }

    public void U8(byte v) => Take(1)[0] = v;
    public void U16(ushort v) => BinaryPrimitives.WriteUInt16LittleEndian(Take(2), v);
    public void U32(uint v) => BinaryPrimitives.WriteUInt32LittleEndian(Take(4), v);
    public void U64(ulong v) => BinaryPrimitives.WriteUInt64LittleEndian(Take(8), v);
    public void F32(float v) => BinaryPrimitives.WriteSingleLittleEndian(Take(4), v);

    public void Bytes(ReadOnlySpan<byte> data)
    {
        if (data.Length > ushort.MaxValue) throw new InvalidOperationException("Byte field too long");
        U16((ushort)data.Length);
        data.CopyTo(Take(data.Length));
    }

    public void Str(string s) => Bytes(Encoding.UTF8.GetBytes(s));

    public byte[] ToArray() => _buffer.AsSpan(0, Length).ToArray();
}

/// <summary>
/// Bounds-checked reader for untrusted bytes. Every read returns false instead of throwing,
/// so a malformed message can never crash the host.
/// </summary>
public ref struct PacketReader(ReadOnlySpan<byte> data)
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, throwOnInvalidBytes: true);
    private readonly ReadOnlySpan<byte> _data = data;
    private int _pos;

    public readonly bool AtEnd => _pos == _data.Length;

    private bool Take(int n, out ReadOnlySpan<byte> span)
    {
        if (n < 0 || _data.Length - _pos < n) { span = default; return false; }
        span = _data.Slice(_pos, n);
        _pos += n;
        return true;
    }

    public bool U8(out byte v) { v = 0; if (!Take(1, out var s)) return false; v = s[0]; return true; }
    public bool U16(out ushort v) { v = 0; if (!Take(2, out var s)) return false; v = BinaryPrimitives.ReadUInt16LittleEndian(s); return true; }
    public bool U32(out uint v) { v = 0; if (!Take(4, out var s)) return false; v = BinaryPrimitives.ReadUInt32LittleEndian(s); return true; }
    public bool U64(out ulong v) { v = 0; if (!Take(8, out var s)) return false; v = BinaryPrimitives.ReadUInt64LittleEndian(s); return true; }

    /// <summary>Rejects NaN and infinities: they poison physics and distance checks.</summary>
    public bool F32(out float v)
    {
        v = 0;
        if (!Take(4, out var s)) return false;
        v = BinaryPrimitives.ReadSingleLittleEndian(s);
        return float.IsFinite(v);
    }

    public bool Bytes(int maxLength, out byte[] v)
    {
        v = [];
        if (!U16(out var len) || len > maxLength || !Take(len, out var s)) return false;
        v = s.ToArray();
        return true;
    }

    public bool Str(int maxBytes, out string v)
    {
        v = "";
        if (!U16(out var len) || len > maxBytes || !Take(len, out var s)) return false;
        try { v = StrictUtf8.GetString(s); return true; }
        catch (DecoderFallbackException) { return false; }
    }
}
