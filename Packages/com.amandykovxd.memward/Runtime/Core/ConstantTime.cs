#nullable enable
using System;
using System.Runtime.CompilerServices;

namespace MemWard
{
    /// <summary>Comparison helpers whose running time does not depend on where inputs differ.</summary>
    public static class ConstantTime
    {
        /// <summary>
        /// Compares <paramref name="count"/> bytes of two buffers. The loop always visits every byte,
        /// so timing only reveals the length, not the position of the first mismatch.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.NoOptimization)]
        public static bool BytesEqual(byte[] left, int leftOffset, byte[] right, int rightOffset, int count)
        {
            if (left is null)
            {
                throw new ArgumentNullException(nameof(left));
            }

            if (right is null)
            {
                throw new ArgumentNullException(nameof(right));
            }

            if (count < 0 || leftOffset < 0 || rightOffset < 0 ||
                left.Length - leftOffset < count || right.Length - rightOffset < count)
            {
                throw new ArgumentOutOfRangeException(nameof(count), "Range exceeds buffer bounds.");
            }

            int difference = 0;
            for (int i = 0; i < count; i++)
            {
                difference |= left[leftOffset + i] ^ right[rightOffset + i];
            }

            return difference == 0;
        }

        /// <summary>Compares two whole buffers. Returns false immediately if the lengths differ.</summary>
        public static bool BytesEqual(byte[] left, byte[] right)
        {
            if (left is null)
            {
                throw new ArgumentNullException(nameof(left));
            }

            if (right is null)
            {
                throw new ArgumentNullException(nameof(right));
            }

            return left.Length == right.Length && BytesEqual(left, 0, right, 0, left.Length);
        }
    }
}
