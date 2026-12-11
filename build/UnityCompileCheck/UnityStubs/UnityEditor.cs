// Hand-written compile-time stubs mirroring the small part of the UnityEditor API that MemWard's
// inspector drawers use. They contain no Unity code and every member throws if called.
using System;
using System.Reflection;
using UnityEngine;

namespace UnityEditor
{
    public enum MessageType
    {
        None = 0,
        Info = 1,
        Warning = 2,
        Error = 3,
    }

    public class SerializedProperty
    {
        public int intValue { get => throw Fail(); set => throw Fail(); }

        public long longValue { get => throw Fail(); set => throw Fail(); }

        public int arraySize { get => throw Fail(); set => throw Fail(); }

        public string propertyPath => throw Fail();

        public bool hasMultipleDifferentValues => throw Fail();

        public SerializedProperty FindPropertyRelative(string relativePropertyPath) => throw Fail();

        public SerializedProperty GetArrayElementAtIndex(int index) => throw Fail();

        internal static Exception Fail() => new NotSupportedException("Compile-time stub; this is not UnityEditor.");
    }

    public abstract class GUIDrawer
    {
    }

    public abstract class PropertyDrawer : GUIDrawer
    {
        public FieldInfo fieldInfo => throw SerializedProperty.Fail();

        public virtual void OnGUI(Rect position, SerializedProperty property, GUIContent label) => throw SerializedProperty.Fail();

        public virtual float GetPropertyHeight(SerializedProperty property, GUIContent label) => throw SerializedProperty.Fail();
    }

    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
    public sealed class CustomPropertyDrawer : Attribute
    {
        public CustomPropertyDrawer(Type type) => throw SerializedProperty.Fail();

        public CustomPropertyDrawer(Type type, bool useForChildren) => throw SerializedProperty.Fail();
    }

    public static class EditorGUIUtility
    {
        public static float singleLineHeight => throw SerializedProperty.Fail();

        public static float standardVerticalSpacing => throw SerializedProperty.Fail();
    }

    public sealed class EditorGUI
    {
        public static bool showMixedValue { get => throw SerializedProperty.Fail(); set => throw SerializedProperty.Fail(); }

        public static GUIContent BeginProperty(Rect totalPosition, GUIContent label, SerializedProperty property) => throw SerializedProperty.Fail();

        public static void EndProperty() => throw SerializedProperty.Fail();

        public static void BeginChangeCheck() => throw SerializedProperty.Fail();

        public static bool EndChangeCheck() => throw SerializedProperty.Fail();

        public static int IntField(Rect position, GUIContent label, int value) => throw SerializedProperty.Fail();

        public static long LongField(Rect position, GUIContent label, long value) => throw SerializedProperty.Fail();

        public static float FloatField(Rect position, GUIContent label, float value) => throw SerializedProperty.Fail();

        public static double DoubleField(Rect position, GUIContent label, double value) => throw SerializedProperty.Fail();

        public static bool Toggle(Rect position, GUIContent label, bool value) => throw SerializedProperty.Fail();

        public static string TextField(Rect position, GUIContent label, string text) => throw SerializedProperty.Fail();

        public static Vector3 Vector3Field(Rect position, GUIContent label, Vector3 value) => throw SerializedProperty.Fail();

        public static void HelpBox(Rect position, string message, MessageType type) => throw SerializedProperty.Fail();
    }
}
