// A small working fake of the UnityEngine members that the package's core and reporting sources use, for
// tests. It contains no Unity code. The public names and signatures are Unity's.
#nullable enable
using System;

namespace UnityEngine
{
    [AttributeUsage(AttributeTargets.Field, Inherited = true, AllowMultiple = false)]
    public sealed class SerializeField : Attribute
    {
    }

    public class YieldInstruction
    {
    }

    public class AsyncOperation : YieldInstruction
    {
        private Action<AsyncOperation>? _completed;

        public event Action<AsyncOperation> completed
        {
            add
            {
                if (isDone)
                {
                    value(this);
                }
                else
                {
                    _completed += value;
                }
            }
            remove => _completed -= value;
        }

        public bool isDone { get; private set; }

        internal void Complete()
        {
            isDone = true;
            _completed?.Invoke(this);
            _completed = null;
        }
    }
}
