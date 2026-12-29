using System.Net;
using OpenCim.Secs.Connector;

namespace OpenCim.Secs.Connector.Tests.TestSupport;

/// <summary>四态设备号解析器桩（需求 G8 / IDR-3），带调用计数与故障注入。</summary>
public sealed class StubDeviceResolver : IDeviceResolver
{
    private int _callCount;

    /// <summary>IP → 该 IP 注册的设备号。</summary>
    public Dictionary<IPAddress, ushort> Devices { get; } = [];

    /// <summary>为 true 时模拟解析器异常（需求 IDR-7）。</summary>
    public bool Throw { get; set; }

    /// <summary>解析调用次数（需求 IDR-6：只查一次）。</summary>
    public int CallCount => Volatile.Read(ref _callCount);

    /// <inheritdoc />
    public DeviceMatch Resolve(IPAddress remoteAddress, ushort reportedSessionId, out ushort deviceId)
    {
        Interlocked.Increment(ref _callCount);
        if (Throw)
        {
            throw new InvalidOperationException("设备号解析器故障注入。");
        }

        if (!Devices.TryGetValue(remoteAddress, out var expected))
        {
            deviceId = 0;
            return DeviceMatch.IpUnregistered;
        }

        deviceId = expected;
        return reportedSessionId == expected ? DeviceMatch.Matched : DeviceMatch.IdMismatch;
    }
}

/// <summary>可脚本化的准入策略桩（需求 §2.5.3 / §4.1）。</summary>
public sealed class ScriptedPolicy : IConnectorPolicy
{
    private int _evaluateCount;
    private int _rejectCount;

    /// <summary>下一次 Select.req 的准入结果。</summary>
    public SelectStatus NextSelectStatus { get; set; } = SelectStatus.Established;

    /// <summary>收到非 0 Select.rsp 时的处置方式。</summary>
    public SelectRejectAction RejectAction { get; set; } = SelectRejectAction.Disconnect;

    /// <summary>准入评估时的回调（测试可在 Select.req 处理中途触发关闭等动作）。</summary>
    public Action<long>? OnEvaluate { get; set; }

    /// <summary>准入评估次数。</summary>
    public int EvaluateCount => Volatile.Read(ref _evaluateCount);

    /// <summary>Select.rsp 拒绝处置次数。</summary>
    public int RejectCount => Volatile.Read(ref _rejectCount);

    /// <inheritdoc />
    public SelectStatus EvaluateSelectRequest(in SelectRequestContext context)
    {
        Interlocked.Increment(ref _evaluateCount);
        OnEvaluate?.Invoke(context.ConnId);
        return NextSelectStatus;
    }

    /// <inheritdoc />
    public SelectRejectAction OnSelectRejected(in SelectRejectedContext context)
    {
        Interlocked.Increment(ref _rejectCount);
        return RejectAction;
    }
}
