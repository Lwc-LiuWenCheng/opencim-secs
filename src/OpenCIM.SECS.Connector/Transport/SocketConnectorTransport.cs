using System.IO.Pipelines;
using System.Net;
using System.Net.Sockets;

namespace OpenCim.Secs.Connector;

/// <summary>Socket 传输参数（需求 §2.2）：默认值即生产建议值。</summary>
public sealed record SocketTransportOptions
{
    /// <summary>禁用 Nagle（需求 §2.2 强制）。</summary>
    public bool NoDelay { get; init; } = true;

    /// <summary>开启 TCP KeepAlive（需求 §2.2 强制）。</summary>
    public bool KeepAlive { get; init; } = true;

    /// <summary>KeepAlive 空闲时间；总时长须小于对端 T6（建议 30s）。</summary>
    public TimeSpan KeepAliveTime { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>KeepAlive 探测间隔（建议 10s）。</summary>
    public TimeSpan KeepAliveInterval { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>KeepAlive 探测次数（建议 3）。</summary>
    public int KeepAliveRetryCount { get; init; } = 3;

    /// <summary>监听 backlog。</summary>
    public int ListenBacklog { get; init; } = 512;
}

/// <summary>
/// 生产用 Socket 传输（需求 §2.2、§8.11）：Pipe 读泵 + 单写者写出。
/// </summary>
public sealed class SocketConnectorTransport : IConnectorTransport
{
    internal const int PauseWriterThreshold = 64 * 1024;
    internal const int ResumeWriterThreshold = 32 * 1024;
    internal const int ReadBufferSize = 4096;

    private readonly SocketTransportOptions _options;

    /// <summary>创建传输。</summary>
    public SocketConnectorTransport(SocketTransportOptions? options = null) => _options = options ?? new SocketTransportOptions();

    /// <inheritdoc />
    public async ValueTask<ITransportConnection> ConnectAsync(
        EndPoint remoteEndPoint,
        EndPoint? localEndPoint,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(remoteEndPoint);
        var socket = new Socket(remoteEndPoint.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            ApplyOptions(socket);
            if (localEndPoint is not null)
            {
                socket.Bind(localEndPoint);
            }

            await socket.ConnectAsync(remoteEndPoint, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            socket.Dispose();
            throw;
        }

        return new SocketTransportConnection(socket);
    }

    /// <inheritdoc />
    public ValueTask<ITransportListener> ListenAsync(EndPoint localEndPoint, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(localEndPoint);
        var socket = new Socket(localEndPoint.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            ApplyOptions(socket);
            socket.Bind(localEndPoint);
            socket.Listen(_options.ListenBacklog);
        }
        catch
        {
            socket.Dispose();
            throw;
        }

        return new ValueTask<ITransportListener>(new SocketTransportListener(socket, _options));
    }

    internal static void ApplyOptions(Socket socket, SocketTransportOptions options)
    {
        socket.NoDelay = options.NoDelay;
        if (!options.KeepAlive)
        {
            return;
        }

        socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
        socket.SetSocketOption(
            SocketOptionLevel.Tcp,
            SocketOptionName.TcpKeepAliveTime,
            (int)Math.Max(1, options.KeepAliveTime.TotalSeconds));
        socket.SetSocketOption(
            SocketOptionLevel.Tcp,
            SocketOptionName.TcpKeepAliveInterval,
            (int)Math.Max(1, options.KeepAliveInterval.TotalSeconds));
        socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount, options.KeepAliveRetryCount);
    }

    private void ApplyOptions(Socket socket) => ApplyOptions(socket, _options);
}

internal sealed class SocketTransportListener : ITransportListener
{
    private readonly Socket _listener;
    private readonly SocketTransportOptions _options;
    private int _disposed;

    internal SocketTransportListener(Socket listener, SocketTransportOptions options)
    {
        _listener = listener;
        _options = options;
    }

    public EndPoint LocalEndPoint => _listener.LocalEndPoint!;

    public async ValueTask<ITransportConnection> AcceptAsync(CancellationToken cancellationToken)
    {
        var socket = await _listener.AcceptAsync(cancellationToken).ConfigureAwait(false);
        SocketConnectorTransport.ApplyOptions(socket, _options);
        return new SocketTransportConnection(socket);
    }

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _listener.Dispose();
        }

        return ValueTask.CompletedTask;
    }
}

internal sealed class SocketTransportConnection : ITransportConnection
{
    private readonly Socket _socket;
    private readonly Pipe _pipe;
    private readonly CancellationTokenSource _readCts = new();
    private readonly Task _readPump;
    private int _closed;

    internal SocketTransportConnection(Socket socket)
    {
        _socket = socket;
        _pipe = new Pipe(new PipeOptions(
            useSynchronizationContext: false,
            pauseWriterThreshold: SocketConnectorTransport.PauseWriterThreshold,
            resumeWriterThreshold: SocketConnectorTransport.ResumeWriterThreshold));
        _readPump = PumpAsync();
    }

    public EndPoint LocalEndPoint => _socket.LocalEndPoint!;

    public EndPoint RemoteEndPoint => _socket.RemoteEndPoint!;

    public PipeReader Input => _pipe.Reader;

    public async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken)
    {
        var sent = 0;
        while (sent < buffer.Length)
        {
            var written = await _socket.SendAsync(buffer[sent..], SocketFlags.None, cancellationToken).ConfigureAwait(false);
            if (written <= 0)
            {
                throw new IOException("Socket 写出返回 0。");
            }

            sent += written;
        }
    }

    public async ValueTask CloseAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0)
        {
            return;
        }

        try
        {
            _socket.Shutdown(SocketShutdown.Both);
        }
        catch (SocketException)
        {
            // 对端已断开时 Shutdown 会失败，忽略。
        }
        catch (ObjectDisposedException)
        {
            // 已释放，忽略。
        }

        await _readCts.CancelAsync().ConfigureAwait(false);
        _socket.Dispose();
        try
        {
            await _readPump.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 读泵被取消属正常关闭路径。
        }

        _readCts.Dispose();
    }

    public ValueTask DisposeAsync() => CloseAsync(CancellationToken.None);

    private async Task PumpAsync()
    {
        var writer = _pipe.Writer;
        try
        {
            while (true)
            {
                var memory = writer.GetMemory(SocketConnectorTransport.ReadBufferSize);
                var read = await _socket.ReceiveAsync(memory, SocketFlags.None, _readCts.Token).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                writer.Advance(read);
                var flush = await writer.FlushAsync(_readCts.Token).ConfigureAwait(false);
                if (flush.IsCompleted)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // 关闭路径。
        }
        catch (SocketException)
        {
            // 对端重置：让读端看到 EOF，连接层据此报 PeerReset。
        }
        catch (IOException)
        {
            // 同上。
        }
        catch (ObjectDisposedException)
        {
            // 关闭路径。
        }
        finally
        {
            await writer.CompleteAsync().ConfigureAwait(false);
        }
    }
}
