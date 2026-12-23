using System.Buffers.Binary;
using StrongholdAssistant.Host;

namespace StrongholdAssistant.Tests;

public class BattleConnectionTests
{
    private static readonly BattleConnection Game = new(0x0100000a, 52000, 0x0200000a, 6100);

    [Fact]
    public void OnlyOneBattleConnectionOfTheGameIsEligible()
    {
        byte[] rows = new byte[52];
        rows[0] = 2;
        var first = rows.AsSpan(4, 24);
        first[0] = 5;
        BinaryPrimitives.WriteUInt32LittleEndian(first[4..], Game.Local);
        BinaryPrimitives.WriteUInt16BigEndian(first[8..], Game.LocalPort);
        BinaryPrimitives.WriteUInt32LittleEndian(first[12..], Game.Remote);
        BinaryPrimitives.WriteUInt16BigEndian(first[16..], Game.RemotePort);
        first[20] = 17;
        first.CopyTo(rows.AsSpan(28));
        Assert.Null(BattleConnection.Select(rows, 17));
        rows[48] = 18;
        Assert.Equal(Game, BattleConnection.Select(rows, 17));
        Assert.Null(BattleConnection.Select(rows, 19));
        first[0] = 8;
        Assert.Null(BattleConnection.Select(rows, 17));
        first[0] = 3;
        Assert.Equal(Game, BattleConnection.Select(rows, 17));
        BinaryPrimitives.WriteUInt16BigEndian(first[16..], 6110);
        Assert.Null(BattleConnection.Select(rows, 17));
    }

    [Fact]
    public void OnlyExactEndpointsWithCompletePayloadReachDecoder()
    {
        byte[] packet = new byte[14 + 49];
        packet[12] = 8;
        var ip = packet.AsSpan(14);
        ip[0] = 0x45;
        ip[3] = 49;
        ip[9] = 6;
        BinaryPrimitives.WriteUInt32LittleEndian(ip[12..], Game.Remote);
        BinaryPrimitives.WriteUInt32LittleEndian(ip[16..], Game.Local);
        BinaryPrimitives.WriteUInt16BigEndian(ip[20..], Game.RemotePort);
        BinaryPrimitives.WriteUInt16BigEndian(ip[22..], Game.LocalPort);
        ip[32] = 0x50;
        ip[43] = 1;
        BinaryPrimitives.WriteInt32BigEndian(ip[44..], 302);
        ip[48] = 42;
        List<BattleFrame> frames = [];
        foreach (var index in new[] { 3, 6, 9, 12, 16, 20, 22, 32 })
        {
            ip[index] ^= 0x20;
            Game.Accept(packet, 1, new(), frames);
            ip[index] ^= 0x20;
        }
        Game.Accept(packet.AsSpan(0, packet.Length - 1), 1, new(), frames);
        Assert.Empty(frames);
        var stream = new BattleStream();
        Game.Accept(packet, 2, stream, frames);
        Game.Accept(ip, 3, stream, frames);
        var frame = Assert.Single(frames);
        Assert.Equal((2L, "s2c", 302, (byte)42), (frame.t, frame.dir, frame.msg, frame.data.Single()));
    }
}
