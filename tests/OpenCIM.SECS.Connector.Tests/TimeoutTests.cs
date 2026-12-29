using System.Net;
using OpenCim.Secs.Connector;
using OpenCim.Secs.Connector.Tests.TestSupport;
using OpenCim.Secs.Contracts;

namespace OpenCim.Secs.Connector.Tests;

/// <summary>
/// M2 超时体系集成测试（需求 §6.2/§6.5、验收用例 4/5/5a/6/6a/15/22/23/25）。
/// 全部使用虚拟时钟推进，秒级用例瞬时完成（用例 19）。
/// </summary>
public sealed class TimeoutTests
{
    [Fact]
    public async Task 用例4_Select无响应至T6断链()
    {
        var clock = new ManualTimeProvider();
        await using var context = new ConnectorTestContext(clock, t6: TimeSpan.FromSeconds(5));
        var listener = await context.Network.ListenAsync(ConnectorTestContext.PassiveEndPoint, CancellationToken.None);
        await using var _ = listener;

        var activeId = await context.ConnectActiveAsync();
        var raw = await listener.AcceptAsync(CancellationToken.None);
        var select = await raw.ReadFrameAsync();
        Assert.Equal((byte)HsmsControlKind.SelectRequest, select.Header.SType);
        await context.WaitForTimeoutArmedAsync(activeId, ConnectorTimeoutKind.ControlTransaction);

        clock.AdvanceSeconds(5);

        var disconnected = await context.WaitForDisconnectAsync(activeId);
        Assert.Equal(DisconnectReason.Timeout, disconnected.Reason);
        Assert.Equal(1, context.Engine.Metrics.Timeouts);
    }

    [Fact]
    public async Task 用例5_PASSIVE建链后未Select至T7断链()
    {
        var clock = new ManualTimeProvider();
        await using var context = new ConnectorTestContext(clock, t7: TimeSpan.FromSeconds(10));
        await context.StartPassiveAsync();
        var (raw, passiveId) = await context.ConnectRawAsync();
        await using var peer = raw;
        await context.WaitForTimeoutArmedAsync(passiveId, ConnectorTimeoutKind.NotSelected);

        clock.AdvanceSeconds(10);

        var disconnected = await context.WaitForDisconnectAsync(passiveId);
        Assert.Equal(DisconnectReason.Timeout, disconnected.Reason);
    }

    [Fact]
    public async Task 用例5a_ACTIVE不登记T7且推进到原到期时刻不断链()
    {
        var clock = new ManualTimeProvider();
        await using var context = new ConnectorTestContext(
            clock,
            t7: TimeSpan.FromSeconds(10),
            linktestIdle: TimeSpan.FromSeconds(60));
        var (activeId, passiveId) = await context.StartPairAsync();

        Assert.True(context.Engine.TryGetConnectionSnapshot(activeId, out var active));
        Assert.Equal(0, active.ArmedTimeoutMask & (1 << (int)ConnectorTimeoutKind.NotSelected));

        clock.AdvanceSeconds(11);

        Assert.True(context.Engine.TryGetConnectionSnapshot(activeId, out active));
        Assert.Equal(HsmsState.Selected, active.State);
        Assert.True(context.Engine.TryGetConnectionSnapshot(passiveId, out var passive));
        Assert.Equal(HsmsState.Selected, passive.State);
        Assert.DoesNotContain(
            context.Events.Events,
            e => e.EventType == ConnectorEventType.TcpDisconnected);
    }

    [Fact]
    public async Task 用例6_半包卡住至T8断链()
    {
        var clock = new ManualTimeProvider();
        await using var context = new ConnectorTestContext(clock, t8: TimeSpan.FromSeconds(5));
        await context.StartPassiveAsync();
        var (raw, passiveId) = await context.ConnectRawAsync();
        await using var peer = raw;

        // 只发 5 个字节：4 字节长度前缀（=14）加 1 字节头，永远收不齐。
        await raw.WriteAsync(new byte[] { 0, 0, 0, 14, 0x00 }, CancellationToken.None);
        await context.WaitForTimeoutArmedAsync(passiveId, ConnectorTimeoutKind.InterCharacter);

        clock.AdvanceSeconds(5);

        var disconnected = await context.WaitForDisconnectAsync(passiveId);
        Assert.Equal(DisconnectReason.Timeout, disconnected.Reason);
    }

