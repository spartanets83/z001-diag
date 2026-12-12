using System.Buffers.Binary;
using System.Net;
using Z001Diag.Protocols;

namespace Z001Diag.Storage;

public static class PcapExport
{
    public static void Write(TraceFile trace, Stream destination)
    {
        using BinaryWriter output = new(destination, System.Text.Encoding.UTF8, true);
        void Block(uint type, Action<BinaryWriter> payload)
        {
            using MemoryStream data = new();
            using var body = new BinaryWriter(data);
            payload(body);
            while (data.Length % 4 != 0) body.Write((byte)0);
            uint length = checked((uint)data.Length + 12);
            output.Write(type); output.Write(length); output.Write(data.ToArray()); output.Write(length);
        }
        Block(0x0a0d0d0a, w => { w.Write(0x1a2b3c4d); w.Write((ushort)1); w.Write((ushort)0); w.Write(-1L); });
        Block(1, w => { w.Write((ushort)101); w.Write((ushort)0); w.Write(65535); });
        uint[] seq = [1, 1];
        foreach (var row in trace.Records.Where(r => (string?)r["kind"] == "frame"))
        {
            var message = TraceFile.Decode(row).Encode();
            bool tx = (string?)row["dir"] == "tx", udp = (string?)row["ch"] == "udp";
            int index = tx ? 0 : 1;
            var local = IPAddress.Parse((string)trace.Header["adapter"]!).GetAddressBytes();
            var peer = IPAddress.Parse((string)row["peer"]!).GetAddressBytes();
            int header = udp ? 8 : 20;
            byte[] packet = new byte[20 + header + message.Length];
            void U16(int offset, int value) => BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(offset), checked((ushort)value));
            packet[0] = 0x45; U16(2, packet.Length); packet[8] = 64; packet[9] = udp ? (byte)17 : (byte)6;
            (tx ? local : peer).CopyTo(packet, 12); (tx ? peer : local).CopyTo(packet, 16);
            U16(20, tx ? 49152 : (int)row["port"]!); U16(22, tx ? (int)row["port"]! : 49152);
            if (udp) U16(24, 8 + message.Length);
            else
            {
                BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(24), seq[index]);
                BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(28), seq[1 - index]);
                packet[32] = 0x50; packet[33] = 0x18; U16(34, 65535);
                seq[index] += (uint)message.Length;
            }
            message.CopyTo(packet, 20 + header);
            U16(10, Checksum(packet.AsSpan(0, 20)));
            byte[] pseudo = new byte[12 + header + message.Length];
            packet.AsSpan(12, 8).CopyTo(pseudo); pseudo[9] = packet[9];
            BinaryPrimitives.WriteUInt16BigEndian(pseudo.AsSpan(10), (ushort)(header + message.Length));
            packet.AsSpan(20).CopyTo(pseudo.AsSpan(12)); U16(udp ? 26 : 36, Checksum(pseudo));
            long timestamp = (DateTimeOffset.Parse((string)row["t"]!, System.Globalization.CultureInfo.InvariantCulture) - DateTimeOffset.UnixEpoch).Ticks / 10;
            Block(6, w => { w.Write(0); w.Write((uint)(timestamp >> 32)); w.Write((uint)timestamp); w.Write(packet.Length); w.Write(packet.Length); w.Write(packet); });
        }
    }

    private static ushort Checksum(ReadOnlySpan<byte> data)
    {
        uint sum = 0;
        for (int i = 0; i < data.Length; i += 2) sum += (uint)(data[i] << 8 | (i + 1 < data.Length ? data[i + 1] : 0));
        while (sum > 65535) sum = (sum & 65535) + (sum >> 16);
        return (ushort)~sum;
    }
}
