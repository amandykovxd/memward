using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MemWard.Testing;
using Xunit;

namespace MemWard.Reporting.Tests
{
    public sealed class AnticheatReceiverClientTests
    {
        private static AnticheatReceiverClient NewClient(
            FakeReceiver receiver,
            ManualTimeSource? clock = null,
            int maxBatchRecords = 128,
            int maxBatchBytes = 1024 * 1024,
            AnticheatEventOptions? events = null) =>
            new AnticheatReceiverClient(receiver, new AnticheatReceiverOptions
            {
                CollectorId = "game-eu-1",
                MaxBatchRecords = maxBatchRecords,
                MaxBatchBytes = maxBatchBytes,
                TimeSource = clock ?? Records.Clock(),
                Events = events ?? new AnticheatEventOptions(),
            });

        private static Detection[] Detections(int first, int count) =>
            Enumerable.Range(first, count).Select(Records.Numbered).ToArray();

        private static string[] Messages(int first, int count) =>
            Enumerable.Range(first, count).Select(i => Records.Numbered(i).Message).ToArray();

        private static int RecordCount(FakeRequest batch) =>
            Records.Parse(batch.Body!).GetProperty("records").GetArrayLength();

        private static AnticheatTransportResponse ErrorResponse(int status, string code, string message) =>
            new AnticheatTransportResponse(status, "{\"error\":{\"code\":\"" + code + "\",\"message\":\"" + message + "\",\"details\":{}}}");

        [Fact]
        public async Task The_first_flush_registers_sends_the_opening_record_and_a_heartbeat()
        {
            var receiver = new FakeReceiver();
            AnticheatReceiverClient client = NewClient(receiver);
            Assert.Null(client.SessionId);
            Assert.Equal(1, client.PendingRecordCount);
            Assert.Equal(client.ChainSeed, client.AcknowledgedChainHead);

            Assert.Equal(0, await client.FlushAsync());

            string id = client.SessionId!;
            Assert.Equal(
                new[] { "POST /v1/sessions", "POST /v1/sessions/" + id + "/batches", "POST /v1/sessions/" + id + "/heartbeat" },
                receiver.Requests.Select(r => r.Method + " " + r.Path));
            Assert.Equal(
                "{\"chain_algorithm\":\"sha256\",\"chain_seed\":\"" + client.ChainSeed + "\",\"client_session_id\":\""
                + client.ClientSessionId + "\",\"collector_id\":\"game-eu-1\",\"protocol_version\":1,\"schema_version\":5}",
                receiver.Requests[0].Body);
            Assert.Matches("^[0-9a-f]{32}$", client.ClientSessionId);
            FakeReceiver.Session session = Assert.Single(receiver.Sessions);
            Assert.Equal(session.Id, id);
            Assert.Equal("log_segment_opened", Records.Parse(Assert.Single(session.Records)).GetProperty("event").GetString());
            Assert.Equal(1, session.LastHeartbeatSeq);
            Assert.Equal(
                "{\"chain_head\":\"" + session.ChainHead + "\",\"heartbeat_seq\":1,\"last_batch_seq\":1,\"last_event_seq\":1}",
                receiver.Requests[2].Body);
            Assert.Equal(0, client.PendingRecordCount);
            Assert.Equal(session.ChainHead, client.AcknowledgedChainHead);
        }

        [Fact]
        public async Task Collector_ids_are_escaped_in_the_registration()
        {
            var receiver = new FakeReceiver();
            var client = new AnticheatReceiverClient(receiver, new AnticheatReceiverOptions { CollectorId = "studio \"north\"\\eu" });

            await client.FlushAsync();

            Assert.Equal("studio \"north\"\\eu", Assert.Single(receiver.Sessions).CollectorId);
        }

