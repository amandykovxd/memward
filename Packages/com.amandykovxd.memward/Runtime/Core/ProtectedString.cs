#nullable enable
using System;

namespace MemWard
{
    /// <summary>
    /// A string stored as masked UTF-16 code units with a per-instance key stream and a checksum.
    /// Assigning a new value re-keys the instance. Reading a tampered value reports a
    /// <see cref="DetectionKind.ValueTamper"/> detection to <see cref="DetectionHub.Default"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Every read of <see cref="Value"/> allocates a new <see cref="string"/>, and that plain copy
    /// lives on the managed heap until the garbage collector reclaims it. Read it when you need it
    /// rather than caching the plain string in a field, and prefer it for short values such as
    /// player names, unlock codes or currency identifiers.
    /// </para>
    /// <para>
    /// <c>null</c> and the empty string are distinct values. Copies of a <see cref="ProtectedString"/>
    /// share the same internal array; this is safe because the array is never mutated after construction.
    /// See <see cref="ProtectedInt"/> for threading and threat-model notes.
    /// </para>
    /// </remarks>
    [Serializable]
    public struct ProtectedString : IEquatable<ProtectedString>
    {
#if UNITY_5_3_OR_NEWER
        [UnityEngine.SerializeField]
#endif
        private int _key;
#if UNITY_5_3_OR_NEWER
        [UnityEngine.SerializeField]
#endif
        private char[]? _masked;
#if UNITY_5_3_OR_NEWER
        [UnityEngine.SerializeField]
#endif
        private int _check;

        /// <summary>Stores <paramref name="value"/> under a fresh random key.</summary>
        public ProtectedString(string? value) => Encode(value, out _key, out _masked, out _check);

        /// <summary>
        /// Gets or sets the value. Getting a tampered value reports a detection and returns the
        /// (untrustworthy) decoded value; it never throws. Setting re-keys the instance.
        /// </summary>
        public string? Value
        {
            readonly get
            {
                if (!TryDecode(_key, _masked, _check, out string? value))
                {
                    ValueTamperReporter.Report(nameof(ProtectedString));
                }

                return value;
            }

            set => Encode(value, out _key, out _masked, out _check);
        }

        /// <summary>True when the stored fields are consistent. Does not report anything.</summary>
        public readonly bool IsIntact => TryDecode(_key, _masked, _check, out _);

        /// <summary>Decodes without reporting. Returns false if the fields were tampered with.</summary>
        public readonly bool TryGetValue(out string? value) => TryDecode(_key, _masked, _check, out value);

        /// <summary>
        /// Re-masks the current value under a new key. Returns false (and reports) without changing
        /// anything if the value was tampered with.
        /// </summary>
        public bool Rekey()
        {
            if (!TryGetValue(out string? current))
            {
                // Re-encoding would make the tampered value look intact; keep the evidence instead.
                ValueTamperReporter.Report(nameof(ProtectedString));
                return false;
            }

            Value = current;
            return true;
        }

#pragma warning disable CA2225 // Named alternates: Value property and constructor serve that purpose.
        /// <summary>Masks a plain value.</summary>
        public static implicit operator ProtectedString(string? value) => new ProtectedString(value);

        /// <summary>Unmasks the value (reports if tampered).</summary>
        public static implicit operator string?(ProtectedString value) => value.Value;
#pragma warning restore CA2225

        /// <summary>Ordinal comparison of decoded values.</summary>
        public static bool operator ==(ProtectedString left, ProtectedString right) => left.Equals(right);

        /// <summary>Ordinal comparison of decoded values.</summary>
        public static bool operator !=(ProtectedString left, ProtectedString right) => !left.Equals(right);

        /// <inheritdoc />
        public readonly bool Equals(ProtectedString other) => string.Equals(Value, other.Value, StringComparison.Ordinal);

        /// <inheritdoc />
        public override readonly bool Equals(object? obj) => obj is ProtectedString other && Equals(other);

        /// <summary>Ordinal hash of the decoded value.</summary>
        public override readonly int GetHashCode() =>
            Value is { } s ? StringComparer.Ordinal.GetHashCode(s) : 0;

        /// <summary>The decoded value, or an empty string for <c>null</c>.</summary>
        public override readonly string ToString() => Value ?? string.Empty;

        internal static void Encode(string? value, out int key, out char[]? masked, out int check)
        {
            if (value is null)
            {
                key = 0;
                masked = null;
                check = 0;
                return;
            }

            key = KeyGenerator.NextNonZero32();
            masked = new char[value.Length];
            uint state = unchecked((uint)key);
            for (int i = 0; i < value.Length; i++)
            {
                masked[i] = (char)(value[i] ^ NextKeyChar(ref state));
            }

            check = Check(value, key);
        }

        internal static bool TryDecode(int key, char[]? masked, int check, out string? value)
        {
            if (key == 0)
            {
                // default(ProtectedString) is null. Unity's serializer turns a null array into an
                // empty one, so an empty array with a zero key is also null.
                value = masked is null || masked.Length == 0 ? null : new string(masked);
                return value is null && check == 0;
            }

            if (masked is null)
            {
                value = null;
                return false;
            }

            var chars = new char[masked.Length];
            uint state = unchecked((uint)key);
            for (int i = 0; i < masked.Length; i++)
            {
                chars[i] = (char)(masked[i] ^ NextKeyChar(ref state));
            }

            value = new string(chars);
            Array.Clear(chars, 0, chars.Length);
            return Check(value, key) == check;
        }

        private static char NextKeyChar(ref uint state)
        {
            unchecked
            {
                state = (state * 1664525u) + 1013904223u;
                return (char)(state >> 16);
            }
        }

        private static int Check(string value, int key)
        {
            unchecked
            {
                // FNV-1a over UTF-16 code units, seeded from the key. Each step is a bijection of the
                // running hash, so changing any single code unit always changes the result.
                uint h = 2166136261u ^ Mask32.Fmix((uint)key);
                for (int i = 0; i < value.Length; i++)
                {
                    h = (h ^ value[i]) * 16777619u;
                }

                h ^= (uint)value.Length;
                return (int)Mask32.Fmix(h);
            }
        }
    }
}
