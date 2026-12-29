using System.IO.Pipelines;
using System.Net;

namespace OpenCim.Secs.Connector;

/// <summary>
/// 传输抽象（需求 §2.2、评审 C3）：连接器不直接 new Socket，测试用内存实现替换。
/// </summary>
public interface IConnectorTransport
{
    /// <summary>主动建链（ACTIVE）。</summary>
    /// <param name="remoteEndPoint">对端地址。</param>
    /// <param name="localEndPoint">本端绑定地址（可空，对应需求 §2.2 源地址可配）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    ValueTask<ITransportConnection> ConnectAsync(
        EndPoint remoteEndPoint,
        EndPoint? localEndPoint,
        CancellationToken cancellationToken);

    /// <summary>监听（PASSIVE）。</summary>
    /// <param name="localEndPoint">监听地址。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    ValueTask<ITransportListener> ListenAsync(EndPoint localEndPoint, CancellationToken cancellationToken);
}

/// <summary>监听器抽象。</summary>
public interface ITransportListener : IAsyncDisposable
{
    /// <summary>实际监听地址（端口为 0 时取系统分配值）。</summary>
    EndPoint LocalEndPoint { get; }

    /// <summary>接受一条连接；取消时抛 <see cref="OperationCanceledException"/>。</summary>
    ValueTask<ITransportConnection> AcceptAsync(CancellationToken cancellationToken);
}

/// <summary>
/// 已建立的字节流连接（需求 §2.2）：只暴露 PipeReader 与整帧写入口，不暴露 Socket。
/// </summary>
public interface ITransportConnection : IAsyncDisposable
{
    /// <summary>本端地址。</summary>
    EndPoint LocalEndPoint { get; }

    /// <summary>对端地址（PASSIVE 用于设备号解析）。</summary>
    EndPoint RemoteEndPoint { get; }

    /// <summary>入站字节流（由连接器切帧）。</summary>
    PipeReader Input { get; }

    /// <summary>写出完整帧字节（实现负责写完或抛异常）。</summary>
    ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken);

    /// <summary>关闭连接（幂等）；完成后 <see cref="Input"/> 收敛为 Completed。</summary>
    ValueTask CloseAsync(CancellationToken cancellationToken);
}
