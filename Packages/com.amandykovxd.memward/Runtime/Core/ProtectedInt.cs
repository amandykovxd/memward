#nullable enable
using System;
using System.Globalization;

namespace MemWard
{
    /// <summary>
    /// An <see cref="int"/> that is never stored in plain form. The value is XOR-masked with a
    /// per-instance random key and guarded by a checksum; every assignment picks a fresh key.
    /// Reading a value whose fields were edited externally reports a
    /// <see cref="DetectionKind.ValueTamper"/> detection to <see cref="DetectionHub.Default"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Use it like an <c>int</c>: it converts implicitly in both directions, so
    /// <c>coins += 5</c> works and produces a newly keyed value. Arithmetic happens on plain
    /// <c>int</c>s; only the stored result is masked.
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
    public struct ProtectedInt : IEquatable<ProtectedInt>, IComparable<ProtectedInt>, IComparable, IFormattable
    {
#if UNITY_5_3_OR_NEWER
        [UnityEngine.SerializeField]
#endif
        private int _key;
#if UNITY_5_3_OR_NEWER
        [UnityEngine.SerializeField]
#endif
        private int _masked;
#if UNITY_5_3_OR_NEWER
        [UnityEngine.SerializeField]
#endif
        private int _check;

        /// <summary>Stores <paramref name="value"/> under a fresh random key.</summary>
        public ProtectedInt(int value) => Mask32.Encode(value, out _key, out _masked, out _check);

        /// <summary>
        /// Gets or sets the value. Getting a tampered value reports a detection and returns the
        /// (untrustworthy) decoded value; it never throws. Setting re-keys the instance.
        /// </summary>
        public int Value
        {
            readonly get
            {
                if (!Mask32.TryDecode(_key, _masked, _check, out int value))
                {
                    ValueTamperReporter.Report(nameof(ProtectedInt));
                }

                return value;
            }

            set => Mask32.Encode(value, out _key, out _masked, out _check);
        }

        /// <summary>True when the stored fields are consistent. Does not report anything.</summary>
        public readonly bool IsIntact => Mask32.TryDecode(_key, _masked, _check, out _);

        /// <summary>Decodes without reporting. Returns false if the fields were tampered with.</summary>
        public readonly bool TryGetValue(out int value) => Mask32.TryDecode(_key, _masked, _check, out value);

        /// <summary>
        /// Re-masks the current value under a new key. Calling this periodically on values that
        /// rarely change defeats "value unchanged" scans. Returns false (and reports) without
        /// changing anything if the value was tampered with.
        /// </summary>
        public bool Rekey()
        {
            if (!TryGetValue(out int current))
            {
                // Re-encoding would make the tampered value look intact; keep the evidence instead.
                ValueTamperReporter.Report(nameof(ProtectedInt));
                return false;
            }

            Value = current;
            return true;
        }

#pragma warning disable CA2225 // Named alternates: Value property and constructor serve that purpose.
        /// <summary>Masks a plain value.</summary>
        public static implicit operator ProtectedInt(int value) => new ProtectedInt(value);

        /// <summary>Unmasks the value (reports if tampered).</summary>
        public static implicit operator int(ProtectedInt value) => value.Value;
#pragma warning restore CA2225

        /// <summary>Increments the value; the result has a new key.</summary>
        public static ProtectedInt operator ++(ProtectedInt value) => new ProtectedInt(unchecked(value.Value + 1));

        /// <summary>Decrements the value; the result has a new key.</summary>
        public static ProtectedInt operator --(ProtectedInt value) => new ProtectedInt(unchecked(value.Value - 1));

        /// <summary>Compares decoded values.</summary>
        public static bool operator ==(ProtectedInt left, ProtectedInt right) => left.Value == right.Value;

        /// <summary>Compares decoded values.</summary>
        public static bool operator !=(ProtectedInt left, ProtectedInt right) => left.Value != right.Value;

        /// <summary>Compares decoded values.</summary>
        public static bool operator <(ProtectedInt left, ProtectedInt right) => left.Value < right.Value;

        /// <summary>Compares decoded values.</summary>
        public static bool operator >(ProtectedInt left, ProtectedInt right) => left.Value > right.Value;

        /// <summary>Compares decoded values.</summary>
        public static bool operator <=(ProtectedInt left, ProtectedInt right) => left.Value <= right.Value;

        /// <summary>Compares decoded values.</summary>
        public static bool operator >=(ProtectedInt left, ProtectedInt right) => left.Value >= right.Value;

        /// <inheritdoc />
        public readonly bool Equals(ProtectedInt other) => Value == other.Value;

        /// <inheritdoc />
        public override readonly bool Equals(object? obj) => obj is ProtectedInt other && Equals(other);

        /// <summary>Hash of the decoded value (equal values hash equally regardless of key).</summary>
        public override readonly int GetHashCode() => Value.GetHashCode();

        /// <inheritdoc />
        public readonly int CompareTo(ProtectedInt other) => Value.CompareTo(other.Value);

        /// <inheritdoc />
        public readonly int CompareTo(object? obj) => obj switch
        {
            null => 1,
            ProtectedInt other => CompareTo(other),
            _ => throw new ArgumentException("Object must be of type ProtectedInt.", nameof(obj)),
        };

        /// <inheritdoc />
        public override readonly string ToString() => Value.ToString(CultureInfo.CurrentCulture);

        /// <inheritdoc />
        public readonly string ToString(string? format, IFormatProvider? formatProvider) =>
            Value.ToString(format, formatProvider);
    }
}
