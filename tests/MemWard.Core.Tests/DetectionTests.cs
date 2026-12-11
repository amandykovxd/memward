using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using MemWard.Testing;
using Xunit;

namespace MemWard.Tests
{
    public sealed class DetectionHubTests
    {
        private static Detection Sample(string source = "test") =>
            new Detection(DetectionKind.Custom, source, "msg", new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc));

        [Fact]
        public void Subscribed_sinks_receive_detections_until_disposed()
        {
            var hub = new DetectionHub();
            var sink = new RecordingSink();
            IDisposable sub = hub.Subscribe(sink);
            hub.Report(Sample());
            sub.Dispose();
            sub.Dispose(); // idempotent
            hub.Report(Sample());
            Assert.Equal(1, sink.Count);
            Assert.Equal(2, hub.ReportedCount);
            Assert.Equal(0, hub.SinkCount);
        }

        [Fact]
        public void A_throwing_sink_does_not_starve_the_others()
        {
            var hub = new DetectionHub();
            var faults = new List<Exception>();
            hub.SinkFaulted += (_, _, ex) => faults.Add(ex);
            using IDisposable bad = hub.Subscribe(_ => throw new InvalidOperationException("boom"));
            var good = new RecordingSink();
            using IDisposable sub = hub.Subscribe(good);

            hub.Report(Sample());

            Assert.Equal(1, good.Count);
            Exception fault = Assert.Single(faults);
            Assert.IsType<InvalidOperationException>(fault);
        }

        [Fact]
        public void Sinks_may_unsubscribe_while_being_notified()
        {
            var hub = new DetectionHub();
            IDisposable? self = null;
            int calls = 0;
            self = hub.Subscribe(_ =>
            {
                calls++;
                self!.Dispose();
            });
            hub.Report(Sample());
            hub.Report(Sample());
            Assert.Equal(1, calls);
        }

        [Fact]
        public void Concurrent_reports_and_subscriptions_are_safe()
        {
            var hub = new DetectionHub();
            var sink = new RecordingSink();
            using IDisposable sub = hub.Subscribe(sink);
            Parallel.For(0, 8, worker =>
            {
                for (int i = 0; i < 2000; i++)
                {
                    hub.Report(Sample());
                    if (i % 100 == 0)
                    {
                        hub.Subscribe(new RecordingSink()).Dispose();
                    }
                }
            });
            Assert.Equal(16000, sink.Count);
            Assert.Equal(16000, hub.ReportedCount);
            Assert.Equal(1, hub.SinkCount);
        }

        [Fact]
        public void Null_arguments_are_rejected()
        {
            var hub = new DetectionHub();
            Assert.Throws<ArgumentNullException>(() => hub.Subscribe((IDetectionSink)null!));
            Assert.Throws<ArgumentNullException>(() => hub.Subscribe((Action<Detection>)null!));
            Assert.Throws<ArgumentNullException>(() => hub.Report(null!));
        }
    }

    public sealed class DetectionTests
    {
        [Fact]
        public void Json_is_stable_and_escaped()
        {
            var data = new Dictionary<string, string> { ["z"] = "1", ["a"] = "quote\" backslash\\ newline\n tab\t ctl\u0001 sep\u2028" };
            var d = new Detection(DetectionKind.SpeedHack, "src", "m\"sg", new DateTime(2026, 2, 3, 4, 5, 6, 789, DateTimeKind.Utc), data);
            Assert.Equal(
                "{\"kind\":\"SpeedHack\",\"source\":\"src\",\"message\":\"m\\\"sg\",\"timestampUtc\":\"2026-02-03T04:05:06.789Z\"," +
                "\"data\":{\"a\":\"quote\\\" backslash\\\\ newline\\n tab\\t ctl\\u0001 sep\\u2028\",\"z\":\"1\"}}",
                d.ToJson());
        }

        [Fact]
        public void Data_is_copied_and_never_null()
        {
            var data = new Dictionary<string, string> { ["k"] = "v" };
            var d = new Detection(DetectionKind.Custom, "s", "m", DateTime.UtcNow, data);
            data["k"] = "changed";
            Assert.Equal("v", d.Data["k"]);
            Assert.Empty(new Detection(DetectionKind.Custom, "s", "m", DateTime.UtcNow).Data);
        }

        [Fact]
        public void Local_timestamps_are_normalised_to_utc()
        {
            var local = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Local);
            var d = new Detection(DetectionKind.Custom, "s", "m", local);
            Assert.Equal(DateTimeKind.Utc, d.TimestampUtc.Kind);
            Assert.Equal(local.ToUniversalTime(), d.TimestampUtc);
        }
    }
}
