using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using MemWard.Testing;
using Xunit;

namespace MemWard.Reporting.Tests
{
    public sealed class AnticheatEventLogTests
    {
        // Computed independently with Python's hashlib and accepted by anticheat's tools/verify_log.py.
        internal const string GoldenOpening =
            "{\"seq\":1,\"timestamp\":\"2026-03-01T12:00:00.000Z\",\"severity\":\"info\",\"event\":\"log_segment_opened\",\"pid\":0,"
            + "\"details\":{\"agent\":\"memward\",\"version\":\"0.1.0\",\"schema\":5,\"chain_algorithm\":\"sha256\","
            + "\"chain_seed\":\"000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f\",\"max_bytes\":0,\"generations\":0},"
            + "\"chain\":\"4135bcea498e452832bff4d04089fe2fac0bb593c60c99c1479fccf5e9c41610\"}";

        internal const string GoldenValueTamper =
            "{\"seq\":2,\"timestamp\":\"2026-03-01T12:00:01.250Z\",\"severity\":\"high\",\"event\":\"memward_value_tamper\",\"pid\":4242,"
            + "\"details\":{\"kind\":\"ValueTamper\",\"source\":\"ProtectedInt\",\"message\":\"Protected value failed its integrity check.\",\"data\":{},"
            + "\"reason\":\"value_tamper\",\"source_trust\":\"untrusted_user_mode\",\"verdict\":\"signal_only\"},"
            + "\"chain\":\"f2d39d5b57925f655cbea31002323587724c2bdd3a7277df4d67327885beca4f\"}";

        internal const string GoldenSpeedHack =
            "{\"seq\":3,\"timestamp\":\"2026-03-01T12:00:02.500Z\",\"severity\":\"medium\",\"event\":\"memward_speed_hack\",\"pid\":4242,"
            + "\"details\":{\"kind\":\"SpeedHack\",\"source\":\"SpeedhackDetector\",\"message\":\"Game time ran faster than the wall clock.\","
            + "\"data\":{\"clock\":\"engine\",\"ratio\":\"2.00\",\"reference\":\"wall\",\"windowSeconds\":\"5\"},"
            + "\"reason\":\"speed_hack\",\"source_trust\":\"untrusted_user_mode\",\"verdict\":\"signal_only\"},"
            + "\"chain\":\"75710cf9138f2b0c650a76469377b270dfebbd06c66daa0dd35c5e2a5e02199d\"}";

        internal static Detection GoldenValueTamperDetection() =>
            new Detection(DetectionKind.ValueTamper, "ProtectedInt", "Protected value failed its integrity check.", Records.Start.AddMilliseconds(1250));

        internal static Detection GoldenSpeedHackDetection() =>
            new Detection(
                DetectionKind.SpeedHack,
                "SpeedhackDetector",
                "Game time ran faster than the wall clock.",
                Records.Start.AddMilliseconds(2500),
                new Dictionary<string, string> { ["windowSeconds"] = "5", ["ratio"] = "2.00", ["reference"] = "wall", ["clock"] = "engine" });

        [Fact]
        public void Records_match_the_anticheat_format_byte_for_byte()
        {
            AnticheatEventLog log = Records.FixedLog();

            AnticheatRecord tamper = log.Append(GoldenValueTamperDetection());
            AnticheatRecord speed = log.Append(GoldenSpeedHackDetection());

            Assert.Equal(GoldenOpening, log.Opening.Line);
            Assert.Equal(GoldenValueTamper, tamper.Line);
            Assert.Equal(GoldenSpeedHack, speed.Line);
            Assert.Equal(Records.FixedSeedHex, log.ChainSeed);
            Assert.Equal(3, log.LastSequence);
            Assert.Equal(speed.Chain, log.ChainHead);
            Assert.Equal("75710cf9138f2b0c650a76469377b270dfebbd06c66daa0dd35c5e2a5e02199d", speed.Chain);
            Records.VerifyChain(new[] { log.Opening.Line, tamper.Line, speed.Line });
        }

        [Fact]
        public void Records_describe_themselves()
        {
            AnticheatEventLog log = Records.FixedLog();
            Detection detection = GoldenValueTamperDetection();

            AnticheatRecord record = log.Append(detection);

            Assert.Equal(2, record.Sequence);
            Assert.Equal(AnticheatSeverity.High, record.Severity);
            Assert.Equal("memward_value_tamper", record.EventName);
            Assert.Same(detection, record.Detection);
            Assert.Null(log.Opening.Detection);
            Assert.Equal("log_segment_opened", log.Opening.EventName);
            Assert.Equal(AnticheatSeverity.Info, log.Opening.Severity);
            Assert.Equal(record.Line, record.ToString());
        }

