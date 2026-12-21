#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace MemWard.Reporting
{
    /// <summary>The <c>severity</c> values of the anticheat event schema.</summary>
    public enum AnticheatSeverity
    {
        /// <summary><c>info</c>: lifecycle, configuration or health records.</summary>
        Info = 0,

        /// <summary><c>low</c>: a weak anomaly.</summary>
        Low = 1,

        /// <summary><c>medium</c>: an anomaly that needs correlation; legitimate causes exist.</summary>
        Medium = 2,

        /// <summary><c>high</c>: a strong integrity anomaly. Still a signal, not an enforcement decision.</summary>
        High = 3,
    }

    /// <summary>Settings for <see cref="AnticheatEventLog"/>.</summary>
    public sealed class AnticheatEventOptions
    {
        /// <summary>
        /// The envelope <c>pid</c> of detection events: the process the detections are about. Defaults to
        /// the current process, or 0 on platforms that do not expose process IDs (the schema uses 0 for
        /// records that are not about one process).
        /// </summary>
        public int ProcessId { get; set; } = AnticheatEventLog.CurrentProcessId;

        /// <summary>
        /// Picks each detection's severity. <c>null</c> (the default) uses
        /// <see cref="AnticheatEventLog.DefaultSeverity(DetectionKind)"/>.
        /// </summary>
        public Func<Detection, AnticheatSeverity>? Severity { get; set; }

        /// <summary>The clock that stamps the opening <c>log_segment_opened</c> record. Default: the system clock.</summary>
        public ITimeSource TimeSource { get; set; } = SystemTimeSource.Instance;

        internal AnticheatEventOptions ValidatedCopy()
        {
            if (ProcessId < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(ProcessId), "The process ID must not be negative.");
            }

            if (TimeSource is null)
            {
                throw new ArgumentException("TimeSource must not be null.", nameof(TimeSource));
            }

            return new AnticheatEventOptions { ProcessId = ProcessId, Severity = Severity, TimeSource = TimeSource };
        }
    }

    /// <summary>One record of the event stream: a JSON object whose last member is its hash chain value.</summary>
    public sealed class AnticheatRecord
    {
        private string? _quoted;

        internal AnticheatRecord(
            long sequence,
            AnticheatSeverity severity,
            string eventName,
            string chain,
            string line,
            Detection? detection)
        {
            Sequence = sequence;
            Severity = severity;
            EventName = eventName;
            Chain = chain;
            Line = line;
            Detection = detection;
        }

        /// <summary>The record's <c>seq</c>. Record 1 is <c>log_segment_opened</c>.</summary>
        public long Sequence { get; }

        /// <summary>The record's <c>severity</c>.</summary>
        public AnticheatSeverity Severity { get; }

        /// <summary>The record's <c>event</c> identifier.</summary>
        public string EventName { get; }

        /// <summary>
        /// The record's <c>chain</c> value: SHA-256 over the previous record's value and this record's
        /// body, as 64 lowercase hex digits.
        /// </summary>
        public string Chain { get; }

        /// <summary>
        /// The exact record, without a line terminator. Receivers hash its UTF-8 bytes, so it must be
        /// stored and sent unchanged.
        /// </summary>
        public string Line { get; }

        /// <summary>The detection this record describes; <c>null</c> for <c>log_segment_opened</c>.</summary>
        public Detection? Detection { get; }

        /// <summary><see cref="Line"/> as a JSON string literal, as it appears in a batch request.</summary>
        internal string Quoted => _quoted ??= Json.Quote(Line);

        /// <inheritdoc />
        public override string ToString() => Line;
    }

    /// <summary>
    /// Turns detections into records of the
    /// <see href="https://github.com/amandykovxd/anticheat">anticheat</see> telemetry event stream (event
    /// schema version 5): one JSON object per line, numbered by <c>seq</c>, each ending with a SHA-256
    /// value that chains it to every earlier record.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Record 1 is <c>log_segment_opened</c>, which carries the random chain seed. Each detection then
    /// becomes one <c>memward_*</c> event (<see cref="EventName(DetectionKind)"/>) whose <c>details</c> hold
    /// the fields of <see cref="Detection.ToJson"/> (<c>kind</c>, <c>source</c>, <c>message</c>,
    /// <c>data</c>; the timestamp moves to the envelope) plus the schema's <c>reason</c>,
    /// <c>source_trust</c> and <c>verdict</c>. Thread-safe: records are numbered and chained in the order
    /// <see cref="Append(Detection)"/> is called.
    /// </para>
    /// <para>
    /// The chain lets a receiver prove that nothing between two of its anchors was changed, removed or
    /// reordered. It does not make the records true: they are written by a game running on a machine the
    /// player controls.
    /// </para>
    /// </remarks>
    public sealed class AnticheatEventLog
    {
        /// <summary>The event schema version written to <c>log_segment_opened</c>.</summary>
        public const int SchemaVersion = 5;

        /// <summary>The <c>agent</c> written to <c>log_segment_opened</c>.</summary>
        public const string AgentName = "memward";

        /// <summary>The <c>version</c> written to <c>log_segment_opened</c>: the MemWard package version.</summary>
        public static string AgentVersion => "0.1.0";

        /// <summary>
        /// The anticheat collector's record body limit (its <c>src/log.c</c>). A body this large or larger
        /// keeps its envelope and has its details replaced, as the collector does.
        /// </summary>
        internal const int MaxBodyBytes = 16384;

        internal const string OversizeDetails = "{\"dropped\":true,\"reason\":\"details_too_large\"}";

        private const string HexDigits = "0123456789abcdef";

        private static readonly Lazy<int> ProcessIdValue = new Lazy<int>(QueryProcessId);

        // Never throws: Json.AppendString has already replaced unpaired surrogates.
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        private readonly object _gate = new object();
        private readonly AnticheatEventOptions _options;
        private readonly byte[] _chain = new byte[32];
        private long _sequence;

        /// <summary>Starts a new event stream with a random chain seed and writes its opening record.</summary>
        /// <param name="options">Mapping settings; <c>null</c> uses the defaults.</param>
        public AnticheatEventLog(AnticheatEventOptions? options = null)
            : this(options, NewSeed())
        {
        }

        internal AnticheatEventLog(AnticheatEventOptions? options, byte[] seed)
        {
            if (seed is null || seed.Length != 32)
            {
                throw new ArgumentException("The chain seed must be 32 bytes.", nameof(seed));
            }

            _options = (options ?? new AnticheatEventOptions()).ValidatedCopy();
            Buffer.BlockCopy(seed, 0, _chain, 0, 32);
            ChainSeed = ToHex(seed);
            string details =
                "{\"agent\":\"" + AgentName
                + "\",\"version\":\"" + AgentVersion
                + "\",\"schema\":" + SchemaVersion.ToString(CultureInfo.InvariantCulture)
                + ",\"chain_algorithm\":\"sha256\",\"chain_seed\":\"" + ChainSeed
                + "\",\"max_bytes\":0,\"generations\":0}";
            Opening = Emit(
                AnticheatSeverity.Info,
                "log_segment_opened",
                0,
                new DateTime(_options.TimeSource.UtcTicks, DateTimeKind.Utc),
                details,
                null);
        }

        /// <summary>The chain seed (64 lowercase hex digits), also in the opening record's <c>details.chain_seed</c>.</summary>
        public string ChainSeed { get; }

        /// <summary>Record 1, <c>log_segment_opened</c>.</summary>
        public AnticheatRecord Opening { get; }

        /// <summary>The <c>seq</c> of the newest record.</summary>
        public long LastSequence
        {
            get
            {
                lock (_gate)
                {
                    return _sequence;
                }
            }
        }

        /// <summary>The <c>chain</c> value of the newest record.</summary>
        public string ChainHead
        {
            get
            {
                lock (_gate)
                {
                    return ToHex(_chain);
                }
            }
        }

        internal static int CurrentProcessId => ProcessIdValue.Value;

        /// <summary>The event identifier used for a kind of detection, e.g. <c>memward_value_tamper</c>.</summary>
        public static string EventName(DetectionKind kind) => kind switch
        {
            DetectionKind.ValueTamper => "memward_value_tamper",
            DetectionKind.SaveTamper => "memward_save_tamper",
            DetectionKind.SaveRollback => "memward_save_rollback",
            DetectionKind.SpeedHack => "memward_speed_hack",
            DetectionKind.Custom => "memward_custom",
            _ => "memward_detection",
        };

        /// <summary>
        /// The default severity: <see cref="AnticheatSeverity.High"/> for <see cref="DetectionKind.ValueTamper"/>
        /// (process memory was written), <see cref="AnticheatSeverity.Medium"/> for everything else (corrupt
        /// saves, restored backups and misbehaving clocks are legitimate causes).
        /// </summary>
        public static AnticheatSeverity DefaultSeverity(DetectionKind kind) =>
            kind == DetectionKind.ValueTamper ? AnticheatSeverity.High : AnticheatSeverity.Medium;

        /// <summary>Appends a detection as the next record and returns it.</summary>
        public AnticheatRecord Append(Detection detection) => Append(detection, SeverityOf(detection));

        /// <summary>The severity <see cref="Append(Detection)"/> gives a detection; throws if the configured mapping fails.</summary>
        internal AnticheatSeverity SeverityOf(Detection detection)
        {
            if (detection is null)
            {
                throw new ArgumentNullException(nameof(detection));
            }

            AnticheatSeverity severity = _options.Severity is { } choose ? choose(detection) : DefaultSeverity(detection.Kind);
            _ = SeverityName(severity);
            return severity;
        }

        internal AnticheatRecord Append(Detection detection, AnticheatSeverity severity)
        {
            if (detection is null)
            {
                throw new ArgumentNullException(nameof(detection));
            }

            return Emit(
                severity,
                EventName(detection.Kind),
                _options.ProcessId,
                detection.TimestampUtc,
                DetectionDetails(detection),
                detection);
        }

        internal static string Reason(DetectionKind kind) => kind switch
        {
            DetectionKind.ValueTamper => "value_tamper",
            DetectionKind.SaveTamper => "save_tamper",
            DetectionKind.SaveRollback => "save_rollback",
            DetectionKind.SpeedHack => "speed_hack",
            DetectionKind.Custom => "custom",
            _ => "unclassified",
        };

        internal static string SeverityName(AnticheatSeverity severity) => severity switch
        {
            AnticheatSeverity.Info => "info",
            AnticheatSeverity.Low => "low",
            AnticheatSeverity.Medium => "medium",
            AnticheatSeverity.High => "high",
            _ => throw new ArgumentOutOfRangeException(nameof(severity), severity, "Unknown severity."),
        };

        internal static string ToHex(byte[] bytes)
        {
            var chars = new char[bytes.Length * 2];
            for (int i = 0; i < bytes.Length; i++)
            {
                chars[2 * i] = HexDigits[bytes[i] >> 4];
                chars[(2 * i) + 1] = HexDigits[bytes[i] & 0xF];
            }

            return new string(chars);
        }

        private AnticheatRecord Emit(
            AnticheatSeverity severity,
            string eventName,
            int pid,
            DateTime timestampUtc,
            string details,
            Detection? detection)
        {
            string severityName = SeverityName(severity);
            lock (_gate)
            {
                long sequence = _sequence + 1;
                string body = Body(sequence, timestampUtc, severityName, eventName, pid, details);
                byte[] bodyBytes = Utf8.GetBytes(body);
                if (bodyBytes.Length >= MaxBodyBytes)
                {
                    body = Body(sequence, timestampUtc, severityName, eventName, pid, OversizeDetails);
                    bodyBytes = Utf8.GetBytes(body);
                }

                // chain[i] = SHA256(chain[i-1] || body[i]), where body[i] is everything before ,"chain":"
                var input = new byte[_chain.Length + bodyBytes.Length];
                Buffer.BlockCopy(_chain, 0, input, 0, _chain.Length);
                Buffer.BlockCopy(bodyBytes, 0, input, _chain.Length, bodyBytes.Length);
                byte[] next;
                using (SHA256 sha = SHA256.Create())
                {
                    next = sha.ComputeHash(input);
                }

                string chain = ToHex(next);
                Buffer.BlockCopy(next, 0, _chain, 0, _chain.Length);
                _sequence = sequence;
                return new AnticheatRecord(sequence, severity, eventName, chain, body + ",\"chain\":\"" + chain + "\"}", detection);
            }
        }

        private static string Body(long sequence, DateTime timestampUtc, string severity, string eventName, int pid, string details)
        {
            var sb = new StringBuilder(112 + details.Length);
            sb.Append("{\"seq\":").Append(sequence.ToString(CultureInfo.InvariantCulture))
                .Append(",\"timestamp\":\"")
                .Append(timestampUtc.ToString("yyyy'-'MM'-'dd'T'HH':'mm':'ss'.'fff'Z'", CultureInfo.InvariantCulture))
                .Append("\",\"severity\":\"").Append(severity)
                .Append("\",\"event\":\"").Append(eventName)
                .Append("\",\"pid\":").Append(pid.ToString(CultureInfo.InvariantCulture))
                .Append(",\"details\":").Append(details);
            return sb.ToString();
        }

        private static string DetectionDetails(Detection detection)
        {
            var sb = new StringBuilder(256);
            sb.Append("{\"kind\":");
            Json.AppendString(sb, detection.Kind.ToString());
            sb.Append(",\"source\":");
            Json.AppendString(sb, detection.Source);
            sb.Append(",\"message\":");
            Json.AppendString(sb, detection.Message);
            sb.Append(",\"data\":{");
            var keys = new List<string>(detection.Data.Keys);
            keys.Sort(StringComparer.Ordinal);
            for (int i = 0; i < keys.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append(',');
                }

                Json.AppendString(sb, keys[i]);
                sb.Append(':');
                string? value = detection.Data[keys[i]];
                if (value is null)
                {
                    sb.Append("null");
                }
                else
                {
                    Json.AppendString(sb, value);
                }
            }

            sb.Append("},\"reason\":\"").Append(Reason(detection.Kind))
                .Append("\",\"source_trust\":\"untrusted_user_mode\",\"verdict\":\"signal_only\"}");
            return sb.ToString();
        }

        private static byte[] NewSeed()
        {
            var seed = new byte[32];
            using (var rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(seed);
            }

            return seed;
        }

        private static int QueryProcessId()
        {
            try
            {
                using (Process process = Process.GetCurrentProcess())
                {
                    return process.Id;
                }
            }
#pragma warning disable CA1031 // Platforms without process IDs (WebGL, some consoles) fail in different ways.
            catch (Exception)
#pragma warning restore CA1031
            {
                return 0;
            }
        }
    }
}
