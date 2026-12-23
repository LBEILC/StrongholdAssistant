using System.Buffers.Binary;
using System.IO;

namespace StrongholdAssistant.Host;

internal sealed record BattleFrame(long t, string dir, int msg, byte[] data);

/// <summary>每条连接独占一个实例。只接收载荷，遇到不可恢复的缺口由调用方清退整条连接。</summary>
internal sealed class BattleStream
{
    private readonly Direction _server = new(true);
    private readonly Direction _client = new(false);

    public void Push(long t, bool fromServer, uint seq, ReadOnlySpan<byte> payload, List<BattleFrame> output)
    {
        if (!payload.IsEmpty)
            (fromServer ? _server : _client).Push(t, seq, payload, output);
    }

    private sealed class Direction(bool fromServer)
    {
        private const int Header = 8;
        private const int MaxBody = 65536;
        private const int MaxFrame = Header + MaxBody;
        private const int MaxPending = 96;
        private const int MaxBytes = 512 * 1024;

        private readonly List<(uint Seq, byte[] Data)> _pending = [];
        private int _pendingBytes;
        private uint? _next;

        // 接入时最多跨过一个残帧，再保留一个候选帧和用于验证边界的下一帧头。
        private readonly byte[] _buffer = new byte[MaxFrame * 2 + Header];
        private int _count;
        private int _scan;
        private bool _aligned;

        public void Push(long t, uint seq, ReadOnlySpan<byte> payload, List<BattleFrame> output)
        {
            _next ??= seq;
            // 在有界窗口中用带符号的差值比较序号，跨过 uint 的零点时顺序不变。
            int offset = unchecked((int)(seq - _next.Value));
            if (offset == int.MinValue || offset > MaxBytes || payload.Length > MaxBytes)
                throw new InvalidDataException("对局数据段超出重排窗口。");
            if (offset > 0)
            {
                Queue(seq, offset, payload);
                return;
            }

            // 首帧的后半段可能先到。还未确认边界时，允许紧邻的前段补齐帧头。
            if (!_aligned && offset < -_count && offset + payload.Length >= -_count)
            {
                int prefix = -offset - _count;
                if (-offset > _buffer.Length)
                    throw new InvalidDataException("对局首帧超出缓冲上限。");
                _buffer.AsSpan(0, _count).CopyTo(_buffer.AsSpan(prefix));
                payload[..prefix].CopyTo(_buffer);
                _count += prefix;
                _scan = 0;
                Slice(t, output);
            }
            if (-offset >= payload.Length) return;
            Append(t, payload[(-offset)..], output);
            while (_pending.Count > 0)
            {
                var part = _pending[0];
                int past = unchecked((int)(_next.Value - part.Seq));
                if (past < 0) break;
                _pending.RemoveAt(0);
                _pendingBytes -= part.Data.Length;
                if (past < part.Data.Length)
                    Append(t, part.Data.AsSpan(past), output);
            }
        }

        private void Queue(uint seq, int offset, ReadOnlySpan<byte> payload)
        {
            int index = 0;
            while (index < _pending.Count)
            {
                var part = _pending[index];
                int start = unchecked((int)(part.Seq - _next!.Value));
                if (start > offset) break;
                if (start + part.Data.Length >= offset + payload.Length) return;
                if (start == offset)
                {
                    _pendingBytes -= part.Data.Length;
                    _pending.RemoveAt(index);
                    break;
                }
                index++;
            }
            if (_pending.Count >= MaxPending || _pendingBytes + payload.Length > MaxBytes)
                throw new InvalidDataException("对局数据缺口未补齐，待排数据超限。");
            _pending.Insert(index, (seq, payload.ToArray()));
            _pendingBytes += payload.Length;
        }

        private void Append(long t, ReadOnlySpan<byte> data, List<BattleFrame> output)
        {
            _next = unchecked(_next!.Value + (uint)data.Length);
            while (!data.IsEmpty)
            {
                int take = Math.Min(data.Length, _buffer.Length - _count);
                data[..take].CopyTo(_buffer.AsSpan(_count));
                _count += take;
                data = data[take..];
                Slice(t, output);
            }
        }

