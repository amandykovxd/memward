#nullable enable
using System;
using System.Globalization;

namespace MemWard
{
    /// <summary>
    /// A <see cref="float"/> that is never stored in plain form. The IEEE-754 bit pattern is
    /// XOR-masked with a per-instance random key and guarded by a checksum; every assignment
    /// picks a fresh key. Reading a tampered value reports a <see cref="DetectionKind.ValueTamper"/>
    /// detection to <see cref="DetectionHub.Default"/>.
    /// </summary>
    /// <remarks>
    /// The bit pattern is preserved exactly, including NaN payloads, negative zero and infinities.
    /// Equality follows <see cref="float"/>: <c>==</c> is IEEE equality (NaN != NaN) while
    /// <see cref="Equals(ProtectedFloat)"/> follows <see cref="float.Equals(float)"/> (NaN equals NaN).
    /// See <see cref="ProtectedInt"/> for threading and threat-model notes.
    /// </remarks>
    [Serializable]
    public struct ProtectedFloat : IEquatable<ProtectedFloat>, IComparable<ProtectedFloat>, IComparable, IFormattable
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
        public ProtectedFloat(float value) =>
            Mask32.Encode(BitConverter.SingleToInt32Bits(value), out _key, out _masked, out _check);

        /// <summary>
        /// Gets or sets the value. Getting a tampered value reports a detection and returns the
        /// (untrustworthy) decoded value; it never throws. Setting re-keys the instance.
        /// </summary>
        public float Value
        {
            readonly get
            {
                if (!Mask32.TryDecode(_key, _masked, _check, out int bits))
                {
                    ValueTamperReporter.Report(nameof(ProtectedFloat));
                }

                return BitConverter.Int32BitsToSingle(bits);
            }

            set => Mask32.Encode(BitConverter.SingleToInt32Bits(value), out _key, out _masked, out _check);
        }

        /// <summary>True when the stored fields are consistent. Does not report anything.</summary>
        public readonly bool IsIntact => Mask32.TryDecode(_key, _masked, _check, out _);

        /// <summary>Decodes without reporting. Returns false if the fields were tampered with.</summary>
        public readonly bool TryGetValue(out float value)
        {
            bool ok = Mask32.TryDecode(_key, _masked, _check, out int bits);
            value = BitConverter.Int32BitsToSingle(bits);
            return ok;
        }

        /// <summary>
        /// Re-masks the current value under a new key. Returns false (and reports) without changing
        /// anything if the value was tampered with.
        /// </summary>
        public bool Rekey()
        {
            if (!TryGetValue(out float current))
            {
                // Re-encoding would make the tampered value look intact; keep the evidence instead.
                ValueTamperReporter.Report(nameof(ProtectedFloat));
                return false;
            }

            Value = current;
            return true;
        }

#pragma warning disable CA2225 // Named alternates: Value property and constructor serve that purpose.
        /// <summary>Masks a plain value.</summary>
        public static implicit operator ProtectedFloat(float value) => new ProtectedFloat(value);

        /// <summary>Unmasks the value (reports if tampered).</summary>
        public static implicit operator float(ProtectedFloat value) => value.Value;
#pragma warning restore CA2225

        /// <summary>Adds one; the result has a new key.</summary>
        public static ProtectedFloat operator ++(ProtectedFloat value) => new ProtectedFloat(value.Value + 1f);

        /// <summary>Subtracts one; the result has a new key.</summary>
        public static ProtectedFloat operator --(ProtectedFloat value) => new ProtectedFloat(value.Value - 1f);

        /// <summary>IEEE equality of the decoded values.</summary>
        public static bool operator ==(ProtectedFloat left, ProtectedFloat right) => left.Value == right.Value;

        /// <summary>IEEE inequality of the decoded values.</summary>
        public static bool operator !=(ProtectedFloat left, ProtectedFloat right) => left.Value != right.Value;

        /// <summary>Compares decoded values.</summary>
        public static bool operator <(ProtectedFloat left, ProtectedFloat right) => left.Value < right.Value;

        /// <summary>Compares decoded values.</summary>
        public static bool operator >(ProtectedFloat left, ProtectedFloat right) => left.Value > right.Value;

        /// <summary>Compares decoded values.</summary>
        public static bool operator <=(ProtectedFloat left, ProtectedFloat right) => left.Value <= right.Value;

        /// <summary>Compares decoded values.</summary>
        public static bool operator >=(ProtectedFloat left, ProtectedFloat right) => left.Value >= right.Value;

        /// <inheritdoc />
        public readonly bool Equals(ProtectedFloat other) => Value.Equals(other.Value);

        /// <inheritdoc />
        public override readonly bool Equals(object? obj) => obj is ProtectedFloat other && Equals(other);

        /// <summary>Hash of the decoded value.</summary>
        public override readonly int GetHashCode() => Value.GetHashCode();

        /// <inheritdoc />
        public readonly int CompareTo(ProtectedFloat other) => Value.CompareTo(other.Value);

        /// <inheritdoc />
        public readonly int CompareTo(object? obj) => obj switch
        {
            null => 1,
            ProtectedFloat other => CompareTo(other),
            _ => throw new ArgumentException("Object must be of type ProtectedFloat.", nameof(obj)),
        };

        /// <inheritdoc />
        public override readonly string ToString() => Value.ToString(CultureInfo.CurrentCulture);

        /// <inheritdoc />
        public readonly string ToString(string? format, IFormatProvider? formatProvider) =>
            Value.ToString(format, formatProvider);
    }
}
