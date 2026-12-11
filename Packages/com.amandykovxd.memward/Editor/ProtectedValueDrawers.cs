#nullable enable
using UnityEditor;
using UnityEngine;

namespace MemWard.Unity.Inspector
{
    /// <summary>
    /// Shared logic for the protected-type drawers: shows the decoded value as a normal field, writes
    /// edits back as a freshly keyed masked value, and shows a warning (one extra line) if the
    /// serialized fields fail their checksum, e.g. after a scene or prefab file was edited by hand.
    /// Editing is disabled while several objects with different values are selected.
    /// </summary>
    internal abstract class ProtectedDrawerBase : PropertyDrawer
    {
        private const string TamperedMessage = "Stored value failed its checksum (the asset was edited outside Unity?). Enter a new value to repair it.";

        public sealed override float GetPropertyHeight(SerializedProperty property, GUIContent label)
        {
            float line = EditorGUIUtility.singleLineHeight;
            return IsIntact(property) ? line : (line * 2) + EditorGUIUtility.standardVerticalSpacing;
        }

        public sealed override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
        {
            label = EditorGUI.BeginProperty(position, label, property);
            float line = EditorGUIUtility.singleLineHeight;
            var fieldRect = new Rect(position.x, position.y, position.width, line);
            bool intact = IsIntact(property);

            bool mixed = property.hasMultipleDifferentValues;
            EditorGUI.showMixedValue = mixed;
            EditorGUI.BeginChangeCheck();
            DrawAndWrite(fieldRect, property, label, out bool changed);
            if (EditorGUI.EndChangeCheck() && changed)
            {
                intact = true;
            }

            EditorGUI.showMixedValue = false;

            if (!intact)
            {
                var helpRect = new Rect(position.x, position.y + line + EditorGUIUtility.standardVerticalSpacing, position.width, line);
                EditorGUI.HelpBox(helpRect, TamperedMessage, MessageType.Warning);
            }

            EditorGUI.EndProperty();
        }

        protected abstract bool IsIntact(SerializedProperty property);

        /// <summary>Draws the field and, if the user changed it, writes the new masked value.</summary>
        protected abstract void DrawAndWrite(Rect rect, SerializedProperty property, GUIContent label, out bool changed);

        protected static SerializedProperty Field(SerializedProperty property, string name) =>
            property.FindPropertyRelative(name);
    }

    /// <summary>Base for types made of int key/masked/check fields.</summary>
    internal abstract class Masked32DrawerBase : ProtectedDrawerBase
    {
        protected override bool IsIntact(SerializedProperty property) =>
            Mask32.TryDecode(Field(property, "_key").intValue, Field(property, "_masked").intValue, Field(property, "_check").intValue, out _);

        protected static int ReadBits(SerializedProperty property)
        {
            Mask32.TryDecode(Field(property, "_key").intValue, Field(property, "_masked").intValue, Field(property, "_check").intValue, out int bits);
            return bits;
        }

        protected static void WriteBits(SerializedProperty property, int bits)
        {
            Mask32.Encode(bits, out int key, out int masked, out int check);
            Field(property, "_key").intValue = key;
            Field(property, "_masked").intValue = masked;
            Field(property, "_check").intValue = check;
        }
    }

    /// <summary>Base for types made of long key/masked/check fields.</summary>
    internal abstract class Masked64DrawerBase : ProtectedDrawerBase
    {
        protected override bool IsIntact(SerializedProperty property) =>
            Mask64.TryDecode(Field(property, "_key").longValue, Field(property, "_masked").longValue, Field(property, "_check").longValue, out _);

        protected static long ReadBits(SerializedProperty property)
        {
            Mask64.TryDecode(Field(property, "_key").longValue, Field(property, "_masked").longValue, Field(property, "_check").longValue, out long bits);
            return bits;
        }

        protected static void WriteBits(SerializedProperty property, long bits)
        {
            Mask64.Encode(bits, out long key, out long masked, out long check);
            Field(property, "_key").longValue = key;
            Field(property, "_masked").longValue = masked;
            Field(property, "_check").longValue = check;
        }
    }

    [CustomPropertyDrawer(typeof(ProtectedInt))]
    internal sealed class ProtectedIntDrawer : Masked32DrawerBase
    {
        protected override void DrawAndWrite(Rect rect, SerializedProperty property, GUIContent label, out bool changed)
        {
            int current = ReadBits(property);
            int next = EditorGUI.IntField(rect, label, current);
            changed = next != current;
            if (changed)
            {
                WriteBits(property, next);
            }
        }
    }

