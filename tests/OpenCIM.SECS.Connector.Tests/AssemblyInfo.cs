using Xunit;

// t5 finding F1：以 12 路并行复跑验证测试不依赖串行时序（CI 与本机均可复现并行压力）。
[assembly: CollectionBehavior(MaxParallelThreads = 12)]