        [Fact]
        public async Task Batches_carry_the_exact_records_and_their_anchors()
        {
            var receiver = new FakeReceiver();
            AnticheatReceiverClient client = NewClient(receiver);
            await client.FlushAsync();
            string previous = client.AcknowledgedChainHead;

            await client.SendAsync(Detections(1, 2));

            JsonElement body = Records.Parse(receiver.Requests.Last(FakeReceiver.IsBatch).Body!);
            Assert.Equal(
                new[] { "batch_seq", "chain_head", "first_event_seq", "last_event_seq", "previous_chain", "records" },
                body.EnumerateObject().Select(p => p.Name));
            Assert.Equal(2, body.GetProperty("batch_seq").GetInt64());
            Assert.Equal(2, body.GetProperty("first_event_seq").GetInt64());
            Assert.Equal(3, body.GetProperty("last_event_seq").GetInt64());
            Assert.Equal(previous, body.GetProperty("previous_chain").GetString());
            string[] records = body.GetProperty("records").EnumerateArray().Select(e => e.GetString()!).ToArray();
            Assert.Equal(receiver.Sessions[0].Records.Skip(1), records);
            Assert.Equal(client.AcknowledgedChainHead, body.GetProperty("chain_head").GetString());
            Assert.Equal(Records.Parse(records[^1]).GetProperty("chain").GetString(), client.AcknowledgedChainHead);
            Assert.Equal(2, client.DeliveredCount);
            Assert.Equal(Messages(1, 2), receiver.DeliveredMessages());
        }

        [Fact]
        public async Task Detections_from_many_calls_form_one_verified_chain()
        {
            var receiver = new FakeReceiver();
            AnticheatReceiverClient client = NewClient(receiver);

            for (int i = 0; i < 5; i++)
            {
                await client.SendAsync(Detections(i * 3, 3));
            }

            Assert.Equal(15, client.DeliveredCount);
            Assert.Equal(Messages(0, 15), receiver.DeliveredMessages());
            Records.VerifyChain(receiver.Sessions[0].Records);
            Assert.Equal(receiver.Sessions[0].ChainHead, client.AcknowledgedChainHead);
        }

        [Fact]
        public async Task Batches_respect_the_record_limit()
        {
            var receiver = new FakeReceiver();
            AnticheatReceiverClient client = NewClient(receiver, maxBatchRecords: 2);

            await client.SendAsync(Detections(1, 5));

            Assert.Equal(new[] { 1, 2, 2, 1 }, receiver.Requests.Where(FakeReceiver.IsBatch).Select(RecordCount));
            Assert.Equal(Messages(1, 5), receiver.DeliveredMessages());
        }

        [Fact]
        public async Task Batches_respect_the_byte_limit()
        {
            var receiver = new FakeReceiver();
            AnticheatReceiverClient client = NewClient(receiver, maxBatchBytes: 1024);
            Detection[] detections = Enumerable.Range(0, 10)
                .Select(i => new Detection(DetectionKind.Custom, "s", i + new string('m', 200), Records.Start))
                .ToArray();

            await client.SendAsync(detections);

            List<FakeRequest> batches = receiver.Requests.Where(FakeReceiver.IsBatch).ToList();
            Assert.True(batches.Count > 4);
            Assert.All(batches, b => Assert.True(Encoding.UTF8.GetByteCount(b.Body!) <= 1024));
            Assert.Equal(detections.Select(d => d.Message), receiver.DeliveredMessages());
        }

        [Fact]
        public async Task A_record_larger_than_the_byte_limit_is_sent_alone()
        {
            var receiver = new FakeReceiver();
            AnticheatReceiverClient client = NewClient(receiver, maxBatchBytes: 1024);
            await client.FlushAsync();

            await client.SendAsync(new[] { new Detection(DetectionKind.Custom, "s", new string('m', 3000), Records.Start), Records.Numbered(1) });

            List<FakeRequest> batches = receiver.Requests.Where(FakeReceiver.IsBatch).Skip(1).ToList();
            Assert.Equal(new[] { 1, 1 }, batches.Select(RecordCount));
            Assert.True(Encoding.UTF8.GetByteCount(batches[0].Body!) > 3000);
            Assert.Equal(2, client.DeliveredCount);
        }

