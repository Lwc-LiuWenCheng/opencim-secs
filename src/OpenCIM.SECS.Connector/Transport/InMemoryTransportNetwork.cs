using System.Collections.Concurrent;
using System.IO.Pipelines;
using System.Net;
using System.Threading.Channels;

namespace OpenCim.Secs.Connector;

/// <summary>
/// 进程内内存传输（需求 §8.11 G2、TST-2）：成对 Pipe 模拟 TCP，支持按块写出与写出延迟做故障注入（G3）。
/// </summary>
/// <remarks>
/// 端点以 <see cref="EndPoint.ToString"/> 为键；同一端点重复监听抛 <see cref="IOException"/>。
/// 写出方写入对端 PipeWriter，因此 <see cref="WriteChunkSize"/> 可把一帧拆成任意多段（用例 7）。
/// </remarks>
public sealed class InMemoryTransportNetwork : IConnectorTransport
{
    private readonly ConcurrentDictionary<string, InMemoryTransportListener> _listeners =
        new(StringComparer.Ordinal);

    /// <summary>
    /// 单次写出最大字节数；0（默认）表示一次写完，&gt; 0 时按该粒度分块写出。
    /// </summary>
    public int WriteChunkSize { get; set; }

    /// <summary>分块之间的延迟（默认 0）；用于模拟慢网络。</summary>
    public TimeSpan WriteChunkDelay { get; set; }

    /// <inheritdoc />
    public ValueTask<ITransportListener> ListenAsync(EndPoint localEndPoint, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(localEndPoint);
        var listener = new InMemoryTransportListener(this, localEndPoint);
        if (!_listeners.TryAdd(Key(localEndPoint), listener))
        {
            throw new IOException($"内存传输端点已被监听：{localEndPoint}。");
        }

        return new ValueTask<ITransportListener>(listener);
    }

    /// <inheritdoc />
    public ValueTask<ITransportConnection> ConnectAsync(
        EndPoint remoteEndPoint,
        EndPoint? localEndPoint,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(remoteEndPoint);
        if (!_listeners.TryGetValue(Key(remoteEndPoint), out var listener))
        {
            throw new IOException($"内存传输没有监听端点：{remoteEndPoint}。");
        }

        var clientLocal = localEndPoint ?? new IPEndPoint(IPAddress.Loopback, 0);
        var (client, server) = InMemoryTransportConnection.CreatePair(this, clientLocal, listener.LocalEndPoint, remoteEndPoint);
        if (!listener.TryEnqueue(server))
        {
            throw new IOException("内存传输监听队列已关闭。");
        }

        return new ValueTask<ITransportConnection>(client);
    }

    internal void Unregister(InMemoryTransportListener listener) => _listeners.TryRemove(Key(listener.LocalEndPoint), out _);

    private static string Key(EndPoint endPoint) => endPoint.ToString() ?? string.Empty;
}

internal sealed class InMemoryTransportListener : ITransportListener
{
    private readonly InMemoryTransportNetwork _network;
    private readonly Channel<ITransportConnection> _accepted =
        Channel.CreateUnbounded<ITransportConnection>(new UnboundedChannelOptions { SingleReader = true });

    private int _disposed;

    internal InMemoryTransportListener(InMemoryTransportNetwork network, EndPoint localEndPoint)
    {
        _network = network;
        LocalEndPoint = localEndPoint;
    }

    public EndPoint LocalEndPoint { get; }

    public async ValueTask<ITransportConnection> AcceptAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await _accepted.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (ChannelClosedException ex)
        {
            throw new IOException("内存传输监听已关闭。", ex);
        }
    }

    internal bool TryEnqueue(ITransportConnection connection) => _accepted.Writer.TryWrite(connection);

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return ValueTask.CompletedTask;
        }

        _accepted.Writer.TryComplete();
        _network.Unregister(this);
        return ValueTask.CompletedTask;
    }
}

internal sealed class InMemoryTransportConnection : ITransportConnection
{
    private const int PauseWriterThreshold = 64 * 1024;
    private const int ResumeWriterThreshold = 32 * 1024;

    private readonly Pipe _input;
    private readonly InMemoryTransportNetwork _network;
    private int _closed;

    private InMemoryTransportConnection(
        InMemoryTransportNetwork network,
        EndPoint localEndPoint,
        EndPoint remoteEndPoint)
    {
        _network = network;
        LocalEndPoint = localEndPoint;
        RemoteEndPoint = remoteEndPoint;
        _input = new Pipe(new PipeOptions(
            useSynchronizationContext: false,
            pauseWriterThreshold: PauseWriterThreshold,
            resumeWriterThreshold: ResumeWriterThreshold));
    }

    public EndPoint LocalEndPoint { get; }

    public EndPoint RemoteEndPoint { get; }

    public PipeReader Input => _input.Reader;

    private InMemoryTransportConnection? Peer { get; set; }

    internal static (InMemoryTransportConnection Client, InMemoryTransportConnection Server) CreatePair(
        InMemoryTransportNetwork network,
        EndPoint clientLocalEndPoint,
        EndPoint listenerLocalEndPoint,
        EndPoint remoteEndPoint)
    {
        var client = new InMemoryTransportConnection(network, clientLocalEndPoint, remoteEndPoint);
        var server = new InMemoryTransportConnection(network, listenerLocalEndPoint, clientLocalEndPoint);
        client.Peer = server;
        server.Peer = client;
        return (client, server);
    }

    public async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken)
    {
        var peer = Peer ?? throw new IOException("内存传输连接未成对建立。");
        var chunkSize = _network.WriteChunkSize;
        if (chunkSize <= 0)
        {
            await peer.WriteChunkAsync(buffer, cancellationToken).ConfigureAwait(false);
            return;
        }

        for (var offset = 0; offset < buffer.Length; offset += chunkSize)
        {
            var length = Math.Min(chunkSize, buffer.Length - offset);
            await peer.WriteChunkAsync(buffer.Slice(offset, length), cancellationToken).ConfigureAwait(false);
            if (_network.WriteChunkDelay > TimeSpan.Zero)
            {
                await Task.Delay(_network.WriteChunkDelay, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    public async ValueTask CloseAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0)
        {
            return;
        }

        // 完成双方的入站写端：自己与对端的 PipeReader 都收敛为 Completed（模拟 TCP FIN），
        // 对端此后的写入会失败并转成 IOException。
        var peer = Peer;
        await _input.Writer.CompleteAsync().ConfigureAwait(false);
        if (peer is not null)
        {
            await peer._input.Writer.CompleteAsync().ConfigureAwait(false);
        }
    }

    public ValueTask DisposeAsync() => CloseAsync(CancellationToken.None);

    private async ValueTask WriteChunkAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        try
        {
            var result = await _input.Writer.WriteAsync(data, cancellationToken).ConfigureAwait(false);
            if (result.IsCompleted)
            {
                throw new IOException("内存传输对端已关闭。");
            }
        }
        catch (InvalidOperationException ex)
        {
            // 对端关闭时其 PipeWriter 已完成，写入会抛 InvalidOperationException，转成传输层 IOException。
            throw new IOException("内存传输对端已关闭。", ex);
        }
    }
}
