#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace MemWard
{
    /// <summary>What kind of tampering a <see cref="Detection"/> describes.</summary>
    public enum DetectionKind
    {
        /// <summary>A protected in-memory value no longer matches its checksum.</summary>
        ValueTamper = 1,

        /// <summary>A signed save failed authentication (edited, truncated or signed with another key).</summary>
        SaveTamper = 2,

        /// <summary>A signed save is older than the generation recorded by the rollback anchor.</summary>
        SaveRollback = 3,

        /// <summary>Two clocks disagreed about how much time passed for longer than the configured tolerance.</summary>
        SpeedHack = 4,

        /// <summary>Reserved for detections raised by application code.</summary>
        Custom = 100,
    }

    /// <summary>
    /// An immutable record of one suspicious event. Detections are hints, not proof:
    /// treat them as telemetry to aggregate (ideally server-side), not as a reason to punish on the client.
    /// </summary>
    public sealed class Detection
    {
        private static readonly IReadOnlyDictionary<string, string> EmptyData =
            new Dictionary<string, string>(0, StringComparer.Ordinal);

        /// <summary>Creates a detection.</summary>
        /// <param name="kind">Category of the detection.</param>
        /// <param name="source">Short machine-readable origin, e.g. <c>ProtectedInt</c> or <c>SignedStore</c>.</param>
        /// <param name="message">Human-readable explanation.</param>
        /// <param name="timestampUtc">When the detection happened, in UTC.</param>
        /// <param name="data">Optional extra key/value pairs (copied).</param>
        public Detection(
            DetectionKind kind,
            string source,
            string message,
            DateTime timestampUtc,
            IReadOnlyDictionary<string, string>? data = null)
        {
            Kind = kind;
            Source = source ?? throw new ArgumentNullException(nameof(source));
            Message = message ?? throw new ArgumentNullException(nameof(message));
            TimestampUtc = timestampUtc.Kind == DateTimeKind.Utc
                ? timestampUtc
                : DateTime.SpecifyKind(timestampUtc.ToUniversalTime(), DateTimeKind.Utc);
            if (data is null || data.Count == 0)
            {
                Data = EmptyData;
            }
            else
            {
                var copy = new Dictionary<string, string>(data.Count, StringComparer.Ordinal);
                foreach (KeyValuePair<string, string> pair in data)
                {
                    copy[pair.Key] = pair.Value;
                }

                Data = copy;
            }
        }

        /// <summary>Category of the detection.</summary>
        public DetectionKind Kind { get; }

        /// <summary>Short machine-readable origin.</summary>
        public string Source { get; }

        /// <summary>Human-readable explanation.</summary>
        public string Message { get; }

        /// <summary>When the detection happened (UTC, taken from the wall clock, so not trustworthy on a tampered device).</summary>
        public DateTime TimestampUtc { get; }

        /// <summary>Extra key/value pairs, never null.</summary>
        public IReadOnlyDictionary<string, string> Data { get; }

        /// <summary>
        /// Serializes the detection as a single-line JSON object with keys in a stable order.
        /// Useful for reporting hooks that do not want to take a JSON library dependency.
        /// </summary>
        public string ToJson()
        {
            var sb = new StringBuilder(128);
            sb.Append("{\"kind\":");
            AppendJsonString(sb, Kind.ToString());
            sb.Append(",\"source\":");
            AppendJsonString(sb, Source);
            sb.Append(",\"message\":");
            AppendJsonString(sb, Message);
            sb.Append(",\"timestampUtc\":");
            AppendJsonString(sb, TimestampUtc.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture));
            sb.Append(",\"data\":{");
            var keys = new List<string>(Data.Keys);
            keys.Sort(StringComparer.Ordinal);
            for (int i = 0; i < keys.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append(',');
                }

                AppendJsonString(sb, keys[i]);
                sb.Append(':');
                AppendJsonString(sb, Data[keys[i]]);
            }

            sb.Append("}}");
            return sb.ToString();
        }

        /// <inheritdoc />
        public override string ToString() =>
            string.Format(CultureInfo.InvariantCulture, "[{0}] {1}: {2}", Kind, Source, Message);

        private static void AppendJsonString(StringBuilder sb, string value)
        {
            sb.Append('"');
            foreach (char c in value)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    default:
                        if (c < 0x20 || c == '\u2028' || c == '\u2029')
                        {
                            sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            sb.Append(c);
                        }

                        break;
                }
            }

            sb.Append('"');
        }
    }
}
