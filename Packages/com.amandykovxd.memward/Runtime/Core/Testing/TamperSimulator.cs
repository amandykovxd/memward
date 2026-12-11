#nullable enable
using System;
using System.Reflection;

namespace MemWard.Testing
{
    /// <summary>
    /// Simulates what a memory editor does to protected values, so you can test how your game
    /// responds to <see cref="DetectionKind.ValueTamper"/> without running a real cheat tool.
    /// Uses reflection on private fields; intended for tests and debug builds only.
    /// </summary>
    public static class TamperSimulator
    {
        /// <summary>
        /// XORs the masked field of a protected value (<see cref="ProtectedInt"/>, <see cref="ProtectedLong"/>,
        /// <see cref="ProtectedFloat"/>, <see cref="ProtectedDouble"/>, <see cref="ProtectedBool"/>, or another
        /// struct with an integral <c>_masked</c> field) with <paramref name="xorMask"/>, as if a scanner had
        /// overwritten it. For <see cref="ProtectedString"/> the first character is flipped.
        /// </summary>
        public static void CorruptMaskedField<T>(ref T value, long xorMask = 1)
            where T : struct
        {
            if (xorMask == 0)
            {
                throw new ArgumentOutOfRangeException(nameof(xorMask), "A zero mask would not change anything.");
            }

            FieldInfo field = typeof(T).GetField("_masked", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new ArgumentException(typeof(T).Name + " has no _masked field.", nameof(value));

            object boxed = value;
            object? current = field.GetValue(boxed);
            object replacement = current switch
            {
                int i => i ^ unchecked((int)xorMask),
                long l => l ^ xorMask,
                char[] chars when chars.Length > 0 => FlipFirst(chars, unchecked((char)xorMask)),
                char[] => throw new ArgumentException("Cannot corrupt an empty string.", nameof(value)),
                _ => throw new ArgumentException("Unsupported _masked field type.", nameof(value)),
            };
            field.SetValue(boxed, replacement);
            value = (T)boxed;
        }

        /// <summary>Overwrites a private field of a struct by name, e.g. <c>"_key"</c> or <c>"_check"</c>.</summary>
        public static void SetField<T>(ref T value, string fieldName, object fieldValue)
            where T : struct
        {
            FieldInfo field = typeof(T).GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                ?? throw new ArgumentException(typeof(T).Name + " has no field " + fieldName + ".", nameof(fieldName));
            object boxed = value;
            field.SetValue(boxed, fieldValue);
            value = (T)boxed;
        }

        /// <summary>Reads a private field of a struct by name.</summary>
        public static object? GetField<T>(T value, string fieldName)
            where T : struct
        {
            FieldInfo field = typeof(T).GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                ?? throw new ArgumentException(typeof(T).Name + " has no field " + fieldName + ".", nameof(fieldName));
            return field.GetValue(value);
        }

        private static char[] FlipFirst(char[] chars, char mask)
        {
            // Copy: the original array may be shared with other copies of the struct.
            var copy = (char[])chars.Clone();
            copy[0] = (char)(copy[0] ^ (mask == 0 ? 1 : mask));
            return copy;
        }
    }
}
