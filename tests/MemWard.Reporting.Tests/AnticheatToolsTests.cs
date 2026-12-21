using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MemWard.Testing;
using Xunit;

namespace MemWard.Reporting.Tests
{
    /// <summary>
    /// Checks the output against anticheat's own tools: tools/reference_receiver.py,
    /// tools/telemetry_shipper.py and tools/verify_log.py. See <see cref="AnticheatToolsFactAttribute"/>.
    /// </summary>
    public sealed class AnticheatToolsTests : IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), "memward-anticheat-" + Guid.NewGuid().ToString("N"));

        public AnticheatToolsTests() => Directory.CreateDirectory(_directory);

        public void Dispose()
        {
            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (IOException)
            {
                // A file still open on Windows; the temporary directory is left behind.
            }
            catch (UnauthorizedAccessException)
            {
                // As above.
            }
        }

        private static Detection[] SampleDetections()
        {
            DateTime now = DateTime.UtcNow;
            return new[]
            {
                new Detection(DetectionKind.ValueTamper, "ProtectedInt", "Protected value failed its integrity check.", now),
                new Detection(DetectionKind.SaveTamper, "SignedStore", "Save data failed HMAC verification.", now, new Dictionary<string, string> { ["context"] = "slot \"1\"" }),
                new Detection(
                    DetectionKind.SaveRollback,
                    "SignedStore",
                    "Save generation is older than the rollback anchor.",
                    now,
                    new Dictionary<string, string> { ["saveGeneration"] = "3", ["anchorGeneration"] = "7", ["context"] = "slot1" }),
                new Detection(
                    DetectionKind.SpeedHack,
                    "SpeedhackDetector",
                    "Game time ran faster than the wall clock.",
                    now,
                    new Dictionary<string, string> { ["clock"] = "engine", ["reference"] = "wall", ["ratio"] = "2.00", ["windowSeconds"] = "5" }),
                new Detection(DetectionKind.Custom, "Game", "Escapes: \" \\ \n \t \u0001 \u2028 é 日本 😀", now, new Dictionary<string, string> { ["k\u2029"] = "v\0" }),
                new Detection(DetectionKind.Custom, "Game", new string('x', 20_000), now),
                new Detection((DetectionKind)42, "Game", "A kind this version does not know.", now),
            };
        }

        [AnticheatToolsFact]
        public async Task The_reference_receiver_accepts_what_the_client_sends()
        {
            await using ReferenceReceiver receiver = await ReferenceReceiver.StartAsync(_directory);
            using var transport = new HttpClientAnticheatTransport(receiver.Endpoint, receiver.Token, allowInsecureHttp: true);
            var client = new AnticheatReceiverClient(
                transport,
                new AnticheatReceiverOptions { CollectorId = "memward-test", MaxBatchRecords = 3, TimeSource = new ManualTimeSource() });
            var reporter = new BufferedDetectionReporter(client.SendAsync, maxBatchSize: 2);
            Detection[] detections = SampleDetections();
            foreach (Detection detection in detections)
            {
                reporter.OnDetection(detection);
            }

            Assert.Equal(detections.Length, await reporter.FlushAsync());
            long? serverTime = await client.HeartbeatAsync();

            Assert.Equal(detections.Length, client.DeliveredCount);
            Assert.Equal(0, client.PendingRecordCount);
            Assert.NotNull(serverTime);
            Assert.InRange(
                serverTime!.Value,
                DateTimeOffset.UtcNow.AddMinutes(-10).ToUnixTimeMilliseconds(),
                DateTimeOffset.UtcNow.AddMinutes(10).ToUnixTimeMilliseconds());

            AnticheatTransportResponse status = await transport.SendAsync("GET", "/v1/sessions/" + client.SessionId, null, CancellationToken.None);
            Assert.True(status.StatusCode == 200, status.Body + "\n" + receiver.Log);
            JsonElement session = Records.Parse(status.Body);
            Assert.Equal("active", session.GetProperty("state").GetString());
            Assert.Equal(client.ClientSessionId, session.GetProperty("client_session_id").GetString());
            Assert.Equal("memward-test", session.GetProperty("collector_id").GetString());
            Assert.Equal(5, session.GetProperty("schema_version").GetInt32());
            Assert.Equal(detections.Length + 1, session.GetProperty("last_event_seq").GetInt64());
            Assert.Equal(client.AcknowledgedChainHead, session.GetProperty("chain_head").GetString());
            Assert.Equal(2, session.GetProperty("last_heartbeat_seq").GetInt64());
            Assert.Equal(5, session.GetProperty("last_batch_seq").GetInt64());
        }

        [AnticheatToolsFact]
        public async Task The_reference_receiver_rejects_an_edited_record()
        {
            await using ReferenceReceiver receiver = await ReferenceReceiver.StartAsync(_directory);
            using var http = new HttpClientAnticheatTransport(receiver.Endpoint, receiver.Token, allowInsecureHttp: true);
            var client = new AnticheatReceiverClient(
                new EditingTransport(http, "Speed is normal.", "Speed is fine!!"),
                new AnticheatReceiverOptions { CollectorId = "memward-test" });
            await client.FlushAsync();

            AnticheatReceiverException error = await Assert.ThrowsAsync<AnticheatReceiverException>(
                () => client.SendAsync(new[] { new Detection(DetectionKind.SpeedHack, "SpeedhackDetector", "Speed is normal.", DateTime.UtcNow) }));

            Assert.Equal(422, error.StatusCode);
            Assert.Equal("event_chain_invalid", error.Code);
        }

        [AnticheatToolsFact]
        public async Task verify_log_accepts_the_JSONL_writer_output_and_detects_an_edit()
        {
            string path = Path.Combine(_directory, "events.jsonl");
            using (AnticheatJsonlWriter writer = AnticheatJsonlWriter.Open(path))
            {
                foreach (Detection detection in SampleDetections())
                {
                    writer.OnDetection(detection);
                }
            }

            ProcessResult result = await AnticheatTools.RunAsync("verify_log.py", new[] { path });

            Assert.True(result.ExitCode == 0, result.ToString());
            Assert.Contains("integrity: OK", result.Output, StringComparison.Ordinal);
            Assert.Contains("segments: 1", result.Output, StringComparison.Ordinal);

            string edited = Path.Combine(_directory, "edited.jsonl");
            string original = File.ReadAllText(path, Encoding.UTF8);
            File.WriteAllText(edited, original.Replace("failed HMAC", "passed HMAC", StringComparison.Ordinal), new UTF8Encoding(false));
            ProcessResult rejected = await AnticheatTools.RunAsync("verify_log.py", new[] { edited });

            Assert.True(rejected.ExitCode != 0, rejected.ToString());
        }

        [AnticheatToolsFact]
        public async Task telemetry_shipper_delivers_the_JSONL_writer_output_to_the_reference_receiver()
        {
            await using ReferenceReceiver receiver = await ReferenceReceiver.StartAsync(_directory);
            string path = Path.Combine(_directory, "events.jsonl");
            Detection[] detections = SampleDetections();
            using (AnticheatJsonlWriter writer = AnticheatJsonlWriter.Open(path))
            {
                await writer.WriteAsync(detections);
            }

            // A second run appends a new segment, which the shipper sends as a session of its own.
            using (AnticheatJsonlWriter writer = AnticheatJsonlWriter.Open(path))
            {
                writer.OnDetection(detections[0]);
            }

            ProcessResult result = await AnticheatTools.RunAsync(
                "telemetry_shipper.py",
                new[]
                {
                    "--log", path,
                    "--spool", Path.Combine(_directory, "spool.sqlite3"),
                    "--endpoint", receiver.Endpoint.AbsoluteUri,
                    "--collector-id", "memward-shipper-test",
                    "--allow-insecure-http",
                    "--once",
                },
                new Dictionary<string, string> { ["AC_RECEIVER_TOKEN"] = receiver.Token });

            Assert.True(result.ExitCode == 0, result + "\nreceiver:\n" + receiver.Log);
            string[] lines = result.Output.Trim().Split('\n');
            JsonElement cycle = Records.Parse(lines[^1]);
            Assert.Equal("transport_cycle_completed", cycle.GetProperty("event").GetString());
            Assert.Equal(detections.Length + 3, cycle.GetProperty("records_spooled").GetInt32());
            Assert.Equal(2, cycle.GetProperty("sessions_registered").GetInt32());
            Assert.True(cycle.GetProperty("heartbeat_sent").GetBoolean());
            Assert.Equal(0, cycle.GetProperty("pending_batches").GetInt32());
        }

        /// <summary>Changes request bodies in transit, as a tampering proxy would.</summary>
        private sealed class EditingTransport : IAnticheatTransport
        {
            private readonly IAnticheatTransport _inner;
            private readonly string _from;
            private readonly string _to;

            internal EditingTransport(IAnticheatTransport inner, string from, string to)
            {
                _inner = inner;
                _from = from;
                _to = to;
            }

            public Task<AnticheatTransportResponse> SendAsync(string method, string path, string? jsonBody, CancellationToken cancellationToken) =>
                _inner.SendAsync(method, path, jsonBody?.Replace(_from, _to, StringComparison.Ordinal), cancellationToken);
        }
    }
}