        [Fact]
        public void The_opening_record_carries_a_random_seed_and_the_schema()
        {
            var log = new AnticheatEventLog();
            var other = new AnticheatEventLog();

            JsonElement opening = Records.Parse(log.Opening.Line);
            JsonElement details = opening.GetProperty("details");

            Assert.StartsWith("{\"seq\":1,\"timestamp\":\"", log.Opening.Line, StringComparison.Ordinal);
            Assert.Equal("info", opening.GetProperty("severity").GetString());
            Assert.Equal(0, opening.GetProperty("pid").GetInt32());
            Assert.Equal(AnticheatEventLog.AgentName, details.GetProperty("agent").GetString());
            Assert.Equal(AnticheatEventLog.AgentVersion, details.GetProperty("version").GetString());
            Assert.Equal(5, details.GetProperty("schema").GetInt32());
            Assert.Equal("sha256", details.GetProperty("chain_algorithm").GetString());
            Assert.Equal(log.ChainSeed, details.GetProperty("chain_seed").GetString());
            Assert.Equal(0, details.GetProperty("max_bytes").GetInt64());
            Assert.Equal(0, details.GetProperty("generations").GetInt64());
            Assert.Matches("^[0-9a-f]{64}$", log.ChainSeed);
            Assert.NotEqual(log.ChainSeed, other.ChainSeed);
            Assert.Equal(1, log.LastSequence);
            Assert.Equal(log.Opening.Chain, log.ChainHead);
        }

        [Theory]
        [InlineData(DetectionKind.ValueTamper, "memward_value_tamper", "value_tamper", "high")]
        [InlineData(DetectionKind.SaveTamper, "memward_save_tamper", "save_tamper", "medium")]
        [InlineData(DetectionKind.SaveRollback, "memward_save_rollback", "save_rollback", "medium")]
        [InlineData(DetectionKind.SpeedHack, "memward_speed_hack", "speed_hack", "medium")]
        [InlineData(DetectionKind.Custom, "memward_custom", "custom", "medium")]
        [InlineData((DetectionKind)42, "memward_detection", "unclassified", "medium")]
        public void Each_kind_has_an_event_a_reason_and_a_default_severity(DetectionKind kind, string eventName, string reason, string severity)
        {
            AnticheatEventLog log = Records.FixedLog();

            AnticheatRecord record = log.Append(new Detection(kind, "source", "message", Records.Start));
            JsonElement parsed = Records.Parse(record.Line);
            JsonElement details = parsed.GetProperty("details");

            Assert.Equal(eventName, AnticheatEventLog.EventName(kind));
            Assert.Equal(eventName, parsed.GetProperty("event").GetString());
            Assert.Equal(severity, parsed.GetProperty("severity").GetString());
            Assert.Equal(reason, details.GetProperty("reason").GetString());
            Assert.Equal(kind.ToString(), details.GetProperty("kind").GetString());
            Assert.Equal("untrusted_user_mode", details.GetProperty("source_trust").GetString());
            Assert.Equal("signal_only", details.GetProperty("verdict").GetString());
        }

        [Fact]
        public void Detection_fields_match_Detection_ToJson()
        {
            AnticheatEventLog log = Records.FixedLog();
            var detection = new Detection(
                DetectionKind.SaveRollback,
                "SignedStore",
                "Save generation is older than the rollback anchor.",
                new DateTime(2026, 3, 1, 12, 0, 0, 789, DateTimeKind.Utc).AddTicks(9999),
                new Dictionary<string, string> { ["saveGeneration"] = "3", ["anchorGeneration"] = "7", ["context"] = "slot1" });

            JsonElement record = Records.Parse(log.Append(detection).Line);
            JsonElement reference = Records.Parse(detection.ToJson());
            JsonElement details = record.GetProperty("details");

            Assert.Equal(reference.GetProperty("timestampUtc").GetString(), record.GetProperty("timestamp").GetString());
            Assert.Equal("2026-03-01T12:00:00.789Z", record.GetProperty("timestamp").GetString());
            foreach (string name in new[] { "kind", "source", "message" })
            {
                Assert.Equal(reference.GetProperty(name).GetString(), details.GetProperty(name).GetString());
            }

            Assert.Equal(reference.GetProperty("data").GetRawText(), details.GetProperty("data").GetRawText());
        }

