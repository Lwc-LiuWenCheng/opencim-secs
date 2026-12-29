using System.Buffers;
using System.IO.Pipelines;
using OpenCim.Secs.Contracts;
using OpenCim.Secs.Connector;

namespace OpenCim.Secs.Connector.Tests.TestSupport;

/// <summary>对端收到的原始帧（Body 已拷贝，脱离 Pipe 缓冲生命周期）。</summary>
public sealed record RawFrame(HsmsHeader Header, byte[] Body);

/// <summary>裸对端读写辅助：绕过连接器状态机，直接收发 HSMS 帧。</summary>
public static class RawPeer
{
    private const int MaxMessageSize = 16 * 1024 * 1024;

    /// <summary>读出一帧；超时或对端提前关闭时抛异常。</summary>
    public static async Task<RawFrame> ReadFrameAsync(this ITransportConnection connection, TimeSpan? timeout = null)
    {
        using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(5));
        var reader = connection.Input;
        while (true)
        {
            ReadResult result;
            try
            {
                result = await reader.ReadAsync(cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw new TimeoutException("等待对端帧超时。");
            }

            var buffer = result.Buffer;
            var consumed = buffer.Start;
            var examined = buffer.End;
            try
            {
                var sequence = new SequenceReader<byte>(buffer);
                var status = HsmsFrameParser.TryRead(ref sequence, MaxMessageSize, out var frame, out var error);
                if (status == HsmsFrameParseStatus.Error)
                {
                    throw new InvalidOperationException($"对端帧解析失败：{error}");
                }

                if (status == HsmsFrameParseStatus.Frame)
                {
                    consumed = sequence.Position;
                    return new RawFrame(frame.Header, frame.Body.ToArray());
                }

                if (result.IsCompleted)
                {
                    throw new IOException("对端在完整帧之前关闭。");
                }
            }
            finally
            {
                reader.AdvanceTo(consumed, examined);
            }
        }
    }

    /// <summary>以原始对端身份完成一次 Select 握手（发 Select.req，校验 Select.rsp 状态 0）。</summary>
    public static async Task SelectAsync(this ITransportConnection connection, ushort deviceId = 42)
    {
        await connection.WriteFrameAsync(new HsmsHeader(
            deviceId,
            false,
            0,
            0,
            0,
            (byte)HsmsControlKind.SelectRequest,
            11)).ConfigureAwait(false);
        var response = await connection.ReadFrameAsync().ConfigureAwait(false);
        if (response.Header.SType != (byte)HsmsControlKind.SelectResponse || response.Header.Function != 0)
        {
            throw new InvalidOperationException(
                $"Select 握手失败：SType={response.Header.SType}，状态={response.Header.Function}。");
        }
    }

    /// <summary>写出一帧（长度前缀 + 头 + 正文）。</summary>
    public static ValueTask WriteFrameAsync(
        this ITransportConnection connection,
        HsmsHeader header,
        ReadOnlyMemory<byte> body = default)
    {
        var frame = HsmsHeaderCodec.BuildFrame(header, body.Span);
        return connection.WriteAsync(frame, CancellationToken.None);
    }
}