        [Fact]
        public async Task A_batch_whose_answer_was_lost_is_repeated_byte_for_byte_and_not_duplicated()
        {
            var receiver = new FakeReceiver();
            AnticheatReceiverClient client = NewClient(receiver);
            await client.FlushAsync();
            int batches = 0;
            receiver.Faults = r => FakeReceiver.IsBatch(r) && batches++ == 0 ? Fault.DropResponse : Fault.None;

            await client.SendAsync(Detections(1, 3));

            Assert.Equal(3, client.PendingRecordCount);
            Assert.Equal(0, client.DeliveredCount);
            Assert.Equal(4, receiver.Sessions[0].Records.Count);

            Assert.Equal(3, await client.FlushAsync());

            List<FakeRequest> sent = receiver.Requests.Where(FakeReceiver.IsBatch).ToList();
            Assert.Equal(sent[^2].Body, sent[^1].Body);
            Assert.Equal(1, receiver.Duplicates);
            Assert.Equal(Messages(1, 3), receiver.DeliveredMessages());
            Assert.Equal(0, client.PendingRecordCount);
            Assert.Equal(3, client.DeliveredCount);
        }

        [Fact]
        public async Task A_batch_that_never_arrived_is_repeated()
        {
            var receiver = new FakeReceiver();
            AnticheatReceiverClient client = NewClient(receiver);
            await client.FlushAsync();
            int batches = 0;
            receiver.Faults = r => FakeReceiver.IsBatch(r) && batches++ == 0 ? Fault.DropRequest : Fault.None;

            await client.SendAsync(Detections(1, 2));
            Assert.Single(receiver.Sessions[0].Records);

            Assert.Equal(2, await client.FlushAsync());

            List<FakeRequest> sent = receiver.Requests.Where(FakeReceiver.IsBatch).ToList();
            Assert.Equal(sent[^2].Body, sent[^1].Body);
            Assert.Equal(0, receiver.Duplicates);
            Assert.Equal(Messages(1, 2), receiver.DeliveredMessages());
        }

        [Theory]
        [InlineData(500)]
        [InlineData(502)]
        [InlineData(503)]
        [InlineData(408)]
        [InlineData(429)]
        public async Task Transient_answers_are_retried_with_the_same_request(int status)
        {
            var receiver = new FakeReceiver();
            int calls = 0;
            receiver.Override = _ => calls++ == 0 ? ErrorResponse(status, "storage_unavailable", "try later") : null;
            AnticheatReceiverClient client = NewClient(receiver);

            AnticheatReceiverException error = await Assert.ThrowsAsync<AnticheatReceiverException>(() => client.FlushAsync());

            Assert.True(error.IsTransient);
            Assert.Equal(status, error.StatusCode);
            Assert.Equal("storage_unavailable", error.Code);
            Assert.Contains("try later", error.Message, StringComparison.Ordinal);
            Assert.Null(client.Fault);

            await client.FlushAsync();

            Assert.Equal(receiver.Requests[0].Body, receiver.Requests[1].Body);
            Assert.Equal(receiver.Sessions[0].Id, client.SessionId);
        }

        [Fact]
        public async Task Error_pages_that_are_not_JSON_keep_their_status()
        {
            var receiver = new FakeReceiver { Override = _ => new AnticheatTransportResponse(502, "<html>Bad gateway</html>") };
            AnticheatReceiverClient client = NewClient(receiver);

            AnticheatReceiverException error = await Assert.ThrowsAsync<AnticheatReceiverException>(() => client.FlushAsync());

            Assert.Equal("http_502", error.Code);
            Assert.True(error.IsTransient);
        }