        [Fact]
        public void Data_keys_are_written_in_ordinal_order()
        {
            AnticheatEventLog log = Records.FixedLog();
            var data = new Dictionary<string, string> { ["b"] = "1", ["a"] = "2", ["_"] = "3", ["B"] = "4" };

            string line = log.Append(new Detection(DetectionKind.Custom, "s", "m", Records.Start, data)).Line;

            Assert.Contains("\"data\":{\"B\":\"4\",\"_\":\"3\",\"a\":\"2\",\"b\":\"1\"}", line, StringComparison.Ordinal);
        }

        [Fact]
        public void Strings_are_escaped_and_survive_a_round_trip()
        {
            AnticheatEventLog log = Records.FixedLog();
            const string Tricky = "quote\" backslash\\ newline\n return\r tab\t bell\u0007 nul\0 ls\u2028 ps\u2029 slash/ é 日本 😀";
            var data = new Dictionary<string, string> { [Tricky] = Tricky };

            AnticheatRecord record = log.Append(new Detection(DetectionKind.Custom, Tricky, Tricky, Records.Start, data));
            JsonElement details = Records.Parse(record.Line).GetProperty("details");

            Assert.Equal(Tricky, details.GetProperty("source").GetString());
            Assert.Equal(Tricky, details.GetProperty("message").GetString());
            Assert.Equal(Tricky, details.GetProperty("data").GetProperty(Tricky).GetString());
            Assert.DoesNotContain(record.Line, c => c < 0x20 || c == '\u2028' || c == '\u2029');
            Assert.Contains("\\u2028", record.Line, StringComparison.Ordinal);
            Records.VerifyChain(new[] { log.Opening.Line, record.Line });
        }

        [Fact]
        public void Unpaired_surrogates_are_replaced_so_the_hashed_bytes_are_the_sent_bytes()
        {
            AnticheatEventLog log = Records.FixedLog();

            AnticheatRecord record = log.Append(new Detection(DetectionKind.Custom, "s", "a\uD800b\uDC00c", Records.Start));

            Assert.Equal("a\uFFFDb\uFFFDc", Records.Parse(record.Line).GetProperty("details").GetProperty("message").GetString());
            Records.VerifyChain(new[] { log.Opening.Line, record.Line });
        }

        [Fact]
        public void Oversized_details_are_replaced_as_the_collector_does()
        {
            AnticheatEventLog log = Records.FixedLog();

            AnticheatRecord record = log.Append(new Detection(DetectionKind.SpeedHack, "s", new string('x', 20_000), Records.Start));
            JsonElement parsed = Records.Parse(record.Line);

            Assert.Equal("{\"dropped\":true,\"reason\":\"details_too_large\"}", parsed.GetProperty("details").GetRawText());
            Assert.Equal("memward_speed_hack", parsed.GetProperty("event").GetString());
            Assert.Equal("medium", parsed.GetProperty("severity").GetString());
            Assert.Equal(4242, parsed.GetProperty("pid").GetInt32());
            Records.VerifyChain(new[] { log.Opening.Line, record.Line });
        }

        [Fact]
        public void The_size_limit_applies_to_the_UTF8_bytes_of_the_body()
        {
            int baseline = Encoding.UTF8.GetByteCount(Records.Body(Records.FixedLog().Append(WithMessage(string.Empty)).Line));

            // The largest message that still fits. 'é' is two bytes in UTF-8: counting characters would let more through.
            int room = AnticheatEventLog.MaxBodyBytes - 1 - baseline;
            string largest = new string('é', room / 2) + new string('x', room % 2);
            AnticheatRecord kept = Records.FixedLog().Append(WithMessage(largest));
            AnticheatRecord dropped = Records.FixedLog().Append(WithMessage(largest + "x"));

            Assert.Equal(AnticheatEventLog.MaxBodyBytes - 1, Encoding.UTF8.GetByteCount(Records.Body(kept.Line)));
            Assert.Contains(largest, kept.Line, StringComparison.Ordinal);
            Assert.Contains(AnticheatEventLog.OversizeDetails, dropped.Line, StringComparison.Ordinal);

            static Detection WithMessage(string message) => new Detection(DetectionKind.Custom, "s", message, Records.Start);
        }

