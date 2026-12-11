#nullable enable
using System;
using System.Security.Cryptography;

namespace MemWard
{
    /// <summary>
    /// Per-thread xorshift64* generator used for masking keys. Seeded once per thread from the OS
    /// CSPRNG. The keys only need to be unpredictable enough that a memory scanner cannot search
    /// for a known plaintext; they are not cryptographic secrets.
    /// </summary>
    internal static class KeyGenerator
    {
        [ThreadStatic]
        private static ulong _threadState;

        internal static ulong Next64()
        {
            ulong s = _threadState;
            if (s == 0)
            {
                s = Seed();
            }

            s ^= s >> 12;
            s ^= s << 25;
            s ^= s >> 27;
            _threadState = s;
            return unchecked(s * 0x2545F4914F6CDD1DUL);
        }

        internal static int NextNonZero32()
        {
            while (true)
            {
                int k = unchecked((int)(Next64() >> 32));
                if (k != 0)
                {
                    return k;
                }
            }
        }

        internal static long NextNonZero64()
        {
            while (true)
            {
                long k = unchecked((long)Next64());
                if (k != 0)
                {
                    return k;
                }
            }
        }

        private static ulong Seed()
        {
            var bytes = new byte[8];
            using (var rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(bytes);
            }

            ulong seed = BitConverter.ToUInt64(bytes, 0);
            return seed == 0 ? 0x9E3779B97F4A7C15UL : seed;
        }
    }

    /// <summary>
    /// Mask-and-checksum scheme shared by the 32-bit protected types.
    /// <para>
    /// Layout: <c>masked = bits ^ key</c>, <c>check = Mix(bits, key)</c>, with a non-zero random key.
    /// The all-zero state (<c>default(T)</c>) is reserved for the value 0 / false / 0.0f.
    /// Any other state whose checksum does not match is reported as tampering.
    /// </para>
    /// </summary>
    internal static class Mask32
    {
        internal static void Encode(int bits, out int key, out int masked, out int check)
        {
            key = KeyGenerator.NextNonZero32();
            masked = bits ^ key;
            check = Check(bits, key);
        }

        internal static bool TryDecode(int key, int masked, int check, out int bits)
        {
            if (key == 0)
            {
                bits = masked;
                return masked == 0 && check == 0;
            }

            bits = masked ^ key;
            return Check(bits, key) == check;
        }

        internal static int Check(int bits, int key)
        {
            unchecked
            {
                uint k = Fmix((uint)key + 0x7F4A7C15u);
                return (int)Fmix(((uint)bits * 0x9E3779B1u) ^ k);
            }
        }

        /// <summary>MurmurHash3 32-bit finalizer.</summary>
        internal static uint Fmix(uint h)
        {
            unchecked
            {
                h ^= h >> 16;
                h *= 0x85EBCA6Bu;
                h ^= h >> 13;
                h *= 0xC2B2AE35u;
                h ^= h >> 16;
                return h;
            }
        }
    }

    /// <summary>64-bit counterpart of <see cref="Mask32"/>.</summary>
    internal static class Mask64
    {
        internal static void Encode(long bits, out long key, out long masked, out long check)
        {
            key = KeyGenerator.NextNonZero64();
            masked = bits ^ key;
            check = Check(bits, key);
        }

        internal static bool TryDecode(long key, long masked, long check, out long bits)
        {
            if (key == 0)
            {
                bits = masked;
                return masked == 0 && check == 0;
            }

            bits = masked ^ key;
            return Check(bits, key) == check;
        }

        internal static long Check(long bits, long key)
        {
            unchecked
            {
                ulong k = Fmix((ulong)key + 0x9E3779B97F4A7C15UL);
                return (long)Fmix(((ulong)bits * 0xD6E8FEB86659FD93UL) ^ k);
            }
        }

        /// <summary>MurmurHash3 64-bit finalizer.</summary>
        internal static ulong Fmix(ulong h)
        {
            unchecked
            {
                h ^= h >> 33;
                h *= 0xFF51AFD7ED558CCDUL;
                h ^= h >> 33;
                h *= 0xC4CEB9FE1A85EC53UL;
                h ^= h >> 33;
                return h;
            }
        }
    }

    /// <summary>Routes tamper findings from protected value types to <see cref="DetectionHub.Default"/>.</summary>
    internal static class ValueTamperReporter
    {
        internal static void Report(string typeName) =>
            DetectionHub.Default.Report(
                DetectionKind.ValueTamper,
                typeName,
                "Stored value does not match its checksum; process memory was probably modified.");
    }
}
