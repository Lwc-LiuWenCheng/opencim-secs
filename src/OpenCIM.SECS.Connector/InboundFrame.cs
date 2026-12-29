using System.Buffers;

namespace OpenCim.Secs.Connector;

/// <summary>
/// 入站数据帧（需求 §8.2 推送模式、§8.7.1 SB-5）：Header 字段全保留，正文是零拷贝借用视图。
/// </summary>
/// <remarks>
/// <see cref="Body"/> 只在 <see cref="IConnectorFrameSink.OnFrame"/> 回调内有效（下一次 AdvanceTo 前）；
/// 需要跨回调保留时必须自行拷贝。控制消息不会进入该通道（需求 §4）。
/// </remarks>
/// <param name="ConnId">来源连接标识。</param>
/// <param name="Header">报文头（含原始 SystemBytes）。</param>
/// <param name="Body">正文原始字节（未解析）。</param>
/// <param name="ReceivedAt">接收时刻（注入时钟）。</param>
/// <param name="MonotonicTimestamp">接收时刻的单调时间。</param>
public readonly record struct InboundFrame(
    long ConnId,
    HsmsHeader Header,
    ReadOnlySequence<byte> Body,
    DateTimeOffset ReceivedAt,
    TimeSpan MonotonicTimestamp);

/// <summary>
/// 数据帧接收器（需求 §8.2）：回调内不得阻塞等待异步（EV-10）；抛异常会被计数并断链（LocalError）。
/// </summary>
/// <remarks>
/// 返回值是背压信号（需求 §8.2/§8.4 BP-1）：
/// <see langword="true"/> 表示已接收；<see langword="false"/> 表示暂时无法接收，
/// 此时解析流会停止推进并等待 <see cref="IConnectorFrameBackpressure"/> 给出容量信号，
/// 绝不丢帧。不实现 <see cref="IConnectorFrameBackpressure"/> 却返回 <see langword="false"/>
/// 视为消费失败，按回调异常处理（断链）。
/// </remarks>
public interface IConnectorFrameSink
{
    /// <summary>接收一条已切分的入站数据帧；返回是否已接收（<see langword="false"/> 触发背压）。</summary>
    bool OnFrame(in InboundFrame frame);
}

/// <summary>
/// 可选背压协作接口（需求 §8.2/§8.4）：拉取式消费者在队列满时返回 <see langword="false"/>，
/// 并实现本接口让解析流在队列出现空位时恢复。
/// </summary>
public interface IConnectorFrameBackpressure
{
    /// <summary>等待至少一个可写入空位（调用方负责超时与取消）。</summary>
    ValueTask WaitForCapacityAsync(CancellationToken cancellationToken);
}

/// <summary>空数据帧接收器：零成本实现（需求 H9）。</summary>
public sealed class NullConnectorFrameSink : IConnectorFrameSink
{
    /// <summary>单例（无状态）。</summary>
    public static NullConnectorFrameSink Instance { get; } = new();

    private NullConnectorFrameSink()
    {
    }

    /// <inheritdoc />
    public bool OnFrame(in InboundFrame frame) => true;
}

/// <summary>发送入队结果（评审 E8：入队成功 ≠ 已写出 ≠ 对端收到）。</summary>
/// <param name="Status">入队状态。</param>
/// <param name="SystemBytes">本次使用的 System Bytes（未入队时为 0）。</param>
public readonly record struct SendResult(SendStatus Status, uint SystemBytes)
{
    /// <summary>是否已成功入队。</summary>
    public bool IsQueued => Status == SendStatus.Queued;
}
