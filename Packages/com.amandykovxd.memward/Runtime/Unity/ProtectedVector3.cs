#nullable enable
using System;
using UnityEngine;

namespace MemWard.Unity
{
    /// <summary>
    /// A <see cref="Vector3"/> stored masked: each component's bit pattern is XORed with a key derived
    /// from one random per-instance key, and one checksum covers all three components, so editing any
    /// single component is always detected. Reading a tampered value reports a
    /// <see cref="DetectionKind.ValueTamper"/> detection to <see cref="DetectionHub.Default"/>.
    /// </summary>
    /// <remarks>
    /// Useful for positions or velocities that a cheat would teleport or boost. Each read decodes three
    /// floats, so do not use it for vectors you touch thousands of times per frame. See
    /// <see cref="ProtectedInt"/> for threading and threat-model notes.
    /// </remarks>
    [Serializable]
    public struct ProtectedVector3 : IEquatable<ProtectedVector3>
    {
        [SerializeField]
        private int _key;
        [SerializeField]
        private int _x;
        [SerializeField]
        private int _y;
        [SerializeField]
        private int _z;
        [SerializeField]
        private int _check;

        /// <summary>Stores <paramref name="value"/> under a fresh random key.</summary>
        public ProtectedVector3(Vector3 value)
        {
            Encode(value, out _key, out _x, out _y, out _z, out _check);
        }

        /// <summary>
        /// Gets or sets the value. Getting a tampered value reports a detection and returns the
        /// (untrustworthy) decoded value; it never throws. Setting re-keys the instance.
        /// </summary>
        public Vector3 Value
        {
            readonly get
            {
                if (!TryDecode(_key, _x, _y, _z, _check, out Vector3 value))
                {
                    ValueTamperReporter.Report(nameof(ProtectedVector3));
                }

                return value;
            }

            set => Encode(value, out _key, out _x, out _y, out _z, out _check);
        }

        /// <summary>True when the stored fields are consistent. Does not report anything.</summary>
        public readonly bool IsIntact => TryDecode(_key, _x, _y, _z, _check, out _);

        /// <summary>Decodes without reporting. Returns false if the fields were tampered with.</summary>
        public readonly bool TryGetValue(out Vector3 value) => TryDecode(_key, _x, _y, _z, _check, out value);

#pragma warning disable CA2225 // Named alternates: Value property and constructor serve that purpose.
        /// <summary>Masks a plain value.</summary>
        public static implicit operator ProtectedVector3(Vector3 value) => new ProtectedVector3(value);

        /// <summary>Unmasks the value (reports if tampered).</summary>
        public static implicit operator Vector3(ProtectedVector3 value) => value.Value;
#pragma warning restore CA2225

        /// <summary>Exact component-wise equality of the decoded values (unlike Vector3's approximate ==).</summary>
        public static bool operator ==(ProtectedVector3 left, ProtectedVector3 right) => left.Equals(right);

        /// <summary>Negation of <see cref="op_Equality"/>.</summary>
        public static bool operator !=(ProtectedVector3 left, ProtectedVector3 right) => !left.Equals(right);

        /// <inheritdoc />
        public readonly bool Equals(ProtectedVector3 other) => Value.Equals(other.Value);

        /// <inheritdoc />
        public override readonly bool Equals(object? obj) => obj is ProtectedVector3 other && Equals(other);

        /// <summary>Hash of the decoded value.</summary>
        public override readonly int GetHashCode() => Value.GetHashCode();

        /// <inheritdoc />
        public override readonly string ToString() => Value.ToString();

        internal static void Encode(Vector3 value, out int key, out int x, out int y, out int z, out int check)
        {
            key = KeyGenerator.NextNonZero32();
            DeriveKeys(key, out int ky, out int kz);
            int bx = BitConverter.SingleToInt32Bits(value.x);
            int by = BitConverter.SingleToInt32Bits(value.y);
            int bz = BitConverter.SingleToInt32Bits(value.z);
            x = bx ^ key;
            y = by ^ ky;
            z = bz ^ kz;
            check = Mask32.Check(Combine(bx, by, bz), key);
        }

        internal static bool TryDecode(int key, int x, int y, int z, int check, out Vector3 value)
        {
            if (key == 0)
            {
                value = new Vector3(BitConverter.Int32BitsToSingle(x), BitConverter.Int32BitsToSingle(y), BitConverter.Int32BitsToSingle(z));
                return x == 0 && y == 0 && z == 0 && check == 0;
            }

            DeriveKeys(key, out int ky, out int kz);
            int bx = x ^ key;
            int by = y ^ ky;
            int bz = z ^ kz;
            value = new Vector3(BitConverter.Int32BitsToSingle(bx), BitConverter.Int32BitsToSingle(by), BitConverter.Int32BitsToSingle(bz));
            return Mask32.Check(Combine(bx, by, bz), key) == check;
        }

        private static void DeriveKeys(int key, out int ky, out int kz)
        {
            unchecked
            {
                ky = (int)Mask32.Fmix((uint)key ^ 0x6A09E667u);
                kz = (int)Mask32.Fmix((uint)key ^ 0xBB67AE85u);
            }
        }

        // Rotations keep the combination a bijection in each component separately, so changing any
        // one component always changes the checksum input.
        private static int Combine(int x, int y, int z)
        {
            unchecked
            {
                uint uy = (uint)y;
                uint uz = (uint)z;
                return (int)((uint)x ^ ((uy << 11) | (uy >> 21)) ^ ((uz << 22) | (uz >> 10)));
            }
        }
    }
}
