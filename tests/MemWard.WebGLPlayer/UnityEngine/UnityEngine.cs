// A small fake of the UnityEngine members that the package's core and reporting sources use. It contains
// no Unity code. Public names and signatures are Unity's.
using System;

namespace UnityEngine
{
    [AttributeUsage(AttributeTargets.Field, Inherited = true, AllowMultiple = false)]
    public sealed class SerializeField : Attribute
    {
    }
}
