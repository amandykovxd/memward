#nullable enable
using System;

namespace MemWard.Testing
{
    /// <summary>A clock you advance by hand, for deterministic <see cref="SpeedhackDetector"/> tests.</summary>
    public sealed class ManualTimeSource : ITimeSource
    {
        /// <summary>Creates a source starting at an arbitrary fixed wall-clock instant.</summary>
        public ManualTimeSource()
            : this(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).Ticks, 0)
        {
        }

        /// <summary>Creates a source with explicit starting values.</summary>
        public ManualTimeSource(long utcTicks, long monotonicTicks)
        {
            UtcTicks = utcTicks;
            MonotonicTicks = monotonicTicks;
        }

        /// <inheritdoc />
        public long MonotonicTicks { get; set; }

        /// <inheritdoc />
        public long UtcTicks { get; set; }

        /// <summary>Advances both clocks by the same amount.</summary>
        public void Advance(TimeSpan elapsed) => Advance(elapsed, elapsed);

        /// <summary>Advances each clock by its own amount (either may be negative).</summary>
        public void Advance(TimeSpan wallClock, TimeSpan monotonic)
        {
            UtcTicks += wallClock.Ticks;
            MonotonicTicks += monotonic.Ticks;
        }
    }
}
