#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MemWard.Reporting
{
    /// <summary>Settings for <see cref="AnticheatReceiverClient"/>.</summary>
    public sealed class AnticheatReceiverOptions
    {
        /// <summary>
        /// The deployment identity sent as <c>collector_id</c>, 1 to 255 characters. It is not a credential.
        /// Use an ID the receiver does not list as a trusted collector (<c>--trusted-collector</c>): sessions
        /// of trusted collectors need a collector attestation, which MemWard cannot produce.
        /// </summary>
        public string CollectorId { get; set; } = string.Empty;

        /// <summary>Most records per batch request, 1 to 512 (the receiver's limit). Default 128, as in the anticheat shipper.</summary>
        public int MaxBatchRecords { get; set; } = 128;

        /// <summary>
        /// Largest batch request body in bytes, 1024 to 8 MiB (the receiver's limit). Default 1 MiB, as in the
        /// anticheat shipper. A single record larger than this is still sent, alone.
        /// </summary>
        public int MaxBatchBytes { get; set; } = 1024 * 1024;

        /// <summary>How detections become events.</summary>
        public AnticheatEventOptions Events { get; set; } = new AnticheatEventOptions();

        /// <summary>The clock whose monotonic part decides when a heartbeat is due. Default: the system clock.</summary>
        public ITimeSource TimeSource { get; set; } = SystemTimeSource.Instance;

        internal AnticheatReceiverOptions ValidatedCopy()
        {
            if (string.IsNullOrEmpty(CollectorId) || CollectorId.Length > 255)
            {
                throw new ArgumentException("CollectorId must contain 1 to 255 characters.", nameof(CollectorId));
            }

            if (MaxBatchRecords < 1 || MaxBatchRecords > 512)
            {
                throw new ArgumentOutOfRangeException(nameof(MaxBatchRecords), "MaxBatchRecords must be between 1 and 512.");
            }

            if (MaxBatchBytes < 1024 || MaxBatchBytes > 8 * 1024 * 1024)
            {
                throw new ArgumentOutOfRangeException(nameof(MaxBatchBytes), "MaxBatchBytes must be between 1024 and 8388608.");
            }

            if (Events is null)
            {
                throw new ArgumentException("Events must not be null.", nameof(Events));
            }

            if (TimeSource is null)
            {
                throw new ArgumentException("TimeSource must not be null.", nameof(TimeSource));
            }

            return new AnticheatReceiverOptions
            {
                CollectorId = CollectorId,
                MaxBatchRecords = MaxBatchRecords,
                MaxBatchBytes = MaxBatchBytes,
                Events = Events.ValidatedCopy(),
                TimeSource = TimeSource,
            };
        }
    }

    /// <summary>
    /// Delivers detections to an anticheat telemetry receiver (<c>tools/reference_receiver.py</c> in
    /// github.com/amandykovxd/anticheat, or a server implementing the same protocol, version 1): it
    /// registers a session, sends the hash-chained records of an <see cref="AnticheatEventLog"/> in
    /// ordered batches, and keeps the session alive with heartbeats.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Pass <see cref="SendAsync"/> to a <see cref="BufferedDetectionReporter"/>, and call
    /// <see cref="FlushAsync"/> regularly, more often than the receiver's heartbeat interval (15 s by
    /// default): it sends heartbeats and retries anything still pending. Nothing runs in the background,
    /// and the client does not switch threads.
    /// </para>
    /// <para>
    /// Within a session the receiver gets every record exactly once: a request that may have reached it
    /// (no answer, a timeout, HTTP 5xx, 408 or 429) is repeated byte for byte before anything else is
    /// sent, and the receiver answers repeats with <c>duplicate</c>. Any other 4xx answer, or a response
    /// that breaks the protocol, stops the client: every later call throws, and a new client is needed
    /// once the cause is fixed. When the receiver ends the session (for example after missed heartbeats,
    /// <c>session_terminal</c>), the client starts a new session with a new chain and moves into it the
    /// detections the receiver had not accepted; it asks the receiver how far the old session got, and if
    /// that fails it re-sends everything not acknowledged.
    /// </para>
    /// <para>Thread-safe: concurrent calls are processed one at a time.</para>
    /// </remarks>
#pragma warning disable CA1001 // The SemaphoreSlim needs disposing only after AvailableWaitHandle is used, which this class never does.
    public sealed class AnticheatReceiverClient
#pragma warning restore CA1001
    {
        // A batch body without its records: the fixed text plus three numbers of up to 19 digits.
        private const int BatchEnvelopeBytes = 320;

        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        private readonly IAnticheatTransport _transport;
        private readonly AnticheatReceiverOptions _options;
        private readonly SemaphoreSlim _io = new SemaphoreSlim(1, 1);
        private readonly object _gate = new object();
        private Session _session;
        private AnticheatReceiverException? _fault;
        private long _delivered;
        private int _restarts;

        /// <summary>Creates a client. Nothing is sent until the first call.</summary>
        /// <param name="transport">Carries the requests to the receiver.</param>
        /// <param name="options">Settings; <see cref="AnticheatReceiverOptions.CollectorId"/> is required.</param>
        public AnticheatReceiverClient(IAnticheatTransport transport, AnticheatReceiverOptions options)
        {
            _transport = transport ?? throw new ArgumentNullException(nameof(transport));
            if (options is null)
            {
                throw new ArgumentNullException(nameof(options));
            }

            _options = options.ValidatedCopy();
            _session = new Session(_options.Events);
        }

        /// <summary>The <c>client_session_id</c> of the current session. A restarted session gets a new one.</summary>
        public string ClientSessionId
        {
            get
            {
                lock (_gate)
                {
                    return _session.ClientSessionId;
                }
            }
        }

        /// <summary>The session ID the receiver assigned, or <c>null</c> before the session is registered.</summary>
        public string? SessionId
        {
            get
            {
                lock (_gate)
                {
                    return _session.ServerId;
                }
            }
        }

        /// <summary>The current session's chain seed (in its <c>log_segment_opened</c> record).</summary>
        public string ChainSeed
        {
            get
            {
                lock (_gate)
                {
                    return _session.Log.ChainSeed;
                }
            }
        }

        /// <summary>The <c>chain</c> value of the last record the receiver acknowledged (the seed before any).</summary>
        public string AcknowledgedChainHead
        {
            get
            {
                lock (_gate)
                {
                    return _session.AckedChain;
                }
            }
        }

        /// <summary>Records in the hash chain that the receiver has not acknowledged yet.</summary>
        public int PendingRecordCount
        {
            get
            {
                lock (_gate)
                {
                    return _session.Pending.Count;
                }
            }
        }

        /// <summary>Detections the receiver has acknowledged since the client was created.</summary>
        public long DeliveredCount => Interlocked.Read(ref _delivered);

        /// <summary>How many times the receiver ended a session and the client started a new one.</summary>
        public int SessionRestarts => Volatile.Read(ref _restarts);

        /// <summary>The permanent error that stopped the client, or <c>null</c> while it is working.</summary>
        public AnticheatReceiverException? Fault => Volatile.Read(ref _fault);

        /// <summary>
        /// Adds detections to the hash chain and delivers them, with a heartbeat if one is due. Its
        /// signature matches the delegate of <see cref="BufferedDetectionReporter"/>:
        /// <c>new BufferedDetectionReporter(client.SendAsync)</c>.
        /// </summary>
        /// <remarks>
        /// Records already in the chain are delivered first. If that fails, the call throws without taking
        /// the new detections, so a <see cref="BufferedDetectionReporter"/> keeps them and offers them again.
        /// Once taken, detections are part of the chain and must be delivered exactly as they are: if
        /// delivering them fails with an error that is not permanent, this call returns normally, they stay
        /// pending, and the next call repeats the request and reports the error.
        /// </remarks>
        /// <exception cref="AnticheatReceiverException">The receiver rejected a request, or the client has stopped.</exception>
        public async Task SendAsync(IReadOnlyList<Detection> detections, CancellationToken cancellationToken = default)
        {
            if (detections is null)
            {
                throw new ArgumentNullException(nameof(detections));
            }

            for (int i = 0; i < detections.Count; i++)
            {
                if (detections[i] is null)
                {
                    throw new ArgumentException("Detections must not contain null.", nameof(detections));
                }
            }

            await _io.WaitAsync(cancellationToken);
            try
            {
                ThrowIfStopped();
                await WithRestartAsync(DeliverPendingAsync, cancellationToken);
                Accept(detections);
                try
                {
                    await WithRestartAsync(FlushCoreAsync, cancellationToken);
                }
#pragma warning disable CA1031 // The detections are in the chain: handing them back would chain them twice.
                catch (Exception) when (Volatile.Read(ref _fault) is null)
#pragma warning restore CA1031
                {
                    // Kept pending; the next call repeats the request and reports the error.
                }
            }
            finally
            {
                _io.Release();
            }
        }

        /// <summary>
        /// Registers the session if needed (the first call sends <c>log_segment_opened</c> even without
        /// detections), delivers every pending record, and sends a heartbeat if one is due. Call it more
        /// often than the receiver's heartbeat interval.
        /// </summary>
        /// <returns>The number of detections the receiver acknowledged during the call.</returns>
        /// <exception cref="AnticheatReceiverException">The receiver rejected a request, or the client has stopped.</exception>
        public async Task<int> FlushAsync(CancellationToken cancellationToken = default)
        {
            await _io.WaitAsync(cancellationToken);
            try
            {
                ThrowIfStopped();
                long before = Interlocked.Read(ref _delivered);
                await WithRestartAsync(FlushCoreAsync, cancellationToken);
                return (int)(Interlocked.Read(ref _delivered) - before);
            }
            finally
            {
                _io.Release();
            }
        }

        /// <summary>Delivers every pending record, then sends a heartbeat now.</summary>
        /// <returns>
        /// The receiver's clock (<c>server_time_ms</c>, Unix milliseconds) from its answer, or <c>null</c> if
        /// it did not include one. Divided by 1000, it can be passed to
        /// <see cref="SpeedhackDetector.AddServerTime(double)"/>.
        /// </returns>
        /// <exception cref="AnticheatReceiverException">The receiver rejected a request, or the client has stopped.</exception>
        public async Task<long?> HeartbeatAsync(CancellationToken cancellationToken = default)
        {
            await _io.WaitAsync(cancellationToken);
            try
            {
                ThrowIfStopped();
                long? serverTimeMs = null;
                await WithRestartAsync(
                    async ct => serverTimeMs = await SendHeartbeatAsync(ct),
                    cancellationToken);
                return serverTimeMs;
            }
            finally
            {
                _io.Release();
            }
        }

        private async Task FlushCoreAsync(CancellationToken cancellationToken)
        {
            await DeliverPendingAsync(cancellationToken);
            if (HeartbeatDue())
            {
                await SendHeartbeatAsync(cancellationToken);
            }
        }

        private async Task WithRestartAsync(Func<CancellationToken, Task> operation, CancellationToken cancellationToken)
        {
            try
            {
                await operation(cancellationToken);
            }
            catch (AnticheatReceiverException ex) when (IsSessionGone(ex))
            {
                await RestartAsync(ex, cancellationToken);
                await operation(cancellationToken);
            }
        }

        private async Task DeliverPendingAsync(CancellationToken cancellationToken)
        {
            while (true)
            {
                Session session = _session;
                if (session.InDoubt is { } inDoubt)
                {
                    await ExecuteAsync(session, inDoubt, cancellationToken);
                }
                else if (session.ServerId is null)
                {
                    await ExecuteAsync(session, RegistrationRequest(session), cancellationToken);
                }
                else if (session.Pending.Count > 0)
                {
                    await ExecuteAsync(session, BatchRequest(session), cancellationToken);
                }
                else
                {
                    return;
                }
            }
        }

        private async Task<long?> SendHeartbeatAsync(CancellationToken cancellationToken)
        {
            // A heartbeat must match what the receiver holds, so nothing may be pending or in doubt.
            await DeliverPendingAsync(cancellationToken);
            Session session = _session;
            Request request = HeartbeatRequest(session);
            await ExecuteAsync(session, request, cancellationToken);
            return request.ServerTimeMs;
        }

        private async Task ExecuteAsync(Session session, Request request, CancellationToken cancellationToken)
        {
            // Until the receiver answers, it may or may not have applied the request.
            session.InDoubt = request;
            AnticheatTransportResponse? response =
                await _transport.SendAsync("POST", request.Path, request.Body, cancellationToken);
            if (response is null)
            {
                throw Stop(Invalid("The transport returned no response.", null));
            }

            int status = response.StatusCode;
            if (IsTransient(status))
            {
                throw ErrorFrom(response, isTransient: true);
            }

            session.InDoubt = null;
            if (status >= 400)
            {
                AnticheatReceiverException rejected = ErrorFrom(response, isTransient: false);
                throw IsSessionGone(rejected) ? rejected : Stop(rejected);
            }

            if (status < 200 || status > 299)
            {
                throw Stop(Invalid("The receiver answered HTTP " + status.ToString(CultureInfo.InvariantCulture) + ".", null));
            }

            try
            {
                Complete(session, request, Json.ParseObject(response.Body));
            }
            catch (FormatException ex)
            {
                throw Stop(Invalid(ex.Message, ex));
            }
        }

        private void Complete(Session session, Request request, Dictionary<string, object?> body)
        {
            switch (request.Kind)
            {
                case RequestKind.Register:
                    string sessionId = RequireLowerHex(body, "session_id", 32);
                    long interval = RequireInteger(body, "heartbeat_interval_ms", 1_000, 3_600_000);
                    long nextBatch = RequireInteger(body, "next_batch_seq", 1, long.MaxValue);
                    long nextEvent = RequireInteger(body, "next_event_seq", 1, long.MaxValue);
                    string chainHead = RequireLowerHex(body, "chain_head", 64);
                    if (nextBatch != 1 || nextEvent != 1 || chainHead != session.Log.ChainSeed)
                    {
                        throw new FormatException("The receiver returned an invalid initial anchor for a new session.");
                    }

                    lock (_gate)
                    {
                        session.ServerId = sessionId;
                        session.HeartbeatIntervalTicks = interval * TimeSpan.TicksPerMillisecond;
                    }

                    break;

                case RequestKind.Batch:
                    RequireTrue(body, "accepted");
                    if (RequireInteger(body, "batch_seq", 1, long.MaxValue) != request.BatchSeq
                        || RequireLowerHex(body, "chain_head", 64) != request.ChainHead)
                    {
                        throw new FormatException("The receiver acknowledged a different batch.");
                    }

                    lock (_gate)
                    {
                        session.Pending.RemoveRange(0, request.RecordCount);
                        session.AckedBatch = request.BatchSeq;
                        session.AckedEvent = request.LastEventSeq;
                        session.AckedChain = request.ChainHead;
                    }

                    Interlocked.Add(ref _delivered, request.Detections);
                    break;

                case RequestKind.Heartbeat:
                    RequireTrue(body, "accepted");
                    if (RequireInteger(body, "heartbeat_seq", 1, long.MaxValue) != request.HeartbeatSeq)
                    {
                        throw new FormatException("The receiver acknowledged a different heartbeat.");
                    }

                    request.ServerTimeMs =
                        body.TryGetValue("server_time_ms", out object? time) && time is long milliseconds ? milliseconds : (long?)null;
                    lock (_gate)
                    {
                        session.HeartbeatSeq = request.HeartbeatSeq;
                        session.LastHeartbeatTicks = _options.TimeSource.MonotonicTicks;
                    }

                    break;
            }
        }

        private void Accept(IReadOnlyList<Detection> detections)
        {
            Session session = _session;

            // Every severity first: a failing severity mapping then leaves the chain untouched.
            var severities = new AnticheatSeverity[detections.Count];
            for (int i = 0; i < severities.Length; i++)
            {
                severities[i] = session.Log.SeverityOf(detections[i]);
            }

            lock (_gate)
            {
                for (int i = 0; i < severities.Length; i++)
                {
                    session.Pending.Add(session.Log.Append(detections[i], severities[i]));
                }
            }
        }

        private bool HeartbeatDue()
        {
            Session session = _session;
            return session.ServerId != null
                && (session.LastHeartbeatTicks is not long last
                    || _options.TimeSource.MonotonicTicks - last >= session.HeartbeatIntervalTicks);
        }

        private async Task RestartAsync(AnticheatReceiverException cause, CancellationToken cancellationToken)
        {
            Session old = _session;
            long acceptedThrough = old.AckedEvent;
            if (old.ServerId != null && cause.StatusCode == 409 && old.Pending.Exists(r => r.Detection != null))
            {
                // A batch in doubt may have been accepted before the session ended: ask how far it got.
                long newest = old.Pending[old.Pending.Count - 1].Sequence;
                long? remote = await RemoteLastEventAsync(old.ServerId, cancellationToken);
                if (remote is long last && last > old.AckedEvent && last <= newest)
                {
                    acceptedThrough = last;
                }
            }

            var next = new Session(_options.Events);
            int accepted = 0;
            foreach (AnticheatRecord record in old.Pending)
            {
                if (record.Detection is null)
                {
                    continue;
                }

                if (record.Sequence <= acceptedThrough)
                {
                    accepted++;
                }
                else
                {
                    next.Pending.Add(next.Log.Append(record.Detection, record.Severity));
                }
            }

            lock (_gate)
            {
                _session = next;
                _restarts++;
            }

            Interlocked.Add(ref _delivered, accepted);
        }

        /// <summary>
        /// The receiver's <c>last_event_seq</c> for an ended session, or <c>null</c> when it answers without
        /// one. Throws when there is no answer or a transient one, so the restart waits for the next call.
        /// </summary>
        private async Task<long?> RemoteLastEventAsync(string sessionId, CancellationToken cancellationToken)
        {
            AnticheatTransportResponse? response =
                await _transport.SendAsync("GET", "/v1/sessions/" + sessionId, null, cancellationToken);
            if (response != null && IsTransient(response.StatusCode))
            {
                throw ErrorFrom(response, isTransient: true);
            }

            if (response is null || response.StatusCode != 200)
            {
                return null;
            }

            try
            {
                return RequireInteger(Json.ParseObject(response.Body), "last_event_seq", 0, long.MaxValue);
            }
            catch (FormatException)
            {
                return null;
            }
        }

        private Request RegistrationRequest(Session session)
        {
            // Keys sorted, as the anticheat shipper sends them.
            var sb = new StringBuilder(256);
            sb.Append("{\"chain_algorithm\":\"sha256\",\"chain_seed\":\"").Append(session.Log.ChainSeed)
                .Append("\",\"client_session_id\":\"").Append(session.ClientSessionId)
                .Append("\",\"collector_id\":");
            Json.AppendString(sb, _options.CollectorId);
            sb.Append(",\"protocol_version\":1,\"schema_version\":")
                .Append(AnticheatEventLog.SchemaVersion.ToString(CultureInfo.InvariantCulture))
                .Append('}');
            return new Request(RequestKind.Register, "/v1/sessions", sb.ToString());
        }

        private Request BatchRequest(Session session)
        {
            List<AnticheatRecord> pending = session.Pending;
            int count = 0;
            int detections = 0;
            long bytes = BatchEnvelopeBytes;
            while (count < pending.Count && count < _options.MaxBatchRecords)
            {
                long recordBytes = Utf8.GetByteCount(pending[count].Quoted) + (count > 0 ? 1 : 0);
                if (count > 0 && bytes + recordBytes > _options.MaxBatchBytes)
                {
                    break;
                }

                bytes += recordBytes;
                if (pending[count].Detection != null)
                {
                    detections++;
                }

                count++;
            }

            AnticheatRecord first = pending[0];
            AnticheatRecord last = pending[count - 1];
            long batchSeq = session.AckedBatch + 1;
            var sb = new StringBuilder((int)Math.Min(bytes, int.MaxValue));
            sb.Append("{\"batch_seq\":").Append(batchSeq.ToString(CultureInfo.InvariantCulture))
                .Append(",\"chain_head\":\"").Append(last.Chain)
                .Append("\",\"first_event_seq\":").Append(first.Sequence.ToString(CultureInfo.InvariantCulture))
                .Append(",\"last_event_seq\":").Append(last.Sequence.ToString(CultureInfo.InvariantCulture))
                .Append(",\"previous_chain\":\"").Append(session.AckedChain)
                .Append("\",\"records\":[");
            for (int i = 0; i < count; i++)
            {
                if (i > 0)
                {
                    sb.Append(',');
                }

                sb.Append(pending[i].Quoted);
            }

            sb.Append("]}");
            return new Request(RequestKind.Batch, "/v1/sessions/" + session.ServerId + "/batches", sb.ToString())
            {
                RecordCount = count,
                Detections = detections,
                BatchSeq = batchSeq,
                LastEventSeq = last.Sequence,
                ChainHead = last.Chain,
            };
        }

        private static Request HeartbeatRequest(Session session)
        {
            long heartbeatSeq = session.HeartbeatSeq + 1;
            string body =
                "{\"chain_head\":\"" + session.AckedChain
                + "\",\"heartbeat_seq\":" + heartbeatSeq.ToString(CultureInfo.InvariantCulture)
                + ",\"last_batch_seq\":" + session.AckedBatch.ToString(CultureInfo.InvariantCulture)
                + ",\"last_event_seq\":" + session.AckedEvent.ToString(CultureInfo.InvariantCulture)
                + "}";
            return new Request(RequestKind.Heartbeat, "/v1/sessions/" + session.ServerId + "/heartbeat", body)
            {
                HeartbeatSeq = heartbeatSeq,
            };
        }

        private void ThrowIfStopped()
        {
            if (Volatile.Read(ref _fault) is { } fault)
            {
                throw new AnticheatReceiverException(
                    fault.StatusCode,
                    "client_stopped",
                    "The client stopped after a permanent error: " + fault.Message,
                    false,
                    fault);
            }
        }

        private AnticheatReceiverException Stop(AnticheatReceiverException fault)
        {
            Volatile.Write(ref _fault, fault);
            return fault;
        }

        /// <summary>Answers that do not reject the request itself: it may be repeated unchanged.</summary>
        private static bool IsTransient(int status) => status >= 500 || status == 408 || status == 429;

        private static bool IsSessionGone(AnticheatReceiverException ex) =>
            (ex.StatusCode == 409 && ex.Code == "session_terminal")
            || (ex.StatusCode == 404 && ex.Code == "session_not_found");

        private static AnticheatReceiverException Invalid(string message, Exception? innerException) =>
            new AnticheatReceiverException(0, "response_invalid", message, false, innerException);

        private static AnticheatReceiverException ErrorFrom(AnticheatTransportResponse response, bool isTransient)
        {
            string status = response.StatusCode.ToString(CultureInfo.InvariantCulture);
            string code = "http_" + status;
            string message = "The receiver answered HTTP " + status;
            try
            {
                if (Json.ParseObject(response.Body).TryGetValue("error", out object? value)
                    && value is Dictionary<string, object?> error)
                {
                    if (error.TryGetValue("code", out object? errorCode) && errorCode is string text && text.Length > 0)
                    {
                        code = text;
                        message += " (" + text + ")";
                    }

                    if (error.TryGetValue("message", out object? errorMessage) && errorMessage is string description)
                    {
                        message += ": " + description;
                    }
                }
            }
            catch (FormatException)
            {
                // Not the receiver's JSON error (for example a proxy's error page): keep the status.
            }

            return new AnticheatReceiverException(response.StatusCode, code, message + ".", isTransient);
        }

        private static long RequireInteger(Dictionary<string, object?> body, string name, long minimum, long maximum)
        {
            if (body.TryGetValue(name, out object? value) && value is long number && number >= minimum && number <= maximum)
            {
                return number;
            }

            throw new FormatException("The receiver's response has no valid " + name + ".");
        }

        private static string RequireLowerHex(Dictionary<string, object?> body, string name, int length)
        {
            if (body.TryGetValue(name, out object? value) && value is string text && text.Length == length)
            {
                bool valid = true;
                foreach (char c in text)
                {
                    valid &= (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f');
                }

                if (valid)
                {
                    return text;
                }
            }

            throw new FormatException("The receiver's response has no valid " + name + ".");
        }

        private static void RequireTrue(Dictionary<string, object?> body, string name)
        {
            if (!(body.TryGetValue(name, out object? value) && value is bool flag && flag))
            {
                throw new FormatException("The receiver did not report " + name + ".");
            }
        }

        private enum RequestKind
        {
            Register,
            Batch,
            Heartbeat,
        }

        /// <summary>The state of one receiver session. Changed only by the call holding the I/O lock.</summary>
        private sealed class Session
        {
            internal Session(AnticheatEventOptions events)
            {
                Log = new AnticheatEventLog(events);
                ClientSessionId = Guid.NewGuid().ToString("N");
                AckedChain = Log.ChainSeed;
                Pending.Add(Log.Opening);
            }

            internal AnticheatEventLog Log { get; }

            internal string ClientSessionId { get; }

            /// <summary>Records in the chain, oldest first, not yet acknowledged.</summary>
            internal List<AnticheatRecord> Pending { get; } = new List<AnticheatRecord>();

            internal string? ServerId { get; set; }

            internal long HeartbeatIntervalTicks { get; set; }

            internal long AckedBatch { get; set; }

            internal long AckedEvent { get; set; }

            internal string AckedChain { get; set; }

            internal long HeartbeatSeq { get; set; }

            internal long? LastHeartbeatTicks { get; set; }

            /// <summary>A request sent without a definitive answer; it is repeated, unchanged, before anything else.</summary>
            internal Request? InDoubt { get; set; }
        }

        private sealed class Request
        {
            internal Request(RequestKind kind, string path, string body)
            {
                Kind = kind;
                Path = path;
                Body = body;
            }

            internal RequestKind Kind { get; }

            internal string Path { get; }

            internal string Body { get; }

            internal int RecordCount { get; set; }

            internal int Detections { get; set; }

            internal long BatchSeq { get; set; }

            internal long LastEventSeq { get; set; }

            internal string ChainHead { get; set; } = string.Empty;

            internal long HeartbeatSeq { get; set; }

            internal long? ServerTimeMs { get; set; }
        }
    }
}