    [CustomPropertyDrawer(typeof(ProtectedFloat))]
    internal sealed class ProtectedFloatDrawer : Masked32DrawerBase
    {
        protected override void DrawAndWrite(Rect rect, SerializedProperty property, GUIContent label, out bool changed)
        {
            int bits = ReadBits(property);
            float next = EditorGUI.FloatField(rect, label, System.BitConverter.Int32BitsToSingle(bits));
            int nextBits = System.BitConverter.SingleToInt32Bits(next);
            changed = nextBits != bits;
            if (changed)
            {
                WriteBits(property, nextBits);
            }
        }
    }

    [CustomPropertyDrawer(typeof(ProtectedBool))]
    internal sealed class ProtectedBoolDrawer : Masked32DrawerBase
    {
        protected override void DrawAndWrite(Rect rect, SerializedProperty property, GUIContent label, out bool changed)
        {
            bool current = ReadBits(property) != 0;
            bool next = EditorGUI.Toggle(rect, label, current);
            changed = next != current;
            if (changed)
            {
                WriteBits(property, next ? 1 : 0);
            }
        }
    }

    [CustomPropertyDrawer(typeof(ProtectedLong))]
    internal sealed class ProtectedLongDrawer : Masked64DrawerBase
    {
        protected override void DrawAndWrite(Rect rect, SerializedProperty property, GUIContent label, out bool changed)
        {
            long current = ReadBits(property);
            long next = EditorGUI.LongField(rect, label, current);
            changed = next != current;
            if (changed)
            {
                WriteBits(property, next);
            }
        }
    }

    [CustomPropertyDrawer(typeof(ProtectedDouble))]
    internal sealed class ProtectedDoubleDrawer : Masked64DrawerBase
    {
        protected override void DrawAndWrite(Rect rect, SerializedProperty property, GUIContent label, out bool changed)
        {
            long bits = ReadBits(property);
            double next = EditorGUI.DoubleField(rect, label, System.BitConverter.Int64BitsToDouble(bits));
            long nextBits = System.BitConverter.DoubleToInt64Bits(next);
            changed = nextBits != bits;
            if (changed)
            {
                WriteBits(property, nextBits);
            }
        }
    }

    [CustomPropertyDrawer(typeof(ProtectedString))]
    internal sealed class ProtectedStringDrawer : ProtectedDrawerBase
    {
        protected override bool IsIntact(SerializedProperty property) => Read(property, out _);

        protected override void DrawAndWrite(Rect rect, SerializedProperty property, GUIContent label, out bool changed)
        {
            Read(property, out string? current);
            // The inspector cannot distinguish null from empty; an untouched null field stays null.
            string next = EditorGUI.TextField(rect, label, current ?? string.Empty);
            changed = next != (current ?? string.Empty);
            if (changed)
            {
                ProtectedString.Encode(next, out int key, out char[]? masked, out int check);
                Field(property, "_key").intValue = key;
                Field(property, "_check").intValue = check;
                SerializedProperty array = Field(property, "_masked");
                array.arraySize = masked!.Length;
                for (int i = 0; i < masked.Length; i++)
                {
                    array.GetArrayElementAtIndex(i).intValue = masked[i];
                }
            }
        }

        private static bool Read(SerializedProperty property, out string? value)
        {
            SerializedProperty array = Field(property, "_masked");
            var masked = new char[array.arraySize];
            for (int i = 0; i < masked.Length; i++)
            {
                masked[i] = (char)array.GetArrayElementAtIndex(i).intValue;
            }

            return ProtectedString.TryDecode(Field(property, "_key").intValue, masked, Field(property, "_check").intValue, out value);
        }
    }

    [CustomPropertyDrawer(typeof(ProtectedVector3))]
    internal sealed class ProtectedVector3Drawer : ProtectedDrawerBase
    {
        protected override bool IsIntact(SerializedProperty property) => Read(property, out _);

        protected override void DrawAndWrite(Rect rect, SerializedProperty property, GUIContent label, out bool changed)
        {
            Read(property, out Vector3 current);
            Vector3 next = EditorGUI.Vector3Field(rect, label, current);
            changed = !next.Equals(current);
            if (changed)
            {
                ProtectedVector3.Encode(next, out int key, out int x, out int y, out int z, out int check);
                Field(property, "_key").intValue = key;
                Field(property, "_x").intValue = x;
                Field(property, "_y").intValue = y;
                Field(property, "_z").intValue = z;
                Field(property, "_check").intValue = check;
            }
        }

        private static bool Read(SerializedProperty property, out Vector3 value) =>
            ProtectedVector3.TryDecode(
                Field(property, "_key").intValue,
                Field(property, "_x").intValue,
                Field(property, "_y").intValue,
                Field(property, "_z").intValue,
                Field(property, "_check").intValue,
                out value);
    }
}
