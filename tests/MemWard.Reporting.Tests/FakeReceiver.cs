using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace MemWard.Reporting.Tests
{
    /// <summary>What happens to one request sent to a <see cref="FakeReceiver"/>.</summary>
    internal enum Fault
    {
        None,

        /// <summary>The request never reaches the receiver; the transport throws.</summary>
        DropRequest,

        /// <summary>The receiver applies the request but the answer is lost; the transport throws.</summary>
        DropResponse,

        /// <summary>HTTP 503 <c>storage_unavailable</c>, without applying the request.</summary>
        Unavailable,
    }

    internal sealed record FakeRequest(string Method, string Path, string? Body);

    /// <summary>
    /// An in-memory receiver following the checks of anticheat's tools/reference_receiver.py
    /// (protocol version 1), with failure injection. Repeated requests count as duplicates only when
    /// byte-identical, which is stricter than the real receiver.
    /// </summary>
    internal sealed class FakeReceiver : IAnticheatTransport
    {
        internal const int HeartbeatIntervalMs = 15_000;

        internal const long ServerTimeMs = 1_772_366_400_000;

        private static readonly Regex ClientSessionIdPattern = new Regex("^[0-9a-f-]{16,64}$");
        private static readonly Regex Sha256Pattern = new Regex("^[0-9a-f]{64}$");
        private static readonly Regex BatchPath = new Regex("^/v1/sessions/([0-9a-f]{32})/batches$");
        private static readonly Regex HeartbeatPath = new Regex("^/v1/sessions/([0-9a-f]{32})/heartbeat$");
        private static readonly Regex StatusPath = new Regex("^/v1/sessions/([0-9a-f]{32})$");

        private readonly object _gate = new object();
        private readonly List<Session> _sessions = new List<Session>();
        private int _created;

        internal List<FakeRequest> Requests { get; } = new List<FakeRequest>();

        /// <summary>Chooses a fault for each request.</summary>
        internal Func<FakeRequest, Fault>? Faults { get; set; }

        /// <summary>Answers a request with a canned response instead of processing it (when not null).</summary>
        internal Func<FakeRequest, AnticheatTransportResponse?>? Override { get; set; }

        /// <summary>Completes every request asynchronously.</summary>
        internal bool Yield { get; set; }

        internal int Duplicates { get; private set; }

        internal IReadOnlyList<Session> Sessions
        {
            get
            {
                lock (_gate)
                {
                    return _sessions.ToList();
                }
            }
        }

        /// <summary>The detection messages the receiver accepted, in order, across sessions.</summary>
        internal List<string> DeliveredMessages() =>
            Sessions.SelectMany(s => s.Records)
                .Select(Records.Parse)
                .Where(r => r.GetProperty("event").GetString() != "log_segment_opened")
                .Select(r => r.GetProperty("details").GetProperty("message").GetString()!)
                .ToList();

        internal static bool IsBatch(FakeRequest request) => BatchPath.IsMatch(request.Path);

        internal static bool IsHeartbeat(FakeRequest request) => HeartbeatPath.IsMatch(request.Path);

        /// <summary>Ends a session, as the receiver does when heartbeats stop.</summary>
        internal void End(string sessionId, string state = "heartbeat_timeout")
        {
            lock (_gate)
            {
                _sessions.Single(s => s.Id == sessionId).State = state;
            }
        }

        /// <summary>Forgets a session, as a receiver whose database was reset.</summary>
        internal void Forget(string sessionId)
        {
            lock (_gate)
            {
                _sessions.Single(s => s.Id == sessionId).Forgotten = true;
            }
        }

        public async Task<AnticheatTransportResponse> SendAsync(string method, string path, string? jsonBody, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Yield)
            {
                await Task.Yield();
            }

            var request = new FakeRequest(method, path, jsonBody);
            lock (_gate)
            {
                Requests.Add(request);
                Fault fault = Faults?.Invoke(request) ?? Fault.None;
                switch (fault)
                {
                    case Fault.DropRequest:
                        throw new IOException("Connection refused (simulated).");
                    case Fault.Unavailable:
                        return Error(503, "storage_unavailable", "simulated outage");
                }

                AnticheatTransportResponse response = Override?.Invoke(request) ?? Handle(request);
                if (fault == Fault.DropResponse)
                {
                    throw new IOException("Connection reset (simulated).");
                }

                return response;
            }
        }

        private static AnticheatTransportResponse Json(int status, Dictionary<string, object?> body) =>
            new AnticheatTransportResponse(status, JsonSerializer.Serialize(body));

        private static AnticheatTransportResponse Error(int status, string code, string message, Dictionary<string, object?>? details = null) =>
            Json(status, new Dictionary<string, object?>
            {
                ["error"] = new Dictionary<string, object?> { ["code"] = code, ["message"] = message, ["details"] = details ?? new Dictionary<string, object?>() },
            });

        private static long Integer(JsonElement body, string name, long minimum)
        {
            if (!body.TryGetProperty(name, out JsonElement value) || value.ValueKind != JsonValueKind.Number
                || !value.TryGetInt64(out long number) || number < minimum)
            {
                throw new FormatException(name + " is invalid");
            }

            return number;
        }

        private static string Text(JsonElement body, string name, Regex? pattern = null, int maxLength = 255)
        {
            if (!body.TryGetProperty(name, out JsonElement value) || value.ValueKind != JsonValueKind.String)
            {
                throw new FormatException(name + " is invalid");
            }

            string text = value.GetString()!;
            if (text.Length == 0 || text.Length > maxLength || (pattern != null && !pattern.IsMatch(text)))
            {
                throw new FormatException(name + " is invalid");
            }

            return text;
        }

        private AnticheatTransportResponse Handle(FakeRequest request)
        {
            Match match;
            try
            {
                if (request.Method == "POST" && request.Path == "/v1/sessions")
                {
                    return Register(Records.Parse(request.Body!), request.Body!);
                }

                if (request.Method == "POST" && (match = BatchPath.Match(request.Path)).Success)
                {
                    return Batch(Find(match.Groups[1].Value), Records.Parse(request.Body!), request.Body!);
                }

                if (request.Method == "POST" && (match = HeartbeatPath.Match(request.Path)).Success)
                {
                    return Heartbeat(Find(match.Groups[1].Value), Records.Parse(request.Body!), request.Body!);
                }

                if (request.Method == "GET" && request.Body is null && (match = StatusPath.Match(request.Path)).Success)
                {
                    return Status(Find(match.Groups[1].Value));
                }

                return Error(404, "not_found", "unknown route");
            }
            catch (KeyNotFoundException)
            {
                return Error(404, "session_not_found", "session was not found");
            }
            catch (Exception ex) when (ex is FormatException || ex is JsonException)
            {
                return Error(400, "request_invalid", ex.Message);
            }
        }

        private Session Find(string id) =>
            _sessions.FirstOrDefault(s => s.Id == id && !s.Forgotten) ?? throw new KeyNotFoundException(id);

        private AnticheatTransportResponse Register(JsonElement body, string raw)
        {
            if (Integer(body, "protocol_version", 1) != 1 || body.TryGetProperty("requested_session_id", out _))
            {
                throw new FormatException("unsupported registration");
            }

            string clientSessionId = Text(body, "client_session_id", ClientSessionIdPattern, 64);
            string collectorId = Text(body, "collector_id");
            long schema = Integer(body, "schema_version", 4);
            if (schema > 5 || Text(body, "chain_algorithm", maxLength: 32) != "sha256")
            {
                throw new FormatException("unsupported schema or chain algorithm");
            }

            string seed = Text(body, "chain_seed", Sha256Pattern, 64);
            Session? existing = _sessions.FirstOrDefault(s => s.ClientSessionId == clientSessionId);
            if (existing != null)
            {
                if (existing.RegistrationBody != raw)
                {
                    return Error(409, "client_session_conflict", "client_session_id was already registered with different metadata");
                }

                Duplicates++;
                return SessionResponse(200, existing, duplicate: true);
            }

            var session = new Session(
                (++_created).ToString("x32", CultureInfo.InvariantCulture),
                clientSessionId,
                collectorId,
                schema,
                seed,
                raw);
            _sessions.Add(session);
            return SessionResponse(201, session, duplicate: false);
        }

        private static AnticheatTransportResponse SessionResponse(int status, Session session, bool duplicate) =>
            Json(status, new Dictionary<string, object?>
            {
                ["chain_head"] = session.ChainHead,
                ["duplicate"] = duplicate,
                ["heartbeat_interval_ms"] = HeartbeatIntervalMs,
                ["next_batch_seq"] = session.LastBatchSeq + 1,
                ["next_event_seq"] = session.LastEventSeq + 1,
                ["protocol_version"] = 1,
                ["session_id"] = session.Id,
            });

        private AnticheatTransportResponse Batch(Session session, JsonElement body, string raw)
        {
            long batchSeq = Integer(body, "batch_seq", 1);
            long firstEventSeq = Integer(body, "first_event_seq", 1);
            long lastEventSeq = Integer(body, "last_event_seq", 1);
            string previousChain = Text(body, "previous_chain", Sha256Pattern, 64);
            string claimedHead = Text(body, "chain_head", Sha256Pattern, 64);
            if (!body.TryGetProperty("records", out JsonElement recordArray) || recordArray.ValueKind != JsonValueKind.Array
                || recordArray.GetArrayLength() < 1 || recordArray.GetArrayLength() > 512)
            {
                throw new FormatException("records must contain 1 to 512 records");
            }

            if (session.State != "active")
            {
                return Error(409, "session_terminal", "terminal sessions cannot accept additional batches", new Dictionary<string, object?> { ["state"] = session.State });
            }

            if (session.Batches.TryGetValue(batchSeq, out string? previous))
            {
                if (previous != raw)
                {
                    return Error(409, "batch_idempotency_conflict", "batch sequence was already accepted with different content");
                }

                Duplicates++;
                return BatchResponse(200, session, batchSeq, duplicate: true);
            }

            if (batchSeq != session.LastBatchSeq + 1)
            {
                return Error(409, "batch_sequence_gap", "batch sequence is missing or reordered");
            }

            if (firstEventSeq != session.LastEventSeq + 1)
            {
                return Error(409, "event_sequence_gap", "event sequence is missing or reordered");
            }

            if (previousChain != session.ChainHead)
            {
                return Error(409, "anchor_mismatch", "batch does not continue from the remotely anchored chain head");
            }

            var lines = new List<string>();
            byte[] chain = Convert.FromHexString(previousChain);
            long expected = firstEventSeq;
            foreach (JsonElement element in recordArray.EnumerateArray())
            {
                string line = element.GetString() ?? throw new FormatException("records must be strings");
                string? problem = Verify(session, line, expected, ref chain);
                if (problem != null)
                {
                    return Error(422, "event_chain_invalid", problem);
                }

                lines.Add(line);
                expected++;
            }

            if (expected - 1 != lastEventSeq)
            {
                return Error(400, "last_event_seq_invalid", "last_event_seq does not match the retained records");
            }

            if (Convert.ToHexStringLower(chain) != claimedHead)
            {
                return Error(422, "chain_head_invalid", "chain_head does not match the retained records");
            }

            session.Records.AddRange(lines);
            session.Batches[batchSeq] = raw;
            session.LastBatchSeq = batchSeq;
            session.LastEventSeq = lastEventSeq;
            session.ChainHead = claimedHead;
            return BatchResponse(202, session, batchSeq, duplicate: false);
        }

        private static string? Verify(Session session, string line, long expected, ref byte[] chain)
        {
            int marker = line.LastIndexOf(Records.ChainMarker, StringComparison.Ordinal);
            if (marker < 0)
            {
                return "record has no chain";
            }

            string suffix = line.Substring(marker + Records.ChainMarker.Length);
            if (suffix.Length != 66 || !suffix.EndsWith("\"}", StringComparison.Ordinal) || !Sha256Pattern.IsMatch(suffix.AsSpan(0, 64)))
            {
                return "record chain suffix is malformed";
            }

            JsonElement record;
            try
            {
                record = Records.Parse(line);
            }
            catch (JsonException)
            {
                return "record is not JSON";
            }

            if (!record.TryGetProperty("seq", out JsonElement seq) || seq.GetInt64() != expected)
            {
                return "record sequence is wrong";
            }

            if (expected == 1)
            {
                JsonElement details = record.GetProperty("details");
                if (record.GetProperty("event").GetString() != "log_segment_opened"
                    || details.GetProperty("chain_seed").GetString() != session.ChainSeed
                    || details.GetProperty("schema").GetInt64() != session.Schema)
                {
                    return "a session must begin with log_segment_opened carrying its seed and schema";
                }
            }

            byte[] body = Encoding.UTF8.GetBytes(line.Substring(0, marker));
            byte[] input = chain.Concat(body).ToArray();
            chain = SHA256.HashData(input);
            return Convert.ToHexStringLower(chain) == suffix.Substring(0, 64) ? null : "record chain does not verify";
        }

        private static AnticheatTransportResponse BatchResponse(int status, Session session, long batchSeq, bool duplicate) =>
            Json(status, new Dictionary<string, object?>
            {
                ["accepted"] = true,
                ["batch_seq"] = batchSeq,
                ["chain_head"] = session.ChainHead,
                ["duplicate"] = duplicate,
                ["next_batch_seq"] = session.LastBatchSeq + 1,
                ["next_event_seq"] = session.LastEventSeq + 1,
                ["session_id"] = session.Id,
            });

        private AnticheatTransportResponse Heartbeat(Session session, JsonElement body, string raw)
        {
            long heartbeatSeq = Integer(body, "heartbeat_seq", 1);
            long lastBatchSeq = Integer(body, "last_batch_seq", 0);
            long lastEventSeq = Integer(body, "last_event_seq", 0);
            string chainHead = Text(body, "chain_head", Sha256Pattern, 64);
            if (session.State != "active")
            {
                return Error(409, "session_terminal", "terminal sessions cannot accept heartbeats", new Dictionary<string, object?> { ["state"] = session.State });
            }

            if (session.Heartbeats.TryGetValue(heartbeatSeq, out string? previous))
            {
                if (previous != raw)
                {
                    return Error(409, "heartbeat_idempotency_conflict", "heartbeat sequence was already accepted with different content");
                }

                Duplicates++;
                return Json(200, new Dictionary<string, object?> { ["accepted"] = true, ["duplicate"] = true, ["heartbeat_seq"] = heartbeatSeq });
            }

            if (heartbeatSeq != session.LastHeartbeatSeq + 1)
            {
                return Error(409, "heartbeat_sequence_gap", "heartbeat sequence is missing or reordered");
            }

            if (lastBatchSeq != session.LastBatchSeq || lastEventSeq != session.LastEventSeq || chainHead != session.ChainHead)
            {
                return Error(409, "heartbeat_anchor_mismatch", "heartbeat does not match the remotely anchored session state");
            }

            session.Heartbeats[heartbeatSeq] = raw;
            session.LastHeartbeatSeq = heartbeatSeq;
            return Json(202, new Dictionary<string, object?>
            {
                ["accepted"] = true,
                ["duplicate"] = false,
                ["heartbeat_seq"] = heartbeatSeq,
                ["server_time_ms"] = ServerTimeMs,
            });
        }

        private static AnticheatTransportResponse Status(Session session) =>
            Json(200, new Dictionary<string, object?>
            {
                ["session_id"] = session.Id,
                ["client_session_id"] = session.ClientSessionId,
                ["collector_id"] = session.CollectorId,
                ["schema_version"] = session.Schema,
                ["last_batch_seq"] = session.LastBatchSeq,
                ["last_event_seq"] = session.LastEventSeq,
                ["last_heartbeat_seq"] = session.LastHeartbeatSeq,
                ["chain_head"] = session.ChainHead,
                ["state"] = session.State,
            });

        internal sealed class Session
        {
            internal Session(string id, string clientSessionId, string collectorId, long schema, string chainSeed, string registrationBody)
            {
                Id = id;
                ClientSessionId = clientSessionId;
                CollectorId = collectorId;
                Schema = schema;
                ChainSeed = chainSeed;
                ChainHead = chainSeed;
                RegistrationBody = registrationBody;
            }

            internal string Id { get; }

            internal string ClientSessionId { get; }

            internal string CollectorId { get; }

            internal long Schema { get; }

            internal string ChainSeed { get; }

            internal string RegistrationBody { get; }

            internal string ChainHead { get; set; }

            internal long LastBatchSeq { get; set; }

            internal long LastEventSeq { get; set; }

            internal long LastHeartbeatSeq { get; set; }

            internal string State { get; set; } = "active";

            internal bool Forgotten { get; set; }

            internal List<string> Records { get; } = new List<string>();

            internal Dictionary<long, string> Batches { get; } = new Dictionary<long, string>();

            internal Dictionary<long, string> Heartbeats { get; } = new Dictionary<long, string>();
        }
    }
}
