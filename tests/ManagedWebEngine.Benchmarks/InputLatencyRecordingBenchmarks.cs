using System.Diagnostics;
using BenchmarkDotNet.Attributes;
using ManagedWebEngine.Core;
using ManagedWebEngine.Host;

namespace ManagedWebEngine.Benchmarks;

/// <summary>
/// The engine's bookkeeping of the input latency (#1460) on its own, to set against a frame's milliseconds: "Input" is what one
/// numbered input costs (the arrival's timestamp in Engine.Enqueue, PagePerformance.Input, the frame's FrameInputs with its
/// timestamp and the host's Presented); "Metrics" is the latency part of one GetPerformanceMetrics answer with full windows.
/// </summary>
public class InputLatencyRecordingBenchmarks
{
    private readonly PagePerformance _performance = new();
    private long _sequence;

    [GlobalSetup]
    public void Setup()
    {
        foreach (var kind in Enum.GetValues<InputKind>())
        {
            for (var i = 0; i < PagePerformance.LatencySamples; i++)
            {
                _performance.Input(kind, ++_sequence, Stopwatch.GetTimestamp());
                _performance.FrameInputs(Stopwatch.GetTimestamp());
                _performance.Presented(_sequence, 0.5f);
            }
        }
    }

    [Benchmark]
    public long Input()
    {
        _performance.Input(InputKind.Key, ++_sequence, Stopwatch.GetTimestamp());
        var oldest = _performance.FrameInputs(Stopwatch.GetTimestamp());
        _performance.Presented(_sequence, 0.5f);
        return oldest;
    }

    [Benchmark]
    public InputLatency[] Metrics() => _performance.InputLatencies();
}