        [Fact]
        public async Task New_detections_are_not_taken_while_earlier_records_cannot_be_delivered()
        {
            var receiver = new FakeReceiver { Faults = _ => Fault.DropRequest };
            AnticheatReceiverClient client = NewClient(receiver);
            var reporter = new BufferedDetectionReporter(client.SendAsync);
            reporter.OnDetection(Records.Numbered(1));

            await Assert.ThrowsAsync<IOException>(() => reporter.FlushAsync());

            Assert.Equal(1, reporter.PendingCount);
            Assert.Equal(1, client.PendingRecordCount);

            receiver.Faults = null;
            Assert.Equal(1, await reporter.FlushAsync());
            Assert.Equal(Messages(1, 1), receiver.DeliveredMessages());
        }

        [Fact]
        public async Task A_rejected_request_stops_the_client()
        {
            var receiver = new FakeReceiver { Override = _ => ErrorResponse(401, "authentication_required", "invalid token") };
            AnticheatReceiverClient client = NewClient(receiver);

            AnticheatReceiverException error = await Assert.ThrowsAsync<AnticheatReceiverException>(() => client.FlushAsync());

            Assert.Equal(401, error.StatusCode);
            Assert.Equal("authentication_required", error.Code);
            Assert.False(error.IsTransient);
            Assert.Contains("invalid token", error.Message, StringComparison.Ordinal);
            Assert.Same(error, client.Fault);

            receiver.Override = null;
            AnticheatReceiverException stopped = await Assert.ThrowsAsync<AnticheatReceiverException>(() => client.SendAsync(Detections(1, 1)));
            Assert.Equal("client_stopped", stopped.Code);
            Assert.Same(error, stopped.InnerException);
            await Assert.ThrowsAsync<AnticheatReceiverException>(() => client.HeartbeatAsync());
            Assert.Single(receiver.Requests);
        }

        [Fact]
        public async Task A_rejected_batch_is_reported_by_SendAsync()
        {
            var receiver = new FakeReceiver();
            AnticheatReceiverClient client = NewClient(receiver);
            await client.FlushAsync();
            receiver.Override = r => FakeReceiver.IsBatch(r) ? ErrorResponse(422, "event_chain_invalid", "record chain does not verify") : null;

            AnticheatReceiverException error = await Assert.ThrowsAsync<AnticheatReceiverException>(() => client.SendAsync(Detections(1, 1)));

            Assert.Equal(422, error.StatusCode);
            Assert.Equal("event_chain_invalid", error.Code);
            Assert.Same(error, client.Fault);
        }

        [Theory]
        [InlineData(201, "{\"session_id\":\"not-hex\",\"heartbeat_interval_ms\":15000,\"next_batch_seq\":1,\"next_event_seq\":1,\"chain_head\":\"SEED\"}")]
        [InlineData(201, "{\"session_id\":\"0123456789abcdef0123456789abcdef\",\"heartbeat_interval_ms\":15000,\"next_batch_seq\":1,\"next_event_seq\":1,\"chain_head\":\"" + Records.FixedSeedHex + "\"}")]
        [InlineData(201, "{\"session_id\":\"0123456789abcdef0123456789abcdef\",\"heartbeat_interval_ms\":15000,\"next_batch_seq\":3,\"next_event_seq\":1,\"chain_head\":\"SEED\"}")]
        [InlineData(201, "{\"session_id\":\"0123456789abcdef0123456789abcdef\",\"heartbeat_interval_ms\":10,\"next_batch_seq\":1,\"next_event_seq\":1,\"chain_head\":\"SEED\"}")]
        [InlineData(201, "not json")]
        [InlineData(302, "")]
        public async Task A_response_that_breaks_the_protocol_stops_the_client(int status, string body)
        {
            var receiver = new FakeReceiver();
            AnticheatReceiverClient client = NewClient(receiver);
            receiver.Override = _ => new AnticheatTransportResponse(status, body.Replace("SEED", client.ChainSeed, StringComparison.Ordinal));

            AnticheatReceiverException error = await Assert.ThrowsAsync<AnticheatReceiverException>(() => client.FlushAsync());

            Assert.Equal("response_invalid", error.Code);
            Assert.Equal(0, error.StatusCode);
            Assert.Same(error, client.Fault);
        }

