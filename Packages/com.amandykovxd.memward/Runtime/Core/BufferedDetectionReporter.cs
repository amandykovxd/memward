#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace MemWard
{
    /// <summary>
    /// An optional reporting hook: buffers detections in a bounded queue and hands them to a
    /// caller-supplied delegate in batches when <see cref="FlushAsync"/> is called (for example
    /// from a timer, a coroutine or at the end of a match). It never starts threads or timers itself.
    /// </summary>
    /// <remarks>
    /// When the buffer is full the oldest detection is dropped and <see cref="DroppedCount"/> is
    /// incremented, so a flood of detections cannot grow memory without bound. If the send delegate
    /// throws or is cancelled, the batch is put back at the front of the queue (subject to the same
    /// capacity limit) and the exception propagates to the caller of <see cref="FlushAsync"/>.
    /// </remarks>
    public sealed class BufferedDetectionReporter : IDetectionSink
    {
#if UNITY_WEBGL && !UNITY_EDITOR
        // A WebGL player has one thread and no thread pool. A continuation that may leave the caller's context
        // is queued to the pool there and never runs, so FlushAsync has to stay on the main thread.
        private const bool StayOnCallersContext = true;
#else
        // Everywhere else FlushAsync does not need the caller's thread, so the caller may block on it.
        private const bool StayOnCallersContext = false;
#endif

        private readonly object _gate = new object();
        private readonly LinkedList<Detection> _queue = new LinkedList<Detection>();
        private readonly Func<IReadOnlyList<Detection>, CancellationToken, Task> _send;
        private readonly int _capacity;
        private readonly int _maxBatchSize;
        private long _dropped;
        private int _flushing;

        /// <summary>Creates a reporter.</summary>
        /// <param name="send">
        /// Delivers one batch, e.g. by POSTing <see cref="Detection.ToJson"/> lines to your server. The first
        /// batch of a flush is sent on the thread that called <see cref="FlushAsync"/>; later ones may be sent
        /// on another thread, except in Unity WebGL builds, which have only one.
        /// </param>
        /// <param name="capacity">Maximum number of buffered detections.</param>
        /// <param name="maxBatchSize">Maximum number of detections handed to <paramref name="send"/> at once.</param>
        public BufferedDetectionReporter(
            Func<IReadOnlyList<Detection>, CancellationToken, Task> send,
            int capacity = 256,
            int maxBatchSize = 32)
        {
            if (capacity < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(capacity), "Capacity must be at least 1.");
            }

            if (maxBatchSize < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(maxBatchSize), "Batch size must be at least 1.");
            }

            _send = send ?? throw new ArgumentNullException(nameof(send));
            _capacity = capacity;
            _maxBatchSize = maxBatchSize;
        }

        /// <summary>Number of detections waiting to be sent.</summary>
        public int PendingCount
        {
            get
            {
                lock (_gate)
                {
                    return _queue.Count;
                }
            }
        }

        /// <summary>Number of detections discarded because the buffer was full.</summary>
        public long DroppedCount => Interlocked.Read(ref _dropped);

        /// <inheritdoc />
        public void OnDetection(Detection detection)
        {
            if (detection is null)
            {
                throw new ArgumentNullException(nameof(detection));
            }

            lock (_gate)
            {
                _queue.AddLast(detection);
                TrimFromFront();
            }
        }

        /// <summary>
        /// Sends everything that is currently buffered, one batch at a time. Returns the number of
        /// detections delivered. Concurrent calls are not queued: a call made while another flush
        /// is running returns 0 immediately.
        /// </summary>
        public async Task<int> FlushAsync(CancellationToken cancellationToken = default)
        {
            if (Interlocked.CompareExchange(ref _flushing, 1, 0) != 0)
            {
                return 0;
            }

            int delivered = 0;
            try
            {
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    List<Detection> batch = TakeBatch();
                    if (batch.Count == 0)
                    {
                        return delivered;
                    }

                    try
                    {
                        await _send(batch, cancellationToken).ConfigureAwait(StayOnCallersContext);
                    }
                    catch
                    {
                        Requeue(batch);
                        throw;
                    }

                    delivered += batch.Count;
                }
            }
            finally
            {
                Volatile.Write(ref _flushing, 0);
            }
        }

        private List<Detection> TakeBatch()
        {
            lock (_gate)
            {
                var batch = new List<Detection>(Math.Min(_queue.Count, _maxBatchSize));
                while (batch.Count < _maxBatchSize && _queue.First is { } node)
                {
                    batch.Add(node.Value);
                    _queue.RemoveFirst();
                }

                return batch;
            }
        }

        private void Requeue(List<Detection> batch)
        {
            lock (_gate)
            {
                // Newer detections that arrived during the failed send are kept in preference
                // to the batch we are putting back, so trim the batch's own oldest items first.
                for (int i = batch.Count - 1; i >= 0; i--)
                {
                    if (_queue.Count >= _capacity)
                    {
                        Interlocked.Add(ref _dropped, i + 1);
                        break;
                    }

                    _queue.AddFirst(batch[i]);
                }
            }
        }

        private void TrimFromFront()
        {
            while (_queue.Count > _capacity)
            {
                _queue.RemoveFirst();
                Interlocked.Increment(ref _dropped);
            }
        }
    }
}
