using System.Buffers.Binary;
using System.IO;
using System.Text.Json;
using StrongholdAssistant.Host;
using Xunit;

namespace StrongholdAssistant.Tests;

public sealed class BattleStreamTests
{
    private readonly BattleStream _stream = new();
    private readonly List<BattleFrame> _frames = [];

    private static byte[] Header(uint length, uint msg)
    {
        var bytes = new byte[8];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, length);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(4), msg);
        return bytes;
    }

    private static byte[] Frame(uint msg, params byte[] data) => [.. Header((uint)data.Length, msg), .. data];

    [Fact]
    public void KeepsIndependentDirectionsAndUsesCompletionTime()
    {
        byte[] a = Frame(300, 4, 8, 15);
        byte[] b = Frame(327, 16, 23, 42);
        _stream.Push(0, true, 0, [], _frames);
        _stream.Push(1, true, 7, a[..3], _frames);
        _stream.Push(2, false, 7, b[..9], _frames);
        _stream.Push(3, true, 10, a[3..10], _frames);
        Assert.Empty(_frames);
        _stream.Push(4, false, 16, b[9..], _frames);
        _stream.Push(5, true, 17, a[10..], _frames);
        Assert.Equal("""[{"t":4,"dir":"c2s","msg":327,"data":"EBcq"},{"t":5,"dir":"s2c","msg":300,"data":"BAgP"}]""",
            JsonSerializer.Serialize(_frames));
    }

    [Fact]
    public void SkipsEntireUnlistedFramesAndOppositeDirection()
    {
        uint[] messages = [300, 302, 306, 327, 328, 341, 354, 379, 380, uint.MaxValue];
        byte[] data = [.. Frame(123, Frame(300, 9)), .. messages.SelectMany(id => Frame(id, 1)), .. Frame(0, Frame(341))];
        _stream.Push(1, true, 0, data, _frames);
        _stream.Push(2, false, 0, data, _frames);
        Assert.Equal(new[] { 300, 302, 306, 328, 354, 379, 327, 341 }, _frames.Select(f => f.msg));
        Assert.All(_frames, frame => Assert.Equal(new byte[] { 1 }, frame.data));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(327)]
    [InlineData(999)]
    public void SkipsEmptyUnlistedFrameAtStart(int msg)
    {
        byte[] bytes = [.. Frame((uint)msg), .. Frame(300, 2)];
        for (int i = 0; i < bytes.Length; i++)
            _stream.Push(i, true, (uint)i, bytes.AsSpan(i, 1), _frames);
        Assert.Equal(300, Assert.Single(_frames).msg);
    }

    [Fact]
    public void SkipsEmptyAndNestedUnlistedFramesAtEverySplit()
    {
        byte[] bytes = [.. Frame(300), .. Frame(123, Frame(327, 9)), .. Frame(341, 7)];
        for (int split = 0; split <= bytes.Length; split++)
        {
            List<BattleFrame> result = [];
            var stream = new BattleStream();
            stream.Push(1, false, 0, bytes.AsSpan(0, split), result);
            stream.Push(2, false, (uint)split, bytes.AsSpan(split), result);
            var frame = Assert.Single(result);
            Assert.Equal(341, frame.msg);
            Assert.Equal(new byte[] { 7 }, frame.data);
        }
    }

    [Fact]
    public void HandlesReorderingOverlapRetransmissionAndWrap()
    {
        byte[] data = [.. Frame(302, 10, 20, 30, 40), .. Frame(306, 1, 2)];
        const uint start = uint.MaxValue - 6;
        void Send(long t, int offset, int end) =>
            _stream.Push(t, true, unchecked(start + (uint)offset), data[offset..end], _frames);

        Send(1, 0, 4);
        Send(2, 15, 19);
        Send(3, 15, data.Length);
        Send(4, 9, 17);
        Send(5, 10, 13);
        Send(6, 9, 17);
        Assert.Empty(_frames);
        Send(7, 2, 11);
        Send(8, 0, data.Length);
        Assert.Equal(new[] { 302, 306 }, _frames.Select(f => f.msg));
        Assert.All(_frames, f => Assert.Equal(7, f.t));
        Assert.Equal(data[8..12], _frames[0].data);
        Assert.Equal(data[20..], _frames[1].data);
    }

    [Fact]
    public void CanPrependMissingStartOfFirstHeader()
    {
        byte[] frame = Frame(341, 3, 4);
        _stream.Push(1, false, 5, frame[5..], _frames);
        _stream.Push(2, false, 0, frame[..6], _frames);
        Assert.Equal(frame[8..], Assert.Single(_frames).data);
    }

    [Fact]
    public void ReacquiresAfterPartialFirstFrameAndMisleadingBytes()
    {
        byte[] prefix = [0xEF, 0xFD, 0xFF, .. Frame(300, 1), .. Enumerable.Repeat((byte)0xFF, 9)];
        byte[] good = Frame(354, 2, 3);
        byte[] next = Frame(379);
        byte[] bytes = [.. prefix, .. good, .. next];
        int split = prefix.Length + 5;
        _stream.Push(1, true, 0, bytes[..split], _frames);
        _stream.Push(2, true, (uint)split, bytes[split..^4], _frames);
        Assert.Empty(_frames);
        _stream.Push(3, true, (uint)(bytes.Length - 4), bytes[^4..], _frames);
        Assert.Equal(new[] { 354, 379 }, _frames.Select(f => f.msg));
    }

    [Fact]
    public void AcceptsWholeFrameAtEndOfTruncatedSegment()
    {
        byte[] data = [0xFF, 0xEF, 0xFF, .. Frame(327, 1), .. Frame(300, 2)];
        _stream.Push(1, true, 0, data, _frames);
        Assert.Equal(300, Assert.Single(_frames).msg);
    }

    [Fact]
    public void SkipsCompleteUnknownFrameWithLargeIdAfterTruncatedStart()
    {
        byte[] bytes = [0xFF, 0xFE, .. Frame(uint.MaxValue, Frame(300, 1)), .. Frame(302, 2)];
        _stream.Push(1, true, 0, bytes, _frames);
        Assert.Equal(302, Assert.Single(_frames).msg);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReacquiresAfterZeroPaddingOfDifferentLengths(bool split)
    {
        for (int n = 1; n < 24; n++)
        {
            List<BattleFrame> result = [];
            var stream = new BattleStream();
            byte[] first = [.. new byte[n], .. Frame(300, 2)];
            byte[] next = Frame(302, 3);
            if (split)
            {
                stream.Push(1, true, 0, first, result);
                Assert.Equal(300, Assert.Single(result).msg);
                stream.Push(2, true, (uint)first.Length, next, result);
            }
            else stream.Push(1, true, 0, [.. first, .. next], result);
            Assert.Equal(new[] { 300, 302 }, result.Select(f => f.msg));
        }
    }

    [Fact]
    public void DoesNotResyncInsideUnlistedFrame()
    {
        byte[] bytes = [0xFF, 0xFE, 0xFF, .. Frame(123, Frame(300, 1)), .. Frame(302, 2)];
        for (int split = 0; split < bytes.Length; split++)
        {
            List<BattleFrame> result = [];
            var stream = new BattleStream();
            stream.Push(1, true, 0, bytes[..split], result);
            stream.Push(2, true, (uint)split, bytes[split..], result);
            Assert.Equal(302, Assert.Single(result).msg);
        }
    }

    [Fact]
    public void KeepsUnlistedBodyOpaqueAcrossReads()
    {
        byte[] data = [.. Frame(123, [.. Frame(300, 1), .. Frame(302, 2), 3]), .. Frame(379)];
        _stream.Push(1, true, 0, data[..^9], _frames);
        Assert.Empty(_frames);
        _stream.Push(2, true, (uint)data.Length - 9, data[^9..], _frames);
        Assert.Equal(379, Assert.Single(_frames).msg);
    }

    [Fact]
    public void ReacquiresAtEveryCutOfFirstFrame()
    {
        byte[] first = Frame(328, 17, 22, 11, 4);
        for (int cut = 1; cut < first.Length; cut++)
        {
            List<BattleFrame> result = [];
            byte[] bytes = [.. first[cut..], .. Frame(300, 2), .. Frame(302, 3)];
            var stream = new BattleStream();
            for (int i = 0; i < bytes.Length; i++)
                stream.Push(i, true, (uint)i, bytes.AsSpan(i, 1), result);
            Assert.Equal(new[] { 300, 302 }, result.Select(f => f.msg));
        }
    }

    [Fact]
    public void CopiesBufferedAndPublishedData()
    {
        byte[] data = Frame(328, 3, 2, 1);
        _stream.Push(1, true, 0, data[..1], _frames);
        _stream.Push(2, true, 6, data.AsSpan(6), _frames);
        data.AsSpan(6).Clear();
        _stream.Push(3, true, 1, data.AsSpan(1, 5), _frames);
        _stream.Push(4, true, (uint)data.Length, Frame(302, 4, 5, 6), _frames);
        Assert.Equal(new byte[] { 3, 2, 1 }, _frames[0].data);
    }

    [Fact]
    public void AcceptsMaximumBodyAcrossBufferBoundariesAndRejectsLarger()
    {
        byte[] body = new byte[65536];
        body[^1] = 7;
        byte[] data = [.. Frame(379, body), .. Frame(379, body), .. Frame(379, body)];
        _stream.Push(1, true, 0, data, _frames);
        Assert.Equal(3, _frames.Count);
        Assert.All(_frames, f => Assert.Equal(body, f.data));
        Assert.Throws<InvalidDataException>(() => _stream.Push(2, true, (uint)data.Length, Header(65537, 999), _frames));
        Assert.Throws<InvalidDataException>(() => _stream.Push(3, false, 0, Header(65537, 341), _frames));
    }

    [Fact]
    public void LimitsPendingSegmentsButIgnoresDuplicates()
    {
        _stream.Push(0, true, 0, [0], _frames);
        for (uint i = 2; i < 98; i++)
            _stream.Push(1, true, i, [0], _frames);
        _stream.Push(2, true, 97, [0], _frames);
        Assert.Throws<InvalidDataException>(() => _stream.Push(3, true, 98, [0], _frames));
        Assert.Empty(_frames);
    }

    [Fact]
    public void RejectsExcessBytesAmbiguousSequenceAndUnrecoverableGaps()
    {
        const int max = 512 * 1024;
        _stream.Push(0, true, 0, [0], _frames);
        _stream.Push(1, true, 2, new byte[max - 2], _frames);
        Assert.Throws<InvalidDataException>(() => _stream.Push(2, true, max, new byte[3], _frames));
        Assert.Throws<InvalidDataException>(() => new BattleStream().Push(1, true, 0, new byte[max + 1], _frames));
        foreach (uint seq in new uint[] { max + 2, 0x80000001 })
        {
            var stream = new BattleStream();
            stream.Push(0, false, 0, [0], _frames);
            Assert.Throws<InvalidDataException>(() => stream.Push(1, false, seq, [0], _frames));
        }
        byte[] noise = new byte[65536 + 16];
        Array.Fill(noise, (byte)0xFF);
        Assert.Throws<InvalidDataException>(() => new BattleStream().Push(1, false, 0, noise, _frames));
        Assert.Empty(_frames);
    }
}