        [Fact]
        public async Task Heartbeats_follow_the_receiver_interval()
        {
            var receiver = new FakeReceiver();
            ManualTimeSource clock = Records.Clock();
            AnticheatReceiverClient client = NewClient(receiver, clock);

            await client.FlushAsync();
            await client.FlushAsync();
            clock.Advance(TimeSpan.FromMilliseconds(FakeReceiver.HeartbeatIntervalMs - 1));
            await client.SendAsync(Detections(1, 1));
            Assert.Single(receiver.Requests, FakeReceiver.IsHeartbeat);

            clock.Advance(TimeSpan.FromMilliseconds(1));
            await client.FlushAsync();

            List<FakeRequest> heartbeats = receiver.Requests.Where(FakeReceiver.IsHeartbeat).ToList();
            Assert.Equal(2, heartbeats.Count);
            Assert.Equal(
                "{\"chain_head\":\"" + client.AcknowledgedChainHead + "\",\"heartbeat_seq\":2,\"last_batch_seq\":2,\"last_event_seq\":2}",
                heartbeats[1].Body);
        }

        [Fact]
        public async Task SendAsync_sends_a_heartbeat_when_one_is_due()
        {
            var receiver = new FakeReceiver();
            ManualTimeSource clock = Records.Clock();
            AnticheatReceiverClient client = NewClient(receiver, clock);
            await client.SendAsync(Detections(1, 1));
            clock.Advance(TimeSpan.FromMilliseconds(FakeReceiver.HeartbeatIntervalMs));

            await client.SendAsync(Detections(2, 1));

            Assert.Equal(2, receiver.Sessions[0].LastHeartbeatSeq);
        }

        [Fact]
        public async Task HeartbeatAsync_returns_the_receiver_clock()
        {
            var receiver = new FakeReceiver();
            AnticheatReceiverClient client = NewClient(receiver);

            Assert.Equal(FakeReceiver.ServerTimeMs, await client.HeartbeatAsync());
            Assert.Equal(FakeReceiver.ServerTimeMs, await client.HeartbeatAsync());

            Assert.Equal(2, receiver.Sessions[0].LastHeartbeatSeq);
        }

        [Fact]
        public async Task A_heartbeat_whose_answer_was_lost_is_repeated_before_the_next_one()
        {
            var receiver = new FakeReceiver();
            AnticheatReceiverClient client = NewClient(receiver);
            await client.FlushAsync();
            int heartbeats = 0;
            receiver.Faults = r => FakeReceiver.IsHeartbeat(r) && heartbeats++ == 0 ? Fault.DropResponse : Fault.None;

            await Assert.ThrowsAsync<IOException>(() => client.HeartbeatAsync());
            Assert.Equal(FakeReceiver.ServerTimeMs, await client.HeartbeatAsync());

            List<FakeRequest> sent = receiver.Requests.Where(FakeReceiver.IsHeartbeat).ToList();
            Assert.Equal(4, sent.Count);
            Assert.Equal(sent[1].Body, sent[2].Body);
            Assert.Equal(1, receiver.Duplicates);
            Assert.Equal(3, receiver.Sessions[0].LastHeartbeatSeq);
        }

        [Fact]
        public async Task An_ended_session_is_replaced_and_pending_detections_move_to_the_new_one()
        {
            var receiver = new FakeReceiver();
            AnticheatReceiverClient client = NewClient(receiver);
            await client.SendAsync(Detections(1, 2));
            string firstSession = client.SessionId!;
            string firstClientSession = client.ClientSessionId;
            string firstSeed = client.ChainSeed;
            receiver.End(firstSession);

            await client.SendAsync(Detections(3, 2));

            Assert.Equal(1, client.SessionRestarts);
            Assert.NotEqual(firstSession, client.SessionId);
            Assert.NotEqual(firstClientSession, client.ClientSessionId);
            Assert.NotEqual(firstSeed, client.ChainSeed);
            Assert.Equal(2, receiver.Sessions.Count);
            Assert.Equal(Messages(1, 4), receiver.DeliveredMessages());
            Records.VerifyChain(receiver.Sessions[1].Records);
            Assert.Equal(4, client.DeliveredCount);
            Assert.Equal(1, receiver.Sessions[1].LastHeartbeatSeq);
        }

