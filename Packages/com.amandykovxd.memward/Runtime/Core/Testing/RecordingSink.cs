#nullable enable
using System.Collections.Generic;

namespace MemWard.Testing
{
    /// <summary>
    /// A sink that remembers every detection. Use it in tests to assert that your game reacts
    /// to tampering. Thread-safe.
    /// </summary>
    public sealed class RecordingSink : IDetectionSink
    {
        private readonly object _gate = new object();
        private readonly List<Detection> _items = new List<Detection>();

        /// <summary>A snapshot of the recorded detections, oldest first.</summary>
        public IReadOnlyList<Detection> Detections
        {
            get
            {
                lock (_gate)
                {
                    return _items.ToArray();
                }
            }
        }

        /// <summary>Number of recorded detections.</summary>
        public int Count
        {
            get
            {
                lock (_gate)
                {
                    return _items.Count;
                }
            }
        }

        /// <summary>Number of recorded detections of the given kind.</summary>
        public int CountOf(DetectionKind kind)
        {
            lock (_gate)
            {
                int n = 0;
                foreach (Detection d in _items)
                {
                    if (d.Kind == kind)
                    {
                        n++;
                    }
                }

                return n;
            }
        }

        /// <summary>Forgets all recorded detections.</summary>
        public void Clear()
        {
            lock (_gate)
            {
                _items.Clear();
            }
        }

        /// <inheritdoc />
        public void OnDetection(Detection detection)
        {
            lock (_gate)
            {
                _items.Add(detection);
            }
        }
    }
}
