using System;
using System.Collections.Generic;
using MemWard.Testing;
using Xunit;

namespace MemWard.Tests
{
    /// <summary>
    /// All tests drive a <see cref="ManualTimeSource"/>; nothing sleeps. "Frames" are simulated by
    /// advancing the wall clock by dt and the suspect clocks by dt * rate.
    /// </summary>
    public sealed class SpeedhackDetectorTests
    {
        private readonly ManualTimeSource _clock = new ManualTimeSource();
        private readonly DetectionHub _hub = new DetectionHub();
        private readonly RecordingSink _sink = new RecordingSink();
        private double _engine = 100.0; // engine clock in seconds, arbitrary origin

        public SpeedhackDetectorTests() => _hub.Subscribe(_sink);

        private SpeedhackDetector Create(Action<SpeedhackDetectorOptions>? configure = null)
        {
            var options = new SpeedhackDetectorOptions();
            configure?.Invoke(options);
            var detector = new SpeedhackDetector(options, _clock, _hub);
            Assert.Equal(SpeedhackSampleResult.Baseline, detector.Sample(_engine));
            return detector;
        }

        /// <summary>Simulates frames for <paramref name="wallSeconds"/> and returns every result.</summary>
        private List<SpeedhackSampleResult> Run(
            SpeedhackDetector detector,
            double wallSeconds,
            double frameSeconds = 1.0 / 60,
            double monotonicRate = 1.0,
            double engineRate = 1.0,
            Func<double>? jitter = null)
        {
            var results = new List<SpeedhackSampleResult>();
            double elapsed = 0;
            while (elapsed < wallSeconds)
            {
                double dt = frameSeconds + (jitter?.Invoke() ?? 0);
                Step(dt, dt * monotonicRate, dt * engineRate);
                results.Add(detector.Sample(_engine));
                elapsed += dt;
            }

            return results;
        }

        private void Step(double wall, double monotonic, double engine)
        {
            _clock.Advance(TimeSpan.FromTicks((long)(wall * TimeSpan.TicksPerSecond)), TimeSpan.FromTicks((long)(monotonic * TimeSpan.TicksPerSecond)));
            _engine += engine;
        }

        // ---- No false positives -----------------------------------------------------------

        [Fact]
        public void Ten_minutes_of_steady_60fps_raises_nothing()
        {
            SpeedhackDetector detector = Create();
            List<SpeedhackSampleResult> results = Run(detector, 600);
            Assert.Equal(0, _sink.Count);
            Assert.DoesNotContain(SpeedhackSampleResult.Strike, results);
            Assert.InRange(detector.LastMonotonicRatio, 0.999, 1.001);
            Assert.InRange(detector.LastEngineRatio, 0.999, 1.001);
        }

        [Fact]
        public void Jittery_frame_times_raise_nothing()
        {
            var rng = new Random(42);
            SpeedhackDetector detector = Create();
            List<SpeedhackSampleResult> results = Run(detector, 600, frameSeconds: 0.02, jitter: () => rng.NextDouble() * 0.08);
            Assert.Equal(0, _sink.Count);
            Assert.DoesNotContain(SpeedhackSampleResult.Strike, results);
        }

        [Theory]
        [InlineData(0.5)]
        [InlineData(1.9)]
        [InlineData(5.0)]
        [InlineData(30.0)]
        public void Frame_hitches_that_stall_every_clock_raise_nothing(double hitchSeconds)
        {
            SpeedhackDetector detector = Create();
            for (int i = 0; i < 20; i++)
            {
                Run(detector, 3);
                Step(hitchSeconds, hitchSeconds, hitchSeconds);
                detector.Sample(_engine);
            }

            Run(detector, 30);
            Assert.Equal(0, _sink.Count);
        }

        [Fact]
        public void Backgrounding_with_monotonic_and_engine_clocks_stopped_raises_nothing()
        {
            // iOS mach_absolute_time and Android CLOCK_MONOTONIC stop while the device sleeps.
            SpeedhackDetector detector = Create();
            Run(detector, 7);
            Step(wall: 3600, monotonic: 0.2, engine: 0);
            Assert.Equal(SpeedhackSampleResult.Discontinuity, detector.Sample(_engine));
            Run(detector, 60);
            Assert.Equal(0, _sink.Count);
        }

        [Fact]
        public void Backgrounding_with_monotonic_running_but_engine_paused_raises_nothing()
        {
            SpeedhackDetector detector = Create();
            Run(detector, 7);
            Step(wall: 120, monotonic: 120, engine: 0.016);
            Assert.Equal(SpeedhackSampleResult.Discontinuity, detector.Sample(_engine));
            Run(detector, 60);
            Assert.Equal(0, _sink.Count);
        }