        [Fact]
        public void Data_values_that_are_null_are_written_as_null()
        {
            AnticheatEventLog log = Records.FixedLog();
            var data = new Dictionary<string, string> { ["missing"] = null! };

            string line = log.Append(new Detection(DetectionKind.Custom, "s", "m", Records.Start, data)).Line;

            Assert.Contains("\"data\":{\"missing\":null}", line, StringComparison.Ordinal);
        }

        [Fact]
        public void Severity_can_be_chosen_per_detection()
        {
            AnticheatEventLog log = Records.FixedLog(severity: d => d.Source == "server" ? AnticheatSeverity.High : AnticheatSeverity.Low);

            AnticheatRecord low = log.Append(new Detection(DetectionKind.SpeedHack, "client", "m", Records.Start));
            AnticheatRecord high = log.Append(new Detection(DetectionKind.SpeedHack, "server", "m", Records.Start));

            Assert.Equal("low", Records.Parse(low.Line).GetProperty("severity").GetString());
            Assert.Equal("high", Records.Parse(high.Line).GetProperty("severity").GetString());
        }

        [Fact]
        public void An_undefined_severity_is_rejected_without_using_a_sequence_number()
        {
            AnticheatEventLog log = Records.FixedLog(severity: d => d.Source == "bad" ? (AnticheatSeverity)9 : AnticheatSeverity.Low);

            Assert.Throws<ArgumentOutOfRangeException>(() => log.Append(new Detection(DetectionKind.Custom, "bad", "m", Records.Start)));
            AnticheatRecord next = log.Append(new Detection(DetectionKind.Custom, "good", "m", Records.Start));

            Assert.Equal(2, next.Sequence);
            Records.VerifyChain(new[] { log.Opening.Line, next.Line });
        }

        [Fact]
        public void The_process_id_is_configurable_and_defaults_to_the_current_process()
        {
            AnticheatEventLog log = Records.FixedLog(processId: 0);

            string line = log.Append(new Detection(DetectionKind.Custom, "s", "m", Records.Start)).Line;

            Assert.Equal(0, Records.Parse(line).GetProperty("pid").GetInt32());
            Assert.Equal(Environment.ProcessId, new AnticheatEventOptions().ProcessId);
        }

        [Fact]
        public void Options_are_validated_and_copied()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new AnticheatEventLog(new AnticheatEventOptions { ProcessId = -1 }));
            Assert.Throws<ArgumentException>(() => new AnticheatEventLog(new AnticheatEventOptions { TimeSource = null! }));
            Assert.Throws<ArgumentNullException>(() => Records.FixedLog().Append(null!));

            var options = new AnticheatEventOptions { ProcessId = 7, TimeSource = new ManualTimeSource() };
            var log = new AnticheatEventLog(options);
            options.ProcessId = 8;

            string line = log.Append(new Detection(DetectionKind.Custom, "s", "m", Records.Start)).Line;
            Assert.Equal(7, Records.Parse(line).GetProperty("pid").GetInt32());
            Assert.Contains("\"timestamp\":\"2026-01-01T00:00:00.000Z\"", log.Opening.Line, StringComparison.Ordinal);
        }

        [Fact]
        public void Concurrent_appends_form_one_gapless_chain()
        {
            AnticheatEventLog log = Records.FixedLog();
            var records = new ConcurrentBag<AnticheatRecord>();

            Parallel.For(0, 500, i => records.Add(log.Append(Records.Numbered(i))));

            List<AnticheatRecord> ordered = records.OrderBy(r => r.Sequence).ToList();
            Assert.Equal(Enumerable.Range(2, 500).Select(i => (long)i), ordered.Select(r => r.Sequence));
            Records.VerifyChain(new[] { log.Opening.Line }.Concat(ordered.Select(r => r.Line)));
            Assert.Equal(ordered[^1].Chain, log.ChainHead);
        }

        [Fact]
        public void The_agent_version_is_the_package_version()
        {
            string? directory = AppContext.BaseDirectory;
            string? manifest = null;
            while (directory != null && manifest == null)
            {
                string candidate = Path.Combine(directory, "Packages", "com.amandykovxd.memward", "package.json");
                manifest = File.Exists(candidate) ? candidate : null;
                directory = Path.GetDirectoryName(directory);
            }

            Assert.NotNull(manifest);
            JsonElement package = Records.Parse(File.ReadAllText(manifest!));
            Assert.Equal(AnticheatEventLog.AgentVersion, package.GetProperty("version").GetString());
        }
    }
}
