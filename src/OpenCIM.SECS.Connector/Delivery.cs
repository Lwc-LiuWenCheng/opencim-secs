using System.Buffers;
using System.Threading.Channels;

namespace OpenCim.Secs.Connector;

/// <summary>
/// 拉取式交付的一帧（需求 §8.2）：正文已显式拷贝，可在任意时刻安全读取。
/// </summary>
/// <param name="ConnId">来源连接标识。</param>
/// <param name="Header">报文头（含原始 SystemBytes）。</param>
/// <param name="Body">正文副本（一次拷贝）。</param>
/// <param name="ReceivedAt">接收时刻（注入时钟）。</param>
/// <param name="MonotonicTimestamp">接收时刻的单调时间。</param>
public readonly record struct QueuedFrame(
    long ConnId,
    HsmsHeader Header,
    byte[] Body,
    DateTimeOffset ReceivedAt,
    TimeSpan MonotonicTimestamp);

/// <summary>
/// 拉取式有界队列（需求 §8.2/§8.4）：建立在推送之上，回调内显式拷贝一次；
/// 队列满时 <see cref="OnFrame"/> 返回 <see langword="false"/>，解析流停止推进形成背压，绝不丢帧。
/// </summary>
/// <remarks>
/// 本类型不是线程安全的消费者：<see cref="ReadAllAsync"/> / <see cref="ReadAsync"/> 应只有一个读取者（SingleReader）。
/// 队列满时不会阻塞回调线程，而是让连接解析流等待 <see cref="WaitForCapacityAsync"/> 的信号。
/// </remarks>
public sealed class ConnectorFrameQueue : IConnectorFrameSink, IConnectorFrameBackpressure, IAsyncDisposable
{
    private readonly Channel<QueuedFrame> _channel;

    /// <summary>创建有界队列。</summary>
    /// <param name="capacity">队列容量（帧数），必须为正数。</param>
    public ConnectorFrameQueue(int capacity = 64)
    {
        if (capacity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity), capacity, "队列容量必须为正数。");
        }

        Capacity = capacity;
        _channel = Channel.CreateBounded<QueuedFrame>(new BoundedChannelOptions(capacity)
        {
            SingleReader = true,
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.Wait,
        });
    }

    /// <summary>队列容量（帧数）。</summary>
    public int Capacity { get; }

    /// <summary>当前排队帧数（近似值，用于诊断与背压断言）。</summary>
    public int Count => _channel.Reader.Count;

    /// <summary>是否已完成（不再接受新帧）。</summary>
    public bool IsCompleted => _channel.Reader.Completion.IsCompleted;

    /// <inheritdoc />
    public bool OnFrame(in InboundFrame frame) =>
        _channel.Writer.TryWrite(new QueuedFrame(
            frame.ConnId,
            frame.Header,
            frame.Body.ToArray(),
            frame.ReceivedAt,
            frame.MonotonicTimestamp));

    /// <inheritdoc />
    public async ValueTask WaitForCapacityAsync(CancellationToken cancellationToken) =>
        // 必须等「写入侧有空位」而不是「读取侧有数据」：队列满时后者会立即完成，
        // 让解析流空转自旋并饿死消费者。
        _ = await _channel.Writer.WaitToWriteAsync(cancellationToken).ConfigureAwait(false);

    /// <summary>读取一帧（队列为空时等待；队列已完成且为空时抛 <see cref="ChannelClosedException"/>）。</summary>
    public async ValueTask<QueuedFrame> ReadAsync(CancellationToken cancellationToken = default)
    {
        if (_channel.Reader.TryRead(out var frame))
        {
            return frame;
        }

        if (!await _channel.Reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new ChannelClosedException("帧队列已完成，没有更多帧。");
        }

        return _channel.Reader.TryRead(out frame)
            ? frame
            : throw new ChannelClosedException("帧队列已完成，没有更多帧。");
    }

    /// <summary>按到达顺序异步迭代全部帧，直到队列完成。</summary>
    public IAsyncEnumerable<QueuedFrame> ReadAllAsync(CancellationToken cancellationToken = default) =>
        _channel.Reader.ReadAllAsync(cancellationToken);

    /// <summary>完成队列：不再接受新帧，读取者处理完剩余帧后结束。</summary>
    public void Complete() => _channel.Writer.TryComplete();

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        Complete();
        return ValueTask.CompletedTask;
    }
}