        [Theory]
        [InlineData(30.0)]
        [InlineData(3600.0)]
        [InlineData(-30.0)]
        [InlineData(-0.5)]
        [InlineData(-3600.0)]
        public void Wall_clock_steps_raise_nothing(double stepSeconds)
        {
            // NTP corrections, the user changing the system time, daylight-saving bugs, ...
            SpeedhackDetector detector = Create();
            Run(detector, 7);
            Step(wall: (1.0 / 60) + stepSeconds, monotonic: 1.0 / 60, engine: 1.0 / 60);
            Assert.Equal(SpeedhackSampleResult.Discontinuity, detector.Sample(_engine));
            Run(detector, 60);
            Assert.Equal(0, _sink.Count);
        }

        [Fact]
        public void Small_backward_wall_step_inside_a_window_raises_nothing()
        {
            SpeedhackDetector detector = Create();
            Run(detector, 2);
            Step(wall: 0.006, monotonic: 0.016, engine: 0.016); // clock stepped back 10 ms
            detector.Sample(_engine);
            Run(detector, 60);
            Assert.Equal(0, _sink.Count);
        }

        [Theory]
        [InlineData(1.0005)] // NTP's maximum slew rate is 500 ppm
        [InlineData(0.9995)]
        [InlineData(1.01)]   // a badly drifting RTC
        public void Gradual_clock_drift_raises_nothing(double rate)
        {
            SpeedhackDetector detector = Create();
            Run(detector, 600, monotonicRate: rate, engineRate: rate);
            Assert.Equal(0, _sink.Count);
        }

        [Fact]
        public void Sampling_slower_than_the_gap_limit_never_completes_a_window()
        {
            // Documented: MaxSampleGapSeconds must exceed the sampling interval.
            SpeedhackDetector detector = Create();
            List<SpeedhackSampleResult> results = Run(detector, 120, frameSeconds: 3.0, monotonicRate: 1.0);
            Assert.All(results, r => Assert.Equal(SpeedhackSampleResult.Discontinuity, r));
        }

        // ---- Detection --------------------------------------------------------------------

        [Theory]
        [InlineData(1.5)]
        [InlineData(2.0)]
        [InlineData(10.0)]
        [InlineData(100.0)]   // 1.6 s of monotonic time per frame: under the gap limit
        [InlineData(1000.0)]  // 16 s per frame: over the gap limit, but the suspect clock is ahead
        public void Accelerated_timers_are_detected(double rate)
        {
            SpeedhackDetector detector = Create();
            List<SpeedhackSampleResult> results = Run(detector, 12, monotonicRate: rate, engineRate: rate);

            Assert.Contains(SpeedhackSampleResult.Detected, results);
            Detection d = Assert.Single(_sink.Detections);
            Assert.Equal(DetectionKind.SpeedHack, d.Kind);
            Assert.Equal("monotonic", d.Data["clock"]);
            Assert.InRange(double.Parse(d.Data["ratio"], System.Globalization.CultureInfo.InvariantCulture), rate * 0.98, rate * 1.02);
        }

        [Fact]
        public void Detection_needs_consecutive_strikes()
        {
            SpeedhackDetector detector = Create();
            List<SpeedhackSampleResult> first = Run(detector, 5.01, monotonicRate: 2);
            Assert.Equal(SpeedhackSampleResult.Strike, first[^1]);
            Assert.Equal(1, detector.Strikes);
            Run(detector, 5.01);
            Assert.Equal(0, detector.Strikes);
            Assert.Equal(0, _sink.Count);
        }

        [Fact]
        public void Slow_motion_is_detected_unless_disabled()
        {
            SpeedhackDetector detector = Create();
            Run(detector, 12, monotonicRate: 0.5, engineRate: 0.5);
            Assert.Equal(1, _sink.CountOf(DetectionKind.SpeedHack));

            _sink.Clear();
            SpeedhackDetector lenient = Create(o => o.DetectSlowdown = false);
            Run(lenient, 30, monotonicRate: 0.5, engineRate: 0.5);
            Assert.Equal(0, _sink.Count);
        }

        [Fact]
        public void Engine_only_manipulation_is_detected()
        {
            SpeedhackDetector detector = Create();
            Run(detector, 12, monotonicRate: 1, engineRate: 3);
            Detection d = Assert.Single(_sink.Detections);
            Assert.Equal("engine", d.Data["clock"]);
            Assert.Equal("3", d.Data["engineRatio"]);
        }