        private bool Wanted(uint msg) => fromServer
            ? msg is 300 or 302 or 306 or 328 or 354 or 379
            : msg is 327 or 341;

        private static uint Read(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt32BigEndian(bytes);

        private void Slice(long t, List<BattleFrame> output)
        {
            ReadOnlySpan<byte> bytes = _buffer.AsSpan(0, _count);
            if (!_aligned)
            {
                if (!FindBoundary(bytes)) return;
                bytes = bytes[_scan..];
                _aligned = true;
            }
            while (bytes.Length >= Header)
            {
                uint length = Read(bytes);
                if (length > MaxBody)
                    throw new InvalidDataException("对局帧长度超限。");
                int end = Header + (int)length;
                if (bytes.Length < end) break;
                uint msg = Read(bytes[4..]);
                if (Wanted(msg))
                    output.Add(new(t, fromServer ? "s2c" : "c2s", (int)msg, bytes[Header..end].ToArray()));
                bytes = bytes[end..];
            }
            if (bytes.Length != _count)
            {
                bytes.CopyTo(_buffer);
                _count = bytes.Length;
            }
        }

        private bool FindBoundary(ReadOnlySpan<byte> bytes)
        {
            if (bytes.Length < Header) return false;
            // 按声明长度整帧跳过完整的无关消息。单独的零长度不足以对齐。
            uint first = Read(bytes);
            bool uncertain = first is > 0 and <= MaxBody;
            if (Wanted(Read(bytes[4..])) || (uncertain && bytes.Length >= Header + first))
            {
                _scan = 0;
                return true;
            }

            // 中途接入时要求完整落在段尾或与下一帧头吻合，无关帧也按整帧跨过。
            // 本方向尚未完整的候选保留到下次，已排除的前缀不再扫描。
            for (; _scan <= MaxFrame; _scan++)
            {
                var candidate = bytes[_scan..];
                if (candidate.Length < Header) return false;
                uint length = Read(candidate);
                if (length > MaxBody) continue;
                int end = Header + (int)length;
                uint id = Read(candidate[4..]);
                if (!Wanted(id))
                {
                    // 消息号高两字节为零时先等齐，避免把无关帧的内容当作新帧。
                    bool plausibleId = id is > 0 and <= ushort.MaxValue;
                    if (plausibleId && candidate.Length < end) return false;
                    if (uncertain || candidate.Length < end) continue;
                    if (length == 0)
                    {
                        // 空的无关帧可能是补零，要求前后两个消息号都可信。
                        if (!plausibleId) continue;
                        if (candidate.Length < 2 * Header) return TryAlignAfterPadding(candidate);
                        if (Read(candidate[(Header + 4)..]) > ushort.MaxValue) continue;
                    }
                }
                if (!uncertain && candidate.Length == end) return true;
                if (candidate.Length < end + Header) return false;
                uint next = Read(candidate[end..]);
                uint msg = Read(candidate[(end + 4)..]);
                if (next > MaxBody || msg == 0) continue;
                // 残帧也可能拼出合法的长度。要推翻这个尚未收齐的起点，须连续两帧都能确认。
                if (!uncertain) return true;
                if (!Wanted(msg)) continue;
                return candidate.Length >= end + Header + next;
            }
            throw new InvalidDataException("无法定位完整的对局帧。");
        }

        // 下一帧头还不齐时，只接受去掉前导零后恰好完整的目标帧。
        private bool TryAlignAfterPadding(ReadOnlySpan<byte> bytes)
        {
            for (int i = 1; i + Header <= bytes.Length && bytes[i - 1] == 0; i++)
            {
                if (Read(bytes[i..]) != bytes.Length - i - Header || !Wanted(Read(bytes[(i + 4)..]))) continue;
                _scan += i;
                return true;
            }
            return false;
        }
    }
}
