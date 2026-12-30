using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace StrongholdAssistant.Host;

// 只接受当前 PC 游戏窗口所属的唯一战斗连接。地址按 Windows IPv4 表的原始字节保存。
internal readonly record struct BattleConnection(uint Local, ushort LocalPort, uint Remote, ushort RemotePort)
{
    [DllImport("iphlpapi.dll")]
    private static extern uint GetExtendedTcpTable([Out] byte[]? table, ref int size, bool order, int family, int kind, uint reserved);

    public static BattleConnection? Find(uint game)
    {
        if (game == 0) return null;
        int size = 0;
        const int ipv4 = 2, ownerPidConnections = 4;
        // 系统连接数会在两次调用之间变化。为新行预留空间，避免无关连接导致本局清退。
        uint code = GetExtendedTcpTable(null, ref size, false, ipv4, ownerPidConnections, 0);
        if (code != 122) throw new System.ComponentModel.Win32Exception((int)code);
        size += 24 * 64;
        byte[] table = new byte[size];
        code = GetExtendedTcpTable(table, ref size, false, ipv4, ownerPidConnections, 0);
        if (code != 0) throw new System.ComponentModel.Win32Exception((int)code);
        return Select(table, game);
    }

    internal static BattleConnection? Select(ReadOnlySpan<byte> table, uint game)
    {
        BattleConnection? found = null;
        int count = BinaryPrimitives.ReadInt32LittleEndian(table);
        for (int i = 0; i < count; ++i)
        {
            var row = table.Slice(4 + i * 24, 24);
            if (BinaryPrimitives.ReadUInt32LittleEndian(row[20..]) != game ||
                BinaryPrimitives.ReadUInt32LittleEndian(row) is not (3 or 5)) continue; // SYN_SENT、ESTABLISHED
            var port = BinaryPrimitives.ReadUInt16BigEndian(row[16..]);
            if (port is < 6100 or > 6109) continue;
            if (found.HasValue) return null;
            found = new(BinaryPrimitives.ReadUInt32LittleEndian(row[4..]), BinaryPrimitives.ReadUInt16BigEndian(row[8..]),
                BinaryPrimitives.ReadUInt32LittleEndian(row[12..]), port);
        }
        return found;
    }

    // 系统可能从不同网络层报告同一段。仅接收完整的 IPv4 TCP 数据，不推断缺失的分片。
    public void Accept(ReadOnlySpan<byte> packet, long time, BattleStream stream, List<BattleFrame> frames)
    {
        if (packet.Length < 40) return;
        if (packet[12] == 8 && packet[13] == 0 && packet[14] >> 4 == 4) packet = packet[14..];
        else if (packet[12] == 0x81 && packet[13] == 0 && packet[16] == 8 && packet[17] == 0) packet = packet[18..];
        if (packet.Length < 40 || packet[0] >> 4 != 4 || packet[9] != 6 ||
            (BinaryPrimitives.ReadUInt16BigEndian(packet[6..]) & 0x3fff) != 0) return;
        int offset = (packet[0] & 15) * 4, end = BinaryPrimitives.ReadUInt16BigEndian(packet[2..]);
        if (offset < 20 || end > packet.Length || end < offset + 20) return;
        var tcp = packet[offset..end];
        int data = (tcp[12] >> 4) * 4;
        if (data < 20 || data >= tcp.Length) return;
        uint src = BinaryPrimitives.ReadUInt32LittleEndian(packet[12..]), dst = BinaryPrimitives.ReadUInt32LittleEndian(packet[16..]);
        ushort sport = BinaryPrimitives.ReadUInt16BigEndian(tcp), dport = BinaryPrimitives.ReadUInt16BigEndian(tcp[2..]);
        bool incoming = src == Remote && dst == Local && sport == RemotePort && dport == LocalPort;
        if (!incoming && !(src == Local && dst == Remote && sport == LocalPort && dport == RemotePort)) return;
        var seq = BinaryPrimitives.ReadUInt32BigEndian(tcp[4..]);
        stream.Push(time, incoming, (tcp[13] & 2) != 0 ? unchecked(seq + 1) : seq, tcp[data..], frames);
    }
}