    [Fact]
    public async Task 用例6a_分片到达每段小于T8但总耗时大于T8不断链()
    {
        var clock = new ManualTimeProvider();
        await using var context = new ConnectorTestContext(clock, t8: TimeSpan.FromSeconds(5));
        context.Resolver.Devices[ConnectorTestContext.ActiveEndPoint.Address] = context.DeviceId;
        await context.StartPassiveAsync();
        var (raw, passiveId) = await context.ConnectRawAsync();
        await using var peer = raw;
        await SelectRawAsync(context, raw);

        var body = new byte[6];
        var frame = HsmsHeaderCodec.BuildFrame(
            new HsmsHeader(context.DeviceId, true, 1, 1, 0, 0, 0x1234),
            body);
        var first = frame.AsMemory(0, 6);
        var second = frame.AsMemory(6, 4);
        var third = frame.AsMemory(10);

        await raw.WriteAsync(first, CancellationToken.None);
        await context.WaitForTimeoutArmedAsync(passiveId, ConnectorTimeoutKind.InterCharacter);
        clock.AdvanceSeconds(3);

        await raw.WriteAsync(second, CancellationToken.None);
        await Task.Delay(50);
        clock.AdvanceSeconds(3);

        await raw.WriteAsync(third, CancellationToken.None);

        var delivered = await context.Frames.WaitForFrameAsync(f => f.ConnId == passiveId && f.Header.SystemBytes == 0x1234);
        Assert.Equal(body, delivered.Body);
        Assert.True(context.Engine.TryGetConnectionSnapshot(passiveId, out var snapshot));
        Assert.Equal(HsmsState.Selected, snapshot.State);
        Assert.DoesNotContain(
            context.Events.Events,
            e => e.EventType == ConnectorEventType.TcpDisconnected && e.ConnId == passiveId);
    }

    [Fact]
    public async Task 用例22_PASSIVE进SELECTED后推进至T7原到期时刻不断链()
    {
        var clock = new ManualTimeProvider();
        await using var context = new ConnectorTestContext(
            clock,
            t7: TimeSpan.FromSeconds(10),
            linktestIdle: TimeSpan.FromSeconds(60));
        var (_, passiveId) = await context.StartPairAsync();
        await context.WaitForTimeoutClearedAsync(passiveId, ConnectorTimeoutKind.NotSelected);

        clock.AdvanceSeconds(11);

        Assert.True(context.Engine.TryGetConnectionSnapshot(passiveId, out var snapshot));
        Assert.Equal(HsmsState.Selected, snapshot.State);
        Assert.DoesNotContain(
            context.Events.Events,
            e => e.EventType == ConnectorEventType.TcpDisconnected && e.ConnId == passiveId);
    }

    [Fact]
    public async Task 用例23_T7与T8同时成立时分片Select不误断链()
    {
        var clock = new ManualTimeProvider();
        await using var context = new ConnectorTestContext(
            clock,
            t7: TimeSpan.FromSeconds(10),
            t8: TimeSpan.FromSeconds(5));
        context.Resolver.Devices[ConnectorTestContext.ActiveEndPoint.Address] = context.DeviceId;
        await context.StartPassiveAsync();
        var (raw, passiveId) = await context.ConnectRawAsync();
        await using var peer = raw;
        await context.WaitForTimeoutArmedAsync(passiveId, ConnectorTimeoutKind.NotSelected);

        var selectFrame = HsmsHeaderCodec.BuildFrame(
            new HsmsHeader(context.DeviceId, false, 0, 0, 0, (byte)HsmsControlKind.SelectRequest, 7),
            ReadOnlySpan<byte>.Empty);

        await raw.WriteAsync(selectFrame.AsMemory(0, 5), CancellationToken.None);
        await context.WaitForTimeoutArmedAsync(passiveId, ConnectorTimeoutKind.InterCharacter);

        clock.AdvanceSeconds(4);
        await raw.WriteAsync(selectFrame.AsMemory(5), CancellationToken.None);

        var response = await raw.ReadFrameAsync();
        Assert.Equal((byte)HsmsControlKind.SelectResponse, response.Header.SType);
        Assert.Equal((byte)SelectStatus.Established, response.Header.Function);

        await context.WaitForStateAsync(passiveId, HsmsState.Selected);
        Assert.True(context.Engine.TryGetConnectionSnapshot(passiveId, out var snapshot));
        Assert.Equal(0, snapshot.ArmedTimeoutMask & (1 << (int)ConnectorTimeoutKind.NotSelected));
        Assert.Equal(0, snapshot.ArmedTimeoutMask & (1 << (int)ConnectorTimeoutKind.InterCharacter));
    }