        [Fact]
        public async Task Detections_accepted_before_the_session_ended_are_not_sent_again()
        {
            var receiver = new FakeReceiver();
            AnticheatReceiverClient client = NewClient(receiver);
            await client.FlushAsync();
            int batches = 0;
            receiver.Faults = r => FakeReceiver.IsBatch(r) && batches++ == 0 ? Fault.DropResponse : Fault.None;
            await client.SendAsync(Detections(1, 2));
            receiver.End(client.SessionId!);

            await client.SendAsync(Detections(3, 1));

            Assert.Equal(1, client.SessionRestarts);
            Assert.Equal(Messages(1, 3), receiver.DeliveredMessages());
            Assert.Equal(3, client.DeliveredCount);
            Assert.Contains(receiver.Requests, r => r.Method == "GET");
        }

        [Fact]
        public async Task A_restart_waits_while_the_session_status_is_unavailable()
        {
            var receiver = new FakeReceiver();
            AnticheatReceiverClient client = NewClient(receiver);
            var reporter = new BufferedDetectionReporter(client.SendAsync);
            await client.FlushAsync();
            int batches = 0;
            receiver.Faults = r => FakeReceiver.IsBatch(r) && batches++ == 0 ? Fault.DropResponse : Fault.None;
            await client.SendAsync(Detections(1, 2));
            receiver.End(client.SessionId!);
            receiver.Override = r => r.Method == "GET" ? ErrorResponse(503, "storage_unavailable", "down") : null;
            reporter.OnDetection(Records.Numbered(3));

            AnticheatReceiverException error = await Assert.ThrowsAsync<AnticheatReceiverException>(() => reporter.FlushAsync());

            Assert.True(error.IsTransient);
            Assert.Equal(0, client.SessionRestarts);
            Assert.Equal(1, reporter.PendingCount);

            receiver.Override = null;
            Assert.Equal(1, await reporter.FlushAsync());

            Assert.Equal(1, client.SessionRestarts);
            Assert.Equal(Messages(1, 3), receiver.DeliveredMessages());
            Assert.Equal(3, client.DeliveredCount);
        }

        [Fact]
        public async Task Without_the_session_status_unacknowledged_detections_are_sent_again()
        {
            var receiver = new FakeReceiver();
            AnticheatReceiverClient client = NewClient(receiver);
            await client.FlushAsync();
            int batches = 0;
            receiver.Faults = r => FakeReceiver.IsBatch(r) && batches++ == 0 ? Fault.DropResponse : Fault.None;
            await client.SendAsync(Detections(1, 2));
            receiver.End(client.SessionId!);
            receiver.Override = r => r.Method == "GET" ? ErrorResponse(404, "not_found", "no status route") : null;

            await client.SendAsync(Detections(3, 1));

            Assert.Equal(Messages(1, 2).Concat(Messages(1, 3)), receiver.DeliveredMessages());
            Assert.Equal(3, client.DeliveredCount);
        }

        [Fact]
        public async Task A_session_the_receiver_forgot_is_replaced()
        {
            var receiver = new FakeReceiver();
            AnticheatReceiverClient client = NewClient(receiver);
            await client.SendAsync(Detections(1, 1));
            receiver.Forget(client.SessionId!);

            await client.SendAsync(Detections(2, 1));

            Assert.Equal(1, client.SessionRestarts);
            Assert.Equal(Messages(1, 2), receiver.DeliveredMessages());
            Assert.DoesNotContain(receiver.Requests, r => r.Method == "GET");
        }

