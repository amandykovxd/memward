#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MemWard.Reporting
{
    /// <summary>
    /// Writes detections to a stream as an anticheat event log: UTF-8 JSON lines ending in LF, starting
    /// with <c>log_segment_opened</c>, in the format the anticheat collector writes. The anticheat tools
    /// read such a file directly: <c>tools/verify_log.py</c> checks its hash chain and
    /// <c>tools/telemetry_shipper.py</c> sends it to a receiver.
    /// </summary>
    /// <remarks>
    /// Subscribe it to a <see cref="DetectionHub"/> to write each detection as it happens, or pass
    /// <see cref="WriteAsync"/> to a <see cref="BufferedDetectionReporter"/>. Each record is flushed to
    /// the stream as soon as it is written. Thread-safe. If a write fails, the stream no longer matches
    /// the chain, so the writer stops and every later call throws.
    /// </remarks>
    public sealed class AnticheatJsonlWriter : IDetectionSink, IDisposable
    {
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        private readonly object _gate = new object();
        private readonly AnticheatEventLog _log;
        private readonly Stream _stream;
        private readonly bool _leaveOpen;
        private Exception? _fault;
        private bool _disposed;

        /// <summary>Starts a new event log on <paramref name="stream"/> and writes its opening record.</summary>
        /// <param name="stream">A writable stream, positioned where the log should start.</param>
        /// <param name="options">Mapping settings; <c>null</c> uses the defaults.</param>
        /// <param name="leaveOpen">Whether <see cref="Dispose"/> leaves <paramref name="stream"/> open.</param>
        public AnticheatJsonlWriter(Stream stream, AnticheatEventOptions? options = null, bool leaveOpen = false)
            : this(stream, new AnticheatEventLog(options), leaveOpen)
        {
        }

        internal AnticheatJsonlWriter(Stream stream, AnticheatEventLog log, bool leaveOpen)
        {
            _stream = stream ?? throw new ArgumentNullException(nameof(stream));
            if (!stream.CanWrite)
            {
                throw new ArgumentException("The stream is not writable.", nameof(stream));
            }

            _log = log;
            _leaveOpen = leaveOpen;
            lock (_gate)
            {
                Write(log.Opening);
            }
        }

        /// <summary>The chain seed of this log, also in its opening record.</summary>
        public string ChainSeed => _log.ChainSeed;

        /// <summary>The <c>seq</c> of the last record written.</summary>
        public long LastSequence => _log.LastSequence;

        /// <summary>The <c>chain</c> value of the last record written.</summary>
        public string ChainHead => _log.ChainHead;

        /// <summary>
        /// Opens (or creates) <paramref name="path"/> and appends a new log segment to it. Earlier segments
        /// stay in the file; the anticheat tools verify and ship each segment from its own
        /// <c>log_segment_opened</c> record. Others may read the file while it is open.
        /// </summary>
        /// <param name="path">The log file.</param>
        /// <param name="options">Mapping settings; <c>null</c> uses the defaults.</param>
        public static AnticheatJsonlWriter Open(string path, AnticheatEventOptions? options = null)
        {
            if (path is null)
            {
                throw new ArgumentNullException(nameof(path));
            }

            var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
            try
            {
                if (stream.Length > 0)
                {
                    // A writer that crashed mid-record left a partial line: end it, so the new segment
                    // starts on a line of its own.
                    stream.Seek(-1, SeekOrigin.End);
                    if (stream.ReadByte() != '\n')
                    {
                        stream.WriteByte((byte)'\n');
                    }
                }

                stream.Seek(0, SeekOrigin.End);
                return new AnticheatJsonlWriter(stream, options, leaveOpen: false);
            }
            catch
            {
                stream.Dispose();
                throw;
            }
        }

        /// <summary>Appends one detection to the log.</summary>
        public void OnDetection(Detection detection)
        {
            if (detection is null)
            {
                throw new ArgumentNullException(nameof(detection));
            }

            lock (_gate)
            {
                ThrowIfUnusable();
                Write(_log.Append(detection));
            }
        }

        /// <summary>
        /// Appends detections to the log. Its signature matches the delegate of
        /// <see cref="BufferedDetectionReporter"/>: <c>new BufferedDetectionReporter(writer.WriteAsync)</c>.
        /// The writes are synchronous; the returned task has already completed.
        /// </summary>
        public Task WriteAsync(IReadOnlyList<Detection> detections, CancellationToken cancellationToken = default)
        {
            if (detections is null)
            {
                throw new ArgumentNullException(nameof(detections));
            }

            cancellationToken.ThrowIfCancellationRequested();
            lock (_gate)
            {
                ThrowIfUnusable();

                // Check everything first, so a bad batch writes nothing and the reporter can keep it.
                var severities = new AnticheatSeverity[detections.Count];
                for (int i = 0; i < severities.Length; i++)
                {
                    if (detections[i] is null)
                    {
                        throw new ArgumentException("Detections must not contain null.", nameof(detections));
                    }

                    severities[i] = _log.SeverityOf(detections[i]);
                }

                for (int i = 0; i < severities.Length; i++)
                {
                    Write(_log.Append(detections[i], severities[i]));
                }
            }

            return Task.CompletedTask;
        }

        /// <summary>Flushes and, unless the writer was created with <c>leaveOpen</c>, closes the stream.</summary>
        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                if (!_leaveOpen)
                {
                    _stream.Dispose();
                }
            }
        }

        private void ThrowIfUnusable()
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(AnticheatJsonlWriter));
            }

            if (_fault != null)
            {
                throw new InvalidOperationException("An earlier write failed; the log can no longer be continued.", _fault);
            }
        }

        private void Write(AnticheatRecord record)
        {
            byte[] bytes = Utf8.GetBytes(record.Line + "\n");
            try
            {
                _stream.Write(bytes, 0, bytes.Length);
                _stream.Flush();
            }
            catch (Exception ex)
            {
                _fault = ex;
                throw;
            }
        }
    }
}
