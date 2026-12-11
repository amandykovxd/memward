#nullable enable
using System;

namespace MemWard
{
    /// <summary>
    /// A <see cref="bool"/> stored masked with a per-instance random key and guarded by a checksum.
    /// Because a plain <c>bool</c> is one byte that flips between 0 and 1, it is one of the easiest
    /// things to find with a memory scanner; the masked form changes on every assignment instead.
    /// See <see cref="ProtectedInt"/> for threading and threat-model notes.
    /// </summary>
    [Serializable]
    public struct ProtectedBool : IEquatable<ProtectedBool>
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
        public ProtectedBool(bool value) => Mask32.Encode(value ? 1 : 0, out _key, out _masked, out _check);

        /// <summary>
        /// Gets or sets the value. Getting a tampered value reports a detection and returns
        /// <c>decoded != 0</c>; it never throws. Setting re-keys the instance.
        /// </summary>
        public bool Value
        {
            readonly get
            {
                if (!TryDecode(out bool value))
                {
                    ValueTamperReporter.Report(nameof(ProtectedBool));
                }

                return value;
            }

            set => Mask32.Encode(value ? 1 : 0, out _key, out _masked, out _check);
        }

        /// <summary>True when the stored fields are consistent. Does not report anything.</summary>
        public readonly bool IsIntact => TryDecode(out _);

        /// <summary>Decodes without reporting. Returns false if the fields were tampered with.</summary>
        public readonly bool TryGetValue(out bool value) => TryDecode(out value);

        /// <summary>
        /// Re-masks the current value under a new key. Returns false (and reports) without changing
        /// anything if the value was tampered with.
        /// </summary>
        public bool Rekey()
        {
            if (!TryGetValue(out bool current))
            {
                // Re-encoding would make the tampered value look intact; keep the evidence instead.
                ValueTamperReporter.Report(nameof(ProtectedBool));
                return false;
            }

            Value = current;
            return true;
        }

#pragma warning disable CA2225 // Named alternates: Value property and constructor serve that purpose.
        /// <summary>Masks a plain value.</summary>
        public static implicit operator ProtectedBool(bool value) => new ProtectedBool(value);

        /// <summary>Unmasks the value (reports if tampered).</summary>
        public static implicit operator bool(ProtectedBool value) => value.Value;
#pragma warning restore CA2225

        /// <summary>Compares decoded values.</summary>
        public static bool operator ==(ProtectedBool left, ProtectedBool right) => left.Value == right.Value;

        /// <summary>Compares decoded values.</summary>
        public static bool operator !=(ProtectedBool left, ProtectedBool right) => left.Value != right.Value;

        /// <inheritdoc />
        public readonly bool Equals(ProtectedBool other) => Value == other.Value;

        /// <inheritdoc />
        public override readonly bool Equals(object? obj) => obj is ProtectedBool other && Equals(other);

        /// <summary>Hash of the decoded value.</summary>
        public override readonly int GetHashCode() => Value.GetHashCode();

        /// <inheritdoc />
        public override readonly string ToString() => Value.ToString();

        private readonly bool TryDecode(out bool value)
        {
            bool ok = Mask32.TryDecode(_key, _masked, _check, out int bits);
            value = bits != 0;
            return ok && (bits == 0 || bits == 1);
        }
    }
}