        [Fact]
        public async Task Every_detection_arrives_exactly_once_despite_failures()
        {
            var random = new Random(20260301);
            var receiver = new FakeReceiver
            {
                Faults = _ => random.Next(10) switch
                {
                    0 => Fault.DropRequest,
                    1 => Fault.DropResponse,
                    2 => Fault.Unavailable,
                    _ => Fault.None,
                },
            };
            ManualTimeSource clock = Records.Clock();
            AnticheatReceiverClient client = NewClient(receiver, clock, maxBatchRecords: 3);
            var reporter = new BufferedDetectionReporter(client.SendAsync, capacity: 10_000, maxBatchSize: 4);
            int next = 0;

            for (int round = 0; round < 300; round++)
            {
                for (int i = random.Next(4); i > 0; i--)
                {
                    reporter.OnDetection(Records.Numbered(next++));
                }

                await Attempt(() => reporter.FlushAsync());
                if (round % 7 == 0)
                {
                    await Attempt(() => client.FlushAsync());
                }

                clock.Advance(TimeSpan.FromSeconds(2));
            }

            receiver.Faults = null;
            await reporter.FlushAsync();
            await client.FlushAsync();

            Assert.True(receiver.Duplicates > 0);
            Assert.Null(client.Fault);
            Assert.Equal(0, reporter.PendingCount);
            Assert.Equal(0, reporter.DroppedCount);
            Assert.Equal(0, client.PendingRecordCount);
            Assert.Equal(next, client.DeliveredCount);
            Assert.Equal(Messages(0, next), receiver.DeliveredMessages());
            FakeReceiver.Session session = Assert.Single(receiver.Sessions);
            Records.VerifyChain(session.Records);

            static async Task Attempt(Func<Task> action)
            {
                try
                {
                    await action();
                }
                catch (Exception ex) when (ex is IOException || (ex is AnticheatReceiverException receiverError && receiverError.IsTransient))
                {
                    // Expected while failures are injected.
                }
            }
        }

        [Fact]
        public async Task Concurrent_calls_are_processed_one_at_a_time()
        {
            var receiver = new FakeReceiver { Yield = true };
            AnticheatReceiverClient client = NewClient(receiver);

            await Task.WhenAll(Enumerable.Range(0, 20).Select(i => client.SendAsync(new[] { Records.Numbered(i) })));
            await client.FlushAsync();

            Assert.Equal(20, client.DeliveredCount);
            Assert.Equal(Messages(0, 20).OrderBy(m => m, StringComparer.Ordinal), receiver.DeliveredMessages().OrderBy(m => m, StringComparer.Ordinal));
            Records.VerifyChain(receiver.Sessions[0].Records);
        }

        [Fact]
        public async Task A_cancelled_call_takes_nothing()
        {
            var receiver = new FakeReceiver();
            AnticheatReceiverClient client = NewClient(receiver);
            using var cancelled = new CancellationTokenSource();
            await cancelled.CancelAsync();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.SendAsync(Detections(1, 1), cancelled.Token));

            Assert.Equal(1, client.PendingRecordCount);
            Assert.Empty(receiver.Requests);
        }

        [Fact]
        public async Task A_call_cancelled_while_waiting_takes_nothing_and_does_not_hold_up_later_calls()
        {
            var receiver = new FakeReceiver();
            var transport = new GatedTransport(receiver);
            var client = new AnticheatReceiverClient(transport, new AnticheatReceiverOptions { CollectorId = "game-eu-1", TimeSource = Records.Clock() });
            using var cancellation = new CancellationTokenSource();
            Task running = client.SendAsync(Detections(1, 1));
            Task waiting = client.SendAsync(Detections(2, 1), cancellation.Token);
            Task later = client.SendAsync(Detections(3, 1));

            await cancellation.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
            transport.Open();
            await Task.WhenAll(running, later);

            Assert.Equal(new[] { "detection 1", "detection 3" }, receiver.DeliveredMessages());
        }