    [Fact]
    public async Task 用例15_Linktest无响应至T6断链()
    {
        var clock = new ManualTimeProvider();
        await using var context = new ConnectorTestContext(
            clock,
            t6: TimeSpan.FromSeconds(5),
            linktestIdle: TimeSpan.FromSeconds(15));
        var listener = await context.Network.ListenAsync(ConnectorTestContext.PassiveEndPoint, CancellationToken.None);
        await using var _ = listener;

        var activeId = await context.ConnectActiveAsync();
        var raw = await listener.AcceptAsync(CancellationToken.None);
        var select = await raw.ReadFrameAsync();
        await raw.WriteFrameAsync(
            new HsmsHeader(select.Header.SessionId, false, 0, 0, 0, (byte)HsmsControlKind.SelectResponse, select.Header.SystemBytes));
        await context.WaitForStateAsync(activeId, HsmsState.Selected);
        Assert.Equal(0, context.Engine.Metrics.LinktestsSent);

        clock.AdvanceSeconds(15);
        var linktest = await raw.ReadFrameAsync();
        Assert.Equal((byte)HsmsControlKind.LinktestRequest, linktest.Header.SType);
        Assert.Equal(1, context.Engine.Metrics.LinktestsSent);

        // 不应答，T6 到期断链。
        clock.AdvanceSeconds(5);
        var disconnected = await context.WaitForDisconnectAsync(activeId);
        Assert.Equal(DisconnectReason.Timeout, disconnected.Reason);
        Assert.Equal(1, context.Engine.Metrics.Timeouts);
    }

    [Fact]
    public async Task 用例25_Linktest到期时存在数据往来则不发只重排()
    {
        var clock = new ManualTimeProvider();
        await using var context = new ConnectorTestContext(
            clock,
            t6: TimeSpan.FromSeconds(5),
            linktestIdle: TimeSpan.FromSeconds(15));
        var listener = await context.Network.ListenAsync(ConnectorTestContext.PassiveEndPoint, CancellationToken.None);
        await using var _ = listener;

        var activeId = await context.ConnectActiveAsync();
        var raw = await listener.AcceptAsync(CancellationToken.None);
        var select = await raw.ReadFrameAsync();
        await raw.WriteFrameAsync(
            new HsmsHeader(select.Header.SessionId, false, 0, 0, 0, (byte)HsmsControlKind.SelectResponse, select.Header.SystemBytes));
        await context.WaitForStateAsync(activeId, HsmsState.Selected);

        clock.AdvanceSeconds(14);
        var send = await context.Engine.SendAsync(
            activeId,
            1,
            1,
            true,
            new byte[] { 0x01, 0x02 },
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(SendStatus.Queued, send.Status);
        await raw.ReadFrameAsync();
        await Task.Delay(50);

        // t=15：空闲计时器到期，但刚有数据往来，不应发 Linktest。
        clock.AdvanceSeconds(1);
        Assert.Equal(0, context.Engine.Metrics.LinktestsSent);
        Assert.True(context.Engine.TryGetConnectionSnapshot(activeId, out var snapshot));
        Assert.Equal(HsmsState.Selected, snapshot.State);

        // 再推进一个空闲周期：此时确实空闲，应发 Linktest。
        clock.AdvanceSeconds(15);
        var linktest = await raw.ReadFrameAsync();
        Assert.Equal((byte)HsmsControlKind.LinktestRequest, linktest.Header.SType);
        Assert.Equal(1, context.Engine.Metrics.LinktestsSent);
    }

    [Fact]
    public async Task 用例19_虚拟时钟推进超时用例瞬时完成()
    {
        var clock = new ManualTimeProvider();
        await using var context = new ConnectorTestContext(clock, t7: TimeSpan.FromSeconds(10));
        await context.StartPassiveAsync();
        var (raw, passiveId) = await context.ConnectRawAsync();
        await using var peer = raw;
        await context.WaitForTimeoutArmedAsync(passiveId, ConnectorTimeoutKind.NotSelected);

        var started = DateTime.UtcNow;
        clock.AdvanceSeconds(10);
        await context.WaitForDisconnectAsync(passiveId);

        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(2));
    }

    private static async Task SelectRawAsync(ConnectorTestContext context, ITransportConnection raw)
    {
        await raw.WriteFrameAsync(
            new HsmsHeader(context.DeviceId, false, 0, 0, 0, (byte)HsmsControlKind.SelectRequest, 11));
        var response = await raw.ReadFrameAsync();
        Assert.Equal((byte)SelectStatus.Established, response.Header.Function);
    }
}
