#nullable enable
using System;
using System.Diagnostics;

namespace MemWard
{
    /// <summary>The clocks <see cref="SpeedhackDetector"/> compares. Replaceable for tests.</summary>
    public interface ITimeSource
    {
        /// <summary>A monotonic clock in 100 ns ticks (e.g. <see cref="Stopwatch"/>). Only differences matter.</summary>
        long MonotonicTicks { get; }

        /// <summary>The wall clock in 100 ns ticks since 0001-01-01 UTC (e.g. <see cref="DateTime.UtcNow"/>).</summary>
        long UtcTicks { get; }
    }

    /// <summary>Real clocks: <see cref="Stopwatch.GetTimestamp"/> and <see cref="DateTime.UtcNow"/>.</summary>
    public sealed class SystemTimeSource : ITimeSource
    {
        private static readonly double TicksPerStopwatchTick = (double)TimeSpan.TicksPerSecond / Stopwatch.Frequency;

        private SystemTimeSource()
        {
        }

        /// <summary>The shared instance.</summary>
        public static SystemTimeSource Instance { get; } = new SystemTimeSource();

        /// <inheritdoc />
        public long MonotonicTicks => (long)(Stopwatch.GetTimestamp() * TicksPerStopwatchTick);

        /// <inheritdoc />
        public long UtcTicks => DateTime.UtcNow.Ticks;
    }
}