        [Fact]
        public async Task A_failing_severity_mapping_takes_nothing()
        {
            var receiver = new FakeReceiver();
            var events = new AnticheatEventOptions
            {
                Severity = d => d.Source == "bad" ? throw new InvalidOperationException("mapping failed") : AnticheatSeverity.Low,
            };
            AnticheatReceiverClient client = NewClient(receiver, events: events);
            await client.FlushAsync();

            await Assert.ThrowsAsync<InvalidOperationException>(
                () => client.SendAsync(new[] { Records.Numbered(1), new Detection(DetectionKind.Custom, "bad", "m", Records.Start) }));

            Assert.Equal(0, client.PendingRecordCount);
            Assert.Single(receiver.Requests, FakeReceiver.IsBatch);
            Assert.Null(client.Fault);
        }

        [Fact]
        public async Task Arguments_and_options_are_checked()
        {
            var receiver = new FakeReceiver();
            Assert.Throws<ArgumentNullException>(() => new AnticheatReceiverClient(null!, new AnticheatReceiverOptions { CollectorId = "x" }));
            Assert.Throws<ArgumentNullException>(() => new AnticheatReceiverClient(receiver, null!));
            Assert.Throws<ArgumentException>(() => new AnticheatReceiverClient(receiver, new AnticheatReceiverOptions()));
            Assert.Throws<ArgumentException>(() => new AnticheatReceiverClient(receiver, new AnticheatReceiverOptions { CollectorId = new string('c', 256) }));
            Assert.Throws<ArgumentOutOfRangeException>(() => new AnticheatReceiverClient(receiver, new AnticheatReceiverOptions { CollectorId = "x", MaxBatchRecords = 0 }));
            Assert.Throws<ArgumentOutOfRangeException>(() => new AnticheatReceiverClient(receiver, new AnticheatReceiverOptions { CollectorId = "x", MaxBatchRecords = 513 }));
            Assert.Throws<ArgumentOutOfRangeException>(() => new AnticheatReceiverClient(receiver, new AnticheatReceiverOptions { CollectorId = "x", MaxBatchBytes = 1023 }));
            Assert.Throws<ArgumentOutOfRangeException>(() => new AnticheatReceiverClient(receiver, new AnticheatReceiverOptions { CollectorId = "x", MaxBatchBytes = (8 * 1024 * 1024) + 1 }));
            Assert.Throws<ArgumentException>(() => new AnticheatReceiverClient(receiver, new AnticheatReceiverOptions { CollectorId = "x", Events = null! }));
            Assert.Throws<ArgumentException>(() => new AnticheatReceiverClient(receiver, new AnticheatReceiverOptions { CollectorId = "x", TimeSource = null! }));
            Assert.Throws<ArgumentOutOfRangeException>(
                () => new AnticheatReceiverClient(receiver, new AnticheatReceiverOptions { CollectorId = "x", Events = new AnticheatEventOptions { ProcessId = -1 } }));

            AnticheatReceiverClient client = NewClient(receiver);
            await Assert.ThrowsAsync<ArgumentNullException>(() => client.SendAsync(null!));
            await Assert.ThrowsAsync<ArgumentException>(() => client.SendAsync(new Detection[] { null! }));
            Assert.Empty(receiver.Requests);
        }

        /// <summary>Holds every request back until <see cref="Open"/> is called.</summary>
        private sealed class GatedTransport : IAnticheatTransport
        {
            private readonly TaskCompletionSource<bool> _open = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            private readonly IAnticheatTransport _inner;

            internal GatedTransport(IAnticheatTransport inner) => _inner = inner;

            public async Task<AnticheatTransportResponse> SendAsync(string method, string path, string? jsonBody, CancellationToken cancellationToken)
            {
                await _open.Task.WaitAsync(cancellationToken);
                return await _inner.SendAsync(method, path, jsonBody, cancellationToken);
            }

            internal void Open() => _open.SetResult(true);
        }
    }
}
