using System.Buffers.Binary;

namespace Z001Diag.Protocols;

public enum FrameFault { BadHeader, Truncated, Oversize }

public sealed class DoipFrame(ushort type, ReadOnlySpan<byte> payload)
{
    public const int HeaderSize = 8;
    public const int MaximumPayload = 1 << 20;
    private readonly byte[] payloadBytes = payload.ToArray();
    public ushort Type { get; } = type;
    public ReadOnlySpan<byte> Payload => payloadBytes;
    public ushort Source => BinaryPrimitives.ReadUInt16BigEndian(Payload);
    public ushort Target => BinaryPrimitives.ReadUInt16BigEndian(Payload[2..]);
    public ReadOnlySpan<byte> Uds => Payload[4..];

    public byte[] Encode()
    {
        byte[] bytes = new byte[HeaderSize + Payload.Length];
        bytes[0] = 2;
        bytes[1] = 0xfd;
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(2), Type);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(4), Payload.Length);
        Payload.CopyTo(bytes.AsSpan(HeaderSize));
        return bytes;
    }

    internal static int PayloadLength(ReadOnlySpan<byte> header)
    {
        if (header.Length < HeaderSize || header[0] != 2 || header[1] != 0xfd)
            throw new InvalidDataException("Invalid DoIP header.") { Data = { [typeof(FrameFault)] = FrameFault.BadHeader } };
        uint length = BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
        if (length > MaximumPayload)
            throw new InvalidDataException("DoIP payload too large.") { Data = { [typeof(FrameFault)] = FrameFault.Oversize } };
        return (int)length;
    }

    public static DoipFrame Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length != HeaderSize + PayloadLength(bytes))
            throw new InvalidDataException("Incomplete DoIP frame or trailing data.");
        return new(BinaryPrimitives.ReadUInt16BigEndian(bytes[2..]), bytes[HeaderSize..]);
    }

    internal static DoipFrame Addressed(ushort type, ushort source, ushort target, ReadOnlySpan<byte> data)
    {
        byte[] payload = new byte[4 + data.Length];
        BinaryPrimitives.WriteUInt16BigEndian(payload, source);
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(2), target);
        data.CopyTo(payload.AsSpan(4));
        return new(type, payload);
    }
}

public sealed class ReadRequest
{
    private readonly byte[] bytes;
    private ReadRequest(byte[] uds) => bytes = uds;
    public ReadOnlySpan<byte> Uds => bytes;
    public DoipFrame ToFrame(ushort tester, ushort target) => DoipFrame.Addressed(0x8001, tester, target, bytes);

    public static ReadRequest Identifiers(params ReadOnlySpan<ushort> dids)
    {
        if (dids.Length is < 1 or > 8)
            throw new ArgumentOutOfRangeException(nameof(dids));
        byte[] uds = new byte[1 + dids.Length * 2];
        uds[0] = 0x22;
        for (int i = 0; i < dids.Length; i++)
            BinaryPrimitives.WriteUInt16BigEndian(uds.AsSpan(1 + i * 2), dids[i]);
        return new(uds);
    }

    public static ReadRequest Scaling(ushort did) => new([0x24, (byte)(did >> 8), (byte)did]);

    public static ReadRequest FromTrace(ReadOnlySpan<byte> uds)
    {
        if (uds.Length >= 3 && uds.Length <= 17 && uds.Length % 2 == 1 && uds[0] == 0x22)
        {
            ushort[] dids = new ushort[uds.Length / 2];
            for (int i = 0; i < dids.Length; i++) dids[i] = BinaryPrimitives.ReadUInt16BigEndian(uds[(1 + 2 * i)..]);
            return Identifiers(dids);
        }
        return uds switch
        {
            [0x19, 1, var mask] => DtcCount(mask),
            [0x19, 2, var mask] => DtcList(mask),
            [0x19, var report] => DtcInformation((DtcReport)report),
            [0x19, 0x17, var mask, var memory] => DtcUserMemory(mask, memory),
            [0x19, 4 or 6, var a, var b, var c, var record] =>
                DtcRecord((uint)(a << 16 | b << 8 | c), record, uds[1] == 6),
            [0x19, 0x18 or 0x19, var a, var b, var c, var record, var memory] =>
                DtcRecord((uint)(a << 16 | b << 8 | c), record, uds[1] == 0x19, memory),
            [0x24, var hi, var lo] => Scaling((ushort)((hi << 8) | lo)),
            [0x3e, 0] => TesterPresent(),
            [0x3e, 0x80] => TesterPresent(true),
            [0x10, 1] => Session(false),
            [0x10, 3] => Session(true),
            [0x14, 0xff, 0xff, 0xff] => ClearFaults(),
            _ => throw new InvalidDataException("Unsupported recorded operation.")
        };
    }

    public static ReadRequest TesterPresent(bool suppress = false) => new([0x3e, suppress ? (byte)0x80 : (byte)0]);
    public static ReadRequest Session(bool extended) => new([0x10, extended ? (byte)3 : (byte)1]);
    // rc.10: the only request that is not a read. The guard passes it in an operation marked Clearing only.
    public static ReadRequest ClearFaults() => new([0x14, 0xff, 0xff, 0xff]);
    public static ReadRequest DtcCount(byte mask) => new([0x19, 1, mask]);
    public enum DtcReport : byte { SnapshotIdentifiers = 3, Supported = 10, FirstFailed = 11, FirstConfirmed = 12, LatestFailed = 13, LatestConfirmed = 14, Counters = 20, Permanent = 21 }
    public static ReadRequest DtcInformation(DtcReport report)
    {
        if (!Enum.IsDefined(report)) throw new ArgumentOutOfRangeException(nameof(report));
        return new([0x19, (byte)report]);
    }
    public static ReadRequest DtcUserMemory(byte mask, byte memory) => new([0x19, 0x17, mask, memory]);
    public static ReadRequest DtcRecord(uint code, byte record, bool extendedData, byte? memory = null)
    {
        if (code > 0xffffff) throw new ArgumentOutOfRangeException(nameof(code));
        byte sub = memory.HasValue ? (extendedData ? (byte)0x19 : (byte)0x18) : (extendedData ? (byte)6 : (byte)4);
        byte[] body = [0x19, sub, (byte)(code >> 16), (byte)(code >> 8), (byte)code, record];
        return new(memory.HasValue ? [.. body, memory.Value] : body);
    }
    public static ReadRequest DtcList(byte statusMask = 0xff) => new([0x19, 2, statusMask]);
}
