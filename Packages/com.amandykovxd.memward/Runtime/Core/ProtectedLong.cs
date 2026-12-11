#nullable enable
using System;
using System.Globalization;

namespace MemWard
{
    /// <summary>
    /// A <see cref="long"/> that is never stored in plain form. The value is XOR-masked with a
    /// per-instance random key and guarded by a checksum; every assignment picks a fresh key.
    /// Reading a value whose fields were edited externally reports a
    /// <see cref="DetectionKind.ValueTamper"/> detection to <see cref="DetectionHub.Default"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Use it like a <c>long</c>: it converts implicitly in both directions, so
    /// <c>coins += 5</c> works and produces a newly keyed value. Arithmetic happens on plain
    /// <c>long</c>s; only the stored result is masked.
    /// </para>
    /// <para>
    /// Like any multi-field struct, reads and writes are not atomic. If one thread writes a field
    /// of this type while another reads it, the reader can observe a half-written state and report
    /// a false tamper detection. Guard shared fields with a lock.
    /// </para>
    /// <para>
    /// This raises the bar against casual memory scanners. It does not stop anyone who can read
    /// this source code, attach a debugger, or patch the game binary.
    /// </para>
    /// </remarks>
    [Serializable]
    public struct ProtectedLong : IEquatable<ProtectedLong>, IComparable<ProtectedLong>, IComparable, IFormattable
    {
#if UNITY_5_3_OR_NEWER
        [UnityEngine.SerializeField]
#endif
        private long _key;
#if UNITY_5_3_OR_NEWER
        [UnityEngine.SerializeField]
#endif
        private long _masked;
#if UNITY_5_3_OR_NEWER
        [UnityEngine.SerializeField]
#endif
        private long _check;

        /// <summary>Stores <paramref name="value"/> under a fresh random key.</summary>
        public ProtectedLong(long value) => Mask64.Encode(value, out _key, out _masked, out _check);

        /// <summary>
        /// Gets or sets the value. Getting a tampered value reports a detection and returns the
        /// (untrustworthy) decoded value; it never throws. Setting re-keys the instance.
        /// </summary>
        public long Value
        {
            readonly get
            {
                if (!Mask64.TryDecode(_key, _masked, _check, out long value))
                {
                    ValueTamperReporter.Report(nameof(ProtectedLong));
                }

                return value;
            }

            set => Mask64.Encode(value, out _key, out _masked, out _check);
        }

        /// <summary>True when the stored fields are consistent. Does not report anything.</summary>
        public readonly bool IsIntact => Mask64.TryDecode(_key, _masked, _check, out _);

        /// <summary>Decodes without reporting. Returns false if the fields were tampered with.</summary>
        public readonly bool TryGetValue(out long value) => Mask64.TryDecode(_key, _masked, _check, out value);

        /// <summary>
        /// Re-masks the current value under a new key. Calling this periodically on values that
        /// rarely change defeats "value unchanged" scans. Returns false (and reports) without
        /// changing anything if the value was tampered with.
        /// </summary>
        public bool Rekey()
        {
            if (!TryGetValue(out long current))
            {
                // Re-encoding would make the tampered value look intact; keep the evidence instead.
                ValueTamperReporter.Report(nameof(ProtectedLong));
                return false;
            }

            Value = current;
            return true;
        }

#pragma warning disable CA2225 // Named alternates: Value property and constructor serve that purpose.
        /// <summary>Masks a plain value.</summary>
        public static implicit operator ProtectedLong(long value) => new ProtectedLong(value);

        /// <summary>Unmasks the value (reports if tampered).</summary>
        public static implicit operator long(ProtectedLong value) => value.Value;
#pragma warning restore CA2225

        /// <summary>Increments the value; the result has a new key.</summary>
        public static ProtectedLong operator ++(ProtectedLong value) => new ProtectedLong(unchecked(value.Value + 1));

        /// <summary>Decrements the value; the result has a new key.</summary>
        public static ProtectedLong operator --(ProtectedLong value) => new ProtectedLong(unchecked(value.Value - 1));

        /// <summary>Compares decoded values.</summary>
        public static bool operator ==(ProtectedLong left, ProtectedLong right) => left.Value == right.Value;

        /// <summary>Compares decoded values.</summary>
        public static bool operator !=(ProtectedLong left, ProtectedLong right) => left.Value != right.Value;

        /// <summary>Compares decoded values.</summary>
        public static bool operator <(ProtectedLong left, ProtectedLong right) => left.Value < right.Value;

        /// <summary>Compares decoded values.</summary>
        public static bool operator >(ProtectedLong left, ProtectedLong right) => left.Value > right.Value;

        /// <summary>Compares decoded values.</summary>
        public static bool operator <=(ProtectedLong left, ProtectedLong right) => left.Value <= right.Value;

        /// <summary>Compares decoded values.</summary>
        public static bool operator >=(ProtectedLong left, ProtectedLong right) => left.Value >= right.Value;

        /// <inheritdoc />
        public readonly bool Equals(ProtectedLong other) => Value == other.Value;

        /// <inheritdoc />
        public override readonly bool Equals(object? obj) => obj is ProtectedLong other && Equals(other);

        /// <summary>Hash of the decoded value (equal values hash equally regardless of key).</summary>
        public override readonly int GetHashCode() => Value.GetHashCode();

        /// <inheritdoc />
        public readonly int CompareTo(ProtectedLong other) => Value.CompareTo(other.Value);

        /// <inheritdoc />
        public readonly int CompareTo(object? obj) => obj switch
        {
            null => 1,
            ProtectedLong other => CompareTo(other),
            _ => throw new ArgumentException("Object must be of type ProtectedLong.", nameof(obj)),
        };

        /// <inheritdoc />
        public override readonly string ToString() => Value.ToString(CultureInfo.CurrentCulture);

        /// <inheritdoc />
        public readonly string ToString(string? format, IFormatProvider? formatProvider) =>
            Value.ToString(format, formatProvider);
    }
}