        [Fact]
        public void Without_engine_samples_only_the_monotonic_clock_is_judged()
        {
            var detector = new SpeedhackDetector(null, _clock, _hub);
            detector.Sample();
            for (int i = 0; i < 60 * 12; i++)
            {
                Step(1.0 / 60, 1.0 / 60, 0);
                detector.Sample();
            }

            Assert.Equal(0, _sink.Count);
            Assert.True(double.IsNaN(detector.LastEngineRatio));
        }

        [Fact]
        public void Detected_event_and_hub_receive_the_same_detection()
        {
            SpeedhackDetector detector = Create();
            Detection? fromEvent = null;
            detector.Detected += d => fromEvent = d;
            Run(detector, 12, monotonicRate: 2);
            Assert.Same(Assert.Single(_sink.Detections), fromEvent);
        }

        [Fact]
        public void Sustained_hack_keeps_reporting_every_strike_cycle()
        {
            SpeedhackDetector detector = Create();
            Run(detector, 60, monotonicRate: 2);
            // 5 s windows, 2 strikes each: one detection per ~10 s.
            Assert.InRange(_sink.Count, 5, 6);
        }

        [Fact]
        public void Hack_toggled_every_other_window_evades_the_default_strike_count()
        {
            // Documented trade-off: requiring consecutive strikes suppresses one-off false positives
            // but lets an attacker who knows the window length alternate. StrikesToDetect = 1 catches it.
            SpeedhackDetector detector = Create();
            for (int i = 0; i < 6; i++)
            {
                Run(detector, 5.01, monotonicRate: 2);
                Run(detector, 5.01);
            }

            Assert.Equal(0, _sink.Count);

            SpeedhackDetector strict = Create(o => o.StrikesToDetect = 1);
            Run(strict, 5.01, monotonicRate: 2);
            Assert.Equal(1, _sink.Count);
        }

        [Fact]
        public void Reset_discards_the_baseline_and_strikes()
        {
            SpeedhackDetector detector = Create();
            Run(detector, 5.01, monotonicRate: 2);
            Assert.Equal(1, detector.Strikes);
            detector.Reset();
            Assert.Equal(0, detector.Strikes);
            Assert.Equal(SpeedhackSampleResult.Baseline, detector.Sample(_engine));
        }

        [Fact]
        public void Backwards_engine_clock_is_a_discontinuity()
        {
            SpeedhackDetector detector = Create();
            Run(detector, 2);
            Step(0.016, 0.016, -50);
            Assert.Equal(SpeedhackSampleResult.Discontinuity, detector.Sample(_engine));
        }

        [Fact]
        public void Invalid_options_are_rejected()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new SpeedhackDetector(new SpeedhackDetectorOptions { WindowSeconds = 0 }));
            Assert.Throws<ArgumentOutOfRangeException>(() => new SpeedhackDetector(new SpeedhackDetectorOptions { WindowSeconds = double.NaN }));
            Assert.Throws<ArgumentOutOfRangeException>(() => new SpeedhackDetector(new SpeedhackDetectorOptions { MaxRatio = 1 }));
            Assert.Throws<ArgumentOutOfRangeException>(() => new SpeedhackDetector(new SpeedhackDetectorOptions { MinRatio = 1 }));
            Assert.Throws<ArgumentOutOfRangeException>(() => new SpeedhackDetector(new SpeedhackDetectorOptions { StrikesToDetect = 0 }));
            Assert.Throws<ArgumentOutOfRangeException>(() => new SpeedhackDetector(new SpeedhackDetectorOptions { MaxSampleGapSeconds = -1 }));
            Assert.Throws<ArgumentOutOfRangeException>(() => new SpeedhackDetector().Sample(double.PositiveInfinity));
        }

        [Fact]
        public void Options_are_copied_at_construction()
        {
            var options = new SpeedhackDetectorOptions { StrikesToDetect = 1 };
            var detector = new SpeedhackDetector(options, _clock, _hub);
            options.StrikesToDetect = 100;
            detector.Sample(_engine);
            Run(detector, 5.01, monotonicRate: 2);
            Assert.Equal(1, _sink.Count);
        }

        [Fact]
        public void System_time_source_moves_forward()
        {
            long a = SystemTimeSource.Instance.MonotonicTicks;
            long b = SystemTimeSource.Instance.MonotonicTicks;
            Assert.True(b >= a);
            Assert.InRange(SystemTimeSource.Instance.UtcTicks, DateTime.UtcNow.AddMinutes(-1).Ticks, DateTime.UtcNow.AddMinutes(1).Ticks);
        }
    }
}
