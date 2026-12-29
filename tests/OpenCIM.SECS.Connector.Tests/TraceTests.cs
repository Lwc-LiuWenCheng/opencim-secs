using OpenCim.Secs.Connector;
using OpenCim.Secs.Connector.Tests.TestSupport;

namespace OpenCim.Secs.Connector.Tests;

/// <summary>M6 观测与追踪开关（需求 §9 / 用例 33/36/48/50）。</summary>
public sealed class TraceTests
{
    [Fact]
    public async Task Case33_TraceOffProducesNoRecords()
    {
        await using var context = new ConnectorTestContext(t5: TimeSpan.Zero);
        var (activeId, _) = await context.StartPairAsync();

        for (var i = 0; i < 10; i++)
        {
            Assert.True((await context.Engine.SendAsync(activeId, 1, 1, true, new byte[] { 0x01, 0x02 })).IsQueued);
        }

        await ConnectorTestContext.WaitUntilAsync(
            () => context.Frames.Frames.Count >= 10,
            "等待 10 帧送达超时");

        // 默认关闭：一次比较即返回，零记录（需求 TR-4 / 用例 33）。
        Assert.Equal(0, context.Traces.Calls);
        Assert.Empty(context.Traces.Records);
    }

    [Fact]
    public async Task SummaryLevelRecordsHeaderWithoutBody()
    {
        await using var context = new ConnectorTestContext(t5: TimeSpan.Zero);
        var (activeId, _) = await context.StartPairAsync();
        context.Traces.Reset();

        context.Engine.SetTraceSettings(new ConnectorTraceSettings { Level = ConnectorTraceLevel.Summary });
        Assert.True((await context.Engine.SendAsync(activeId, 1, 1, true, new byte[] { 0xAA, 0xBB })).IsQueued);

        await ConnectorTestContext.WaitUntilAsync(
            () => context.Traces.Records.Any(r => r.Category == ConnectorTraceCategory.DataMessage && r.Direction == ConnectorTraceDirection.Outbound),
            "等待 L1 追踪记录超时");

        var record = context.Traces.Records.First(r =>
            r.Category == ConnectorTraceCategory.DataMessage && r.Direction == ConnectorTraceDirection.Outbound);
        Assert.Null(record.Body);
        Assert.False(record.Truncated);
        Assert.Equal(2, record.OriginalBodyLength);
        Assert.Equal(1, (int)record.Header.Stream);
        Assert.Equal(1, (int)record.Header.Function);
        Assert.Equal(activeId, record.ConnId);
    }

    [Fact]
    public async Task BytesLevelTruncatesBodyAndKeepsOriginalLength()
    {
        await using var context = new ConnectorTestContext(t5: TimeSpan.Zero);
        var (activeId, passiveId) = await context.StartPairAsync();
        context.Traces.Reset();

        context.Engine.SetTraceSettings(new ConnectorTraceSettings
        {
            Level = ConnectorTraceLevel.Bytes,
            MaxBodyBytes = 16,
        });

        var body = new byte[100];
        for (var i = 0; i < body.Length; i++)
        {
            body[i] = (byte)i;
        }

        Assert.True((await context.Engine.SendAsync(activeId, 1, 1, true, body)).IsQueued);

        await ConnectorTestContext.WaitUntilAsync(
            () => context.Traces.Records.Any(r => r.ConnId == passiveId && r.Direction == ConnectorTraceDirection.Inbound && r.Category == ConnectorTraceCategory.DataMessage),
            "等待 L2 入站追踪记录超时");

        var outbound = context.Traces.Records.First(r =>
            r.ConnId == activeId && r.Direction == ConnectorTraceDirection.Outbound && r.Category == ConnectorTraceCategory.DataMessage);
        Assert.Equal(100, outbound.OriginalBodyLength);
        Assert.True(outbound.Truncated);
        Assert.NotNull(outbound.Body);
        Assert.Equal(16, outbound.Body!.Length);
        Assert.Equal(body.AsSpan(0, 16).ToArray(), outbound.Body);

        var inbound = context.Traces.Records.First(r =>
            r.ConnId == passiveId && r.Direction == ConnectorTraceDirection.Inbound && r.Category == ConnectorTraceCategory.DataMessage);
        Assert.Equal(100, inbound.OriginalBodyLength);
        Assert.True(inbound.Truncated);
        Assert.Equal(16, inbound.Body!.Length);
    }

    [Fact]
    public async Task Case36_TraceSinkBackpressureDropsButTrafficContinues()
    {
        await using var context = new ConnectorTestContext(t5: TimeSpan.Zero);
        var (activeId, _) = await context.StartPairAsync();
        context.Traces.Reset();
        context.Traces.Capacity = 5;

        context.Engine.SetTraceSettings(new ConnectorTraceSettings { Level = ConnectorTraceLevel.Summary });

        const int frames = 50;
        for (var i = 0; i < frames; i++)
        {
            Assert.True((await context.Engine.SendAsync(activeId, 1, 1, true, new byte[] { (byte)i })).IsQueued);
        }

        await ConnectorTestContext.WaitUntilAsync(
            () => context.Frames.Frames.Count >= frames,
            "等待 50 帧送达超时");

        // TR-2：Sink 打满只丢弃并计数，绝不阻塞收发。
        Assert.True(context.Traces.Calls >= frames);
        Assert.True(context.Traces.Dropped > 0);
        Assert.True(context.Engine.Metrics.FramesDelivered >= frames);
        Assert.Equal(HsmsState.Selected, context.Engine.GetConnectionSnapshots()
            .Single(s => s.ConnId == activeId).State);
    }

