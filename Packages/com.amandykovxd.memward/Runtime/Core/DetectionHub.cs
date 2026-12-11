#nullable enable
using System;
using System.Threading;

namespace MemWard
{
    /// <summary>Receives detections from a <see cref="DetectionHub"/>.</summary>
    /// <remarks>
    /// Implementations may be called from any thread that triggered a detection (for example a
    /// background thread reading a tampered protected value), so they must be thread-safe.
    /// They should also be fast: they run synchronously inside the call that detected the problem.
    /// </remarks>
    public interface IDetectionSink
    {
        /// <summary>Called once per detection.</summary>
        void OnDetection(Detection detection);
    }

    /// <summary>
    /// Fans detections out to subscribed sinks. Thread-safe; subscription uses copy-on-write so
    /// reporting never takes a lock. A sink that throws does not stop the other sinks from running;
    /// the exception is passed to <see cref="SinkFaulted"/> instead.
    /// </summary>
    public sealed class DetectionHub
    {
        private IDetectionSink[] _sinks = Array.Empty<IDetectionSink>();
        private long _reportedCount;

        /// <summary>
        /// The process-wide hub. Protected value types always report here, and components that
        /// accept a hub use it when none is given.
        /// </summary>
        public static DetectionHub Default { get; } = new DetectionHub();

        /// <summary>Raised when a sink throws while handling a detection. Handlers must not throw.</summary>
        public event Action<IDetectionSink, Detection, Exception>? SinkFaulted;

        /// <summary>Total number of detections passed to <see cref="Report(Detection)"/> since creation.</summary>
        public long ReportedCount => Interlocked.Read(ref _reportedCount);

        /// <summary>Number of currently subscribed sinks.</summary>
        public int SinkCount => Volatile.Read(ref _sinks).Length;

        /// <summary>Subscribes a sink. Dispose the returned handle to unsubscribe.</summary>
        public IDisposable Subscribe(IDetectionSink sink)
        {
            if (sink is null)
            {
                throw new ArgumentNullException(nameof(sink));
            }

            while (true)
            {
                IDetectionSink[] current = Volatile.Read(ref _sinks);
                var next = new IDetectionSink[current.Length + 1];
                Array.Copy(current, next, current.Length);
                next[current.Length] = sink;
                if (ReferenceEquals(Interlocked.CompareExchange(ref _sinks, next, current), current))
                {
                    return new Subscription(this, sink);
                }
            }
        }

        /// <summary>Subscribes a delegate. Dispose the returned handle to unsubscribe.</summary>
        public IDisposable Subscribe(Action<Detection> callback) =>
            Subscribe(new CallbackSink(callback ?? throw new ArgumentNullException(nameof(callback))));

        /// <summary>Delivers a detection to every subscribed sink.</summary>
        public void Report(Detection detection)
        {
            if (detection is null)
            {
                throw new ArgumentNullException(nameof(detection));
            }

            Interlocked.Increment(ref _reportedCount);
            IDetectionSink[] sinks = Volatile.Read(ref _sinks);
            for (int i = 0; i < sinks.Length; i++)
            {
                try
                {
                    sinks[i].OnDetection(detection);
                }
#pragma warning disable CA1031 // A faulty sink must not break detection delivery to other sinks.
                catch (Exception ex)
#pragma warning restore CA1031
                {
                    SinkFaulted?.Invoke(sinks[i], detection, ex);
                }
            }
        }

        /// <summary>Convenience overload that stamps the detection with <see cref="DateTime.UtcNow"/>.</summary>
        public void Report(DetectionKind kind, string source, string message) =>
            Report(new Detection(kind, source, message, DateTime.UtcNow));

        private void Unsubscribe(IDetectionSink sink)
        {
            while (true)
            {
                IDetectionSink[] current = Volatile.Read(ref _sinks);
                int index = Array.IndexOf(current, sink);
                if (index < 0)
                {
                    return;
                }

                var next = new IDetectionSink[current.Length - 1];
                Array.Copy(current, 0, next, 0, index);
                Array.Copy(current, index + 1, next, index, current.Length - index - 1);
                if (ReferenceEquals(Interlocked.CompareExchange(ref _sinks, next, current), current))
                {
                    return;
                }
            }
        }

        private sealed class Subscription : IDisposable
        {
            private DetectionHub? _hub;
            private readonly IDetectionSink _sink;

            public Subscription(DetectionHub hub, IDetectionSink sink)
            {
                _hub = hub;
                _sink = sink;
            }

            public void Dispose() => Interlocked.Exchange(ref _hub, null)?.Unsubscribe(_sink);
        }
    }

    /// <summary>Adapts a delegate to <see cref="IDetectionSink"/>.</summary>
    public sealed class CallbackSink : IDetectionSink
    {
        private readonly Action<Detection> _callback;

        /// <summary>Creates a sink that invokes <paramref name="callback"/> for every detection.</summary>
        public CallbackSink(Action<Detection> callback) =>
            _callback = callback ?? throw new ArgumentNullException(nameof(callback));

        /// <inheritdoc />
        public void OnDetection(Detection detection) => _callback(detection);
    }
}
