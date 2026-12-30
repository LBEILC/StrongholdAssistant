using System.Runtime.InteropServices;

namespace StrongholdAssistant.Host;

// Windows Packet Monitor 独立会话。只为已经核实的游戏连接添加双向约束，不更改系统默认会话。
// 接口与布局见 https://learn.microsoft.com/windows/win32/pktmon/pktmon-reference
internal sealed class BattleMonitor : IDisposable
{
    private const string Api = "PktMonApi.dll";
    private nint _handle, _session, _stream;
    private readonly DataCallback _onData;
    private readonly BattleConnection _connection;
    private readonly object _gate = new();
    private readonly BattleStream _decoder = new();
    private readonly List<BattleFrame> _frames = [];
    private int _bytes;
    private bool _lost;

    [StructLayout(LayoutKind.Explicit, Size = 216)]
    private struct Filter
    {
        // 64 个宽字符的名字，后面是协议约束的位图和字段。
        [FieldOffset(0)] public ushort Name;
        [FieldOffset(128)] public uint Present;
        [FieldOffset(150)] public byte Protocol;
        [FieldOffset(152)] public uint Source;
        [FieldOffset(168)] public uint Destination;
        [FieldOffset(186)] public ushort SourcePort;
        [FieldOffset(188)] public ushort DestinationPort;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Config
    {
        public nint Context, EventCallback, DataCallback;
        public ushort Multiplier, Truncation;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Descriptor
    {
        public nint Data;
        public uint Size, MetadataOffset, Offset, Length, MissedWrites, MissedReads;
    }

    private delegate void DataCallback(nint context, in Descriptor data);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Api)] private static extern int PacketMonitorInitialize(uint version, nint reserved, out nint handle);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Api, CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int PacketMonitorCreateLiveSession(nint handle, string name, out nint session);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Api)] private static extern int PacketMonitorAddCaptureConstraint(nint session, in Filter filter);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Api)] private static extern int PacketMonitorCreateRealtimeStream(nint handle, in Config config, out nint stream);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Api)] private static extern int PacketMonitorAttachOutputToSession(nint session, nint stream);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Api)] private static extern int PacketMonitorSetSessionActive(nint session, byte active);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Api)] private static extern void PacketMonitorCloseRealtimeStream(nint stream);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Api)] private static extern void PacketMonitorCloseSessionHandle(nint session);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Api)] private static extern void PacketMonitorUninitialize(nint handle);

    public BattleMonitor(BattleConnection game)
    {
        _onData = Receive;
        _connection = game;
        try
        {
            Check(PacketMonitorInitialize(0x10000, 0, out _handle));
            Check(PacketMonitorCreateLiveSession(_handle, "StrongholdAssistant-" + Guid.NewGuid().ToString("N"), out _session));
            Add('A', game.Local, game.Remote, game.LocalPort, game.RemotePort);
            Add('B', game.Remote, game.Local, game.RemotePort, game.LocalPort);
            var config = new Config { DataCallback = Marshal.GetFunctionPointerForDelegate(_onData), Multiplier = 4, Truncation = 9000 };
            Check(PacketMonitorCreateRealtimeStream(_handle, in config, out _stream));
            Check(PacketMonitorAttachOutputToSession(_session, _stream));
            Check(PacketMonitorSetSessionActive(_session, 1));
        }
        catch { Dispose(); throw; }
    }

    private static void Check(int hr)
    {
        if (hr != 0) throw new COMException("系统无法启动对局监听。", hr);
    }

    private void Add(char name, uint from, uint to, ushort port, ushort peer)
    {
        var filter = new Filter
        {
            Name = name, Present = (1 << 5) | (1 << 6) | (1 << 7) | (1 << 11) | (1 << 12),
            Protocol = 6, Source = from, Destination = to, SourcePort = port, DestinationPort = peer
        };
        Check(PacketMonitorAddCaptureConstraint(_session, in filter));
    }

    private void Receive(nint context, in Descriptor data)
    {
        lock (_gate)
        {
            if (_lost) return;
            try
            {
                if (data.MissedReads != 0 || data.MissedWrites != 0) { _lost = true; return; }
                if (data.Data == 0 || data.Length is < 40 or > 9000 || data.Size < data.Length ||
                    data.Offset > data.Size - data.Length || data.Offset > int.MaxValue) return;
                byte[] packet = new byte[data.Length];
                Marshal.Copy(data.Data + (int)data.Offset, packet, 0, packet.Length);
                int first = _frames.Count;
                _connection.Accept(packet, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), _decoder, _frames);
                for (int i = first; i < _frames.Count; ++i) _bytes += _frames[i].data.Length;
                if (_bytes > 512 * 1024 || _frames.Count > 512) _lost = true;
            }
            catch { _lost = true; } // 不允许托管异常穿过原生回调边界。
        }
    }

    public BattleFrame[] Drain()
    {
        lock (_gate)
        {
            if (_lost) throw new InvalidDataException();
            var batch = _frames.ToArray();
            _frames.Clear();
            _bytes = 0;
            return batch;
        }
    }

    public void Dispose()
    {
        if (_session != 0) PacketMonitorSetSessionActive(_session, 0);
        if (_stream != 0) { PacketMonitorCloseRealtimeStream(_stream); _stream = 0; }
        if (_session != 0) { PacketMonitorCloseSessionHandle(_session); _session = 0; }
        if (_handle != 0) { PacketMonitorUninitialize(_handle); _handle = 0; }
        GC.KeepAlive(_onData);
    }
}