    [Fact]
    public async Task Case50_NoSinksRegisteredBehavesNormally()
    {
        var network = new InMemoryTransportNetwork();
        var resolver = new StubDeviceResolver();
        resolver.Devices[ConnectorTestContext.ActiveEndPoint.Address] = 42;

        await using var engine = new HsmsConnectorEngine(new ConnectorEngineOptions
        {
            Transport = network,
            DeviceResolver = resolver,
            T5ConnectSeparation = TimeSpan.Zero,
        });

        await engine.ListenAsync(new ConnectorOptions
        {
            Role = ConnectorRole.Passive,
            LocalEndPoint = ConnectorTestContext.PassiveEndPoint,
        });
        var activeId = await engine.ConnectAsync(new ConnectorOptions
        {
            Role = ConnectorRole.Active,
            RemoteEndPoint = ConnectorTestContext.PassiveEndPoint,
            LocalEndPoint = ConnectorTestContext.ActiveEndPoint,
            DeviceId = 42,
        });

        await ConnectorTestContext.WaitUntilAsync(
            () => engine.GetConnectionSnapshots().Count == 2 &&
                  engine.GetConnectionSnapshots().All(s => s.State == HsmsState.Selected),
            "未注册 Sink 时建链超时");

        for (var i = 0; i < 5; i++)
        {
            Assert.True((await engine.SendAsync(activeId, 1, 1, true, new byte[] { 0x01 })).IsQueued);
        }

        await ConnectorTestContext.WaitUntilAsync(
            () => engine.Metrics.FramesDelivered >= 5,
            "未注册 Sink 时等待 5 帧交付超时");
        Assert.Equal(5, engine.Metrics.FramesDelivered);
        Assert.Equal(CloseResult.Accepted, engine.CloseAsync(activeId));
        Assert.True(await engine.WaitForClosedAsync(activeId));
    }

    [Fact]
    public async Task Case48_ThrowingEventSinkDoesNotBreakTraffic()
    {
        await using var context = new ConnectorTestContext(t5: TimeSpan.Zero);
        context.Events.Inner = new ThrowingEventSink();
        var (activeId, passiveId) = await context.StartPairAsync();

        const int frames = 50;
        for (var i = 0; i < frames; i++)
        {
            Assert.True((await context.Engine.SendAsync(activeId, 1, 1, true, new byte[] { (byte)i })).IsQueued);
        }

        await ConnectorTestContext.WaitUntilAsync(
            () => context.Frames.Frames.Count >= frames,
            "抛异常事件 Sink 下等待 50 帧送达超时");

        Assert.True(context.Engine.Metrics.SinkErrors > 0);
        Assert.Equal(HsmsState.Selected, context.Engine.GetConnectionSnapshots()
            .Single(s => s.ConnId == passiveId).State);
        Assert.Equal(0, context.Engine.Metrics.GetDisconnectCount(DisconnectReason.LocalError));
    }

    [Fact]
    public async Task PerConnectionScopeOverridesGlobal()
    {
        await using var context = new ConnectorTestContext(t5: TimeSpan.Zero);
        var (activeId, passiveId) = await context.StartPairAsync();
        context.Traces.Reset();

        // 全局关闭，仅对 ACTIVE 连接开启 L1（TR-4：两档作用域）。
        Assert.True(context.Engine.SetConnectionTraceSettings(
            activeId,
            new ConnectorTraceSettings { Level = ConnectorTraceLevel.Summary }));

        Assert.True((await context.Engine.SendAsync(activeId, 1, 1, true, new byte[] { 0x01 })).IsQueued);

        await ConnectorTestContext.WaitUntilAsync(
            () => context.Traces.Records.Any(r => r.ConnId == activeId),
            "等待单连接追踪记录超时");

        Assert.All(context.Traces.Records, r => Assert.Equal(activeId, r.ConnId));
        Assert.DoesNotContain(context.Traces.Records, r => r.ConnId == passiveId);

        // 关掉单连接开关后不再记录。
        context.Traces.Reset();
        Assert.True(context.Engine.SetConnectionTraceSettings(activeId, ConnectorTraceSettings.Off));
        Assert.True((await context.Engine.SendAsync(activeId, 1, 1, true, new byte[] { 0x02 })).IsQueued);
        await ConnectorTestContext.WaitUntilAsync(
            () => context.Frames.Frames.Count(f => f.ConnId == passiveId) >= 2,
            "等待第二帧送达超时");
        Assert.Equal(0, context.Traces.Calls);
    }

    [Fact]
    public async Task ExpiredSettingsStopTracing()
    {
        await using var context = new ConnectorTestContext(t5: TimeSpan.Zero);
        var (activeId, _) = await context.StartPairAsync();
        context.Traces.Reset();

        // TR-6：L2 限时，到期后懒降级为关闭。
        context.Engine.SetTraceSettings(new ConnectorTraceSettings
        {
            Level = ConnectorTraceLevel.Bytes,
            ExpiresAt = DateTimeOffset.UtcNow - TimeSpan.FromSeconds(1),
        });

        Assert.True((await context.Engine.SendAsync(activeId, 1, 1, true, new byte[] { 0x01 })).IsQueued);
        await ConnectorTestContext.WaitUntilAsync(
            () => context.Frames.Frames.Count >= 1,
            "等待帧送达超时");

        Assert.Equal(0, context.Traces.Calls);
    }
}
