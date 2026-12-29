using OpenCim.Secs.Connector;

namespace OpenCim.Secs.Connector.Tests.TestSupport;

/// <summary>记录型追踪 Sink；可限制容量模拟「队列打满即丢弃」（需求 TR-2 / 用例 36）。</summary>
public sealed class RecordingTraceSink : IConnectorTraceSink
{
    private readonly List<ConnectorTraceRecord> _records = [];

    /// <summary>下游 Sink（可选）。</summary>
    public IConnectorTraceSink? Inner { get; set; }

    /// <summary>最多保留的记录数；超过后丢弃并计数（默认不限）。</summary>
    public int Capacity { get; set; } = int.MaxValue;

    private int _calls;
    private int _dropped;

    /// <summary>收到的调用次数（含被丢弃的）。</summary>
    public int Calls => Volatile.Read(ref _calls);

    /// <summary>因容量不足被丢弃的记录数。</summary>
    public int Dropped => Volatile.Read(ref _dropped);

    /// <summary>当前已记录内容（快照）。</summary>
    public IReadOnlyList<ConnectorTraceRecord> Records
    {
        get
        {
            lock (_records)
            {
                return _records.ToArray();
            }
        }
    }

    /// <inheritdoc />
    public void OnTrace(in ConnectorTraceRecord record)
    {
        Interlocked.Increment(ref _calls);
        var keep = false;
        lock (_records)
        {
            if (_records.Count < Capacity)
            {
                _records.Add(record);
                keep = true;
            }
        }

        if (!keep)
        {
            Interlocked.Increment(ref _dropped);
            return;
        }

        Inner?.OnTrace(in record);
    }

    /// <summary>清空记录与计数。</summary>
    public void Reset()
    {
        lock (_records)
        {
            _records.Clear();
        }

        Volatile.Write(ref _calls, 0);
        Volatile.Write(ref _dropped, 0);
    }
}

/// <summary>记录型设备号释放钩子（需求 G9：用于断言释放早于 TcpDisconnected）。</summary>
public sealed class RecordingDeviceLease : IConnectorDeviceLease
{
    private readonly List<(long ConnId, ushort DeviceId)> _releases = [];

    /// <summary>释放时的回调（用于把顺序写入共享顺序表）。</summary>
    public Action<long, ushort>? OnRelease { get; set; }

    /// <summary>已发生的释放（快照）。</summary>
    public IReadOnlyList<(long ConnId, ushort DeviceId)> Releases
    {
        get
        {
            lock (_releases)
            {
                return _releases.ToArray();
            }
        }
    }

    /// <inheritdoc />
    public void Release(long connId, ushort deviceId)
    {
        lock (_releases)
        {
            _releases.Add((connId, deviceId));
        }

        OnRelease?.Invoke(connId, deviceId);
    }
}
