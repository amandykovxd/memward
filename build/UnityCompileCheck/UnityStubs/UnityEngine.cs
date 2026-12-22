// Hand-written compile-time stubs. They mirror the names and signatures of the small part of the
// UnityEngine API that MemWard uses, so CI can type-check the Unity layer without Unity installed.
// They contain no Unity code; apart from the Vector3 data struct, every member throws if called.
// Do not ship them.
using System;

namespace UnityEngine
{
    public class Object
    {
        public static bool operator ==(Object x, Object y) => throw Stub.Fail();

        public static bool operator !=(Object x, Object y) => throw Stub.Fail();

        public override bool Equals(object other) => throw Stub.Fail();

        public override int GetHashCode() => throw Stub.Fail();

        public string name { get => throw Stub.Fail(); set => throw Stub.Fail(); }
    }

    public class Component : Object
    {
        public GameObject gameObject => throw Stub.Fail();

        public T GetComponent<T>() => throw Stub.Fail();
    }

    public sealed class GameObject : Object
    {
        public T AddComponent<T>()
            where T : Component => throw Stub.Fail();
    }

    public class Behaviour : Component
    {
        public bool enabled { get => throw Stub.Fail(); set => throw Stub.Fail(); }
    }

    public class MonoBehaviour : Behaviour
    {
    }

    public class YieldInstruction
    {
    }

    public class AsyncOperation : YieldInstruction
    {
        public bool isDone => throw Stub.Fail();

        public event Action<AsyncOperation> completed { add => throw Stub.Fail(); remove => throw Stub.Fail(); }
    }

    // Vector3 is a plain data struct, so this stub is functional (fields, constructor, exact
    // equality) to let the Unity-layer unit tests run. Operators still throw.
    public struct Vector3 : IEquatable<Vector3>
    {
        public float x;
        public float y;
        public float z;

        public Vector3(float x, float y, float z)
        {
            this.x = x;
            this.y = y;
            this.z = z;
        }

        public static Vector3 zero => default;

        public bool Equals(Vector3 other) => x.Equals(other.x) && y.Equals(other.y) && z.Equals(other.z);

        public override bool Equals(object other) => other is Vector3 v && Equals(v);

        public override int GetHashCode() => HashCode.Combine(x, y, z);

        public override string ToString() => "(" + x + ", " + y + ", " + z + ")";

        public static Vector3 operator +(Vector3 a, Vector3 b) => throw Stub.Fail();

        public static Vector3 operator *(Vector3 a, float d) => throw Stub.Fail();

        public static bool operator ==(Vector3 lhs, Vector3 rhs) => throw Stub.Fail();

        public static bool operator !=(Vector3 lhs, Vector3 rhs) => throw Stub.Fail();
    }

    public struct Rect
    {
        public Rect(float x, float y, float width, float height) => throw Stub.Fail();

        public float x { get => throw Stub.Fail(); set => throw Stub.Fail(); }

        public float y { get => throw Stub.Fail(); set => throw Stub.Fail(); }

        public float width { get => throw Stub.Fail(); set => throw Stub.Fail(); }

        public float height { get => throw Stub.Fail(); set => throw Stub.Fail(); }
    }

    public class GUIContent
    {
        public GUIContent() => throw Stub.Fail();

        public GUIContent(string text) => throw Stub.Fail();

        public string text { get => throw Stub.Fail(); set => throw Stub.Fail(); }
    }

    public static class Time
    {
        public static double realtimeSinceStartupAsDouble => throw Stub.Fail();

        public static float deltaTime => throw Stub.Fail();
    }

    public static class PlayerPrefs
    {
        public static string GetString(string key, string defaultValue) => throw Stub.Fail();

        public static void SetString(string key, string value) => throw Stub.Fail();

        public static bool HasKey(string key) => throw Stub.Fail();

        public static void DeleteKey(string key) => throw Stub.Fail();

        public static void Save() => throw Stub.Fail();
    }

    public static class SystemInfo
    {
        public const string unsupportedIdentifier = "n/a";

        public static string deviceUniqueIdentifier => throw Stub.Fail();
    }

    public static class Application
    {
        public static string persistentDataPath => throw Stub.Fail();
    }

    public static class Debug
    {
        public static void Log(object message) => throw Stub.Fail();

        public static void LogWarning(object message) => throw Stub.Fail();

        public static void LogWarning(object message, Object context) => throw Stub.Fail();
    }

    [AttributeUsage(AttributeTargets.Field, Inherited = true, AllowMultiple = false)]
    public sealed class SerializeField : Attribute
    {
    }

    [AttributeUsage(AttributeTargets.Field, Inherited = true, AllowMultiple = false)]
    public sealed class HideInInspector : Attribute
    {
    }

    public abstract class PropertyAttribute : Attribute
    {
    }

    [AttributeUsage(AttributeTargets.Field, Inherited = true, AllowMultiple = false)]
    public class TooltipAttribute : PropertyAttribute
    {
        public TooltipAttribute(string tooltip) => throw Stub.Fail();
    }

    [AttributeUsage(AttributeTargets.Field, Inherited = true, AllowMultiple = true)]
    public class HeaderAttribute : PropertyAttribute
    {
        public HeaderAttribute(string header) => throw Stub.Fail();
    }

    [AttributeUsage(AttributeTargets.Field, Inherited = true, AllowMultiple = false)]
    public sealed class MinAttribute : PropertyAttribute
    {
        public MinAttribute(float min) => throw Stub.Fail();
    }

    [AttributeUsage(AttributeTargets.Field, Inherited = true, AllowMultiple = false)]
    public sealed class RangeAttribute : PropertyAttribute
    {
        public RangeAttribute(float min, float max) => throw Stub.Fail();
    }

    [AttributeUsage(AttributeTargets.Class, Inherited = false)]
    public sealed class DisallowMultipleComponent : Attribute
    {
    }

    [AttributeUsage(AttributeTargets.Class, Inherited = false)]
    public sealed class AddComponentMenu : Attribute
    {
        public AddComponentMenu(string menuName) => throw Stub.Fail();
    }

    internal static class Stub
    {
        internal static Exception Fail() => new NotSupportedException("Compile-time stub; this is not UnityEngine.");
    }
}

namespace UnityEngine.Events
{
    public delegate void UnityAction<T0>(T0 arg0);

    [Serializable]
    public abstract class UnityEventBase
    {
    }

    [Serializable]
    public class UnityEvent<T0> : UnityEventBase
    {
        public void AddListener(UnityAction<T0> call) => throw Stub.Fail();

        public void RemoveListener(UnityAction<T0> call) => throw Stub.Fail();

        public void Invoke(T0 arg0) => throw Stub.Fail();
    }
}
