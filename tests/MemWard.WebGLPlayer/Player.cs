#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace MemWard.WebGLPlayer
{
    /// <summary>
    /// Runs code the way a Unity WebGL player does: on one thread, frame by frame. What is posted to its
    /// <see cref="SynchronizationContext"/> runs in the next frame, as in Unity's own context.
    /// </summary>
    /// <remarks>
    /// A WebGL player has no second thread and no thread pool, but the .NET runtime running the tests has
    /// both. Work that comes back to the player from another thread would be lost in WebGL, so
    /// <see cref="Run"/> fails when that happens. It also fails if a web request is not disposed.
    /// </remarks>
    internal sealed class Player : SynchronizationContext, ITimeSource
    {
        private const double FrameSeconds = 1.0 / 60;

        /// <summary>Ten simulated minutes: anything still waiting then waits for something that will never happen.</summary>
        private const int MaxFrames = 36_000;

        [ThreadStatic]
        private static Player? _running;

        private static readonly DateTime Start = new DateTime(2026, 3, 1, 12, 0, 0, DateTimeKind.Utc);

        private readonly int _thread = Environment.CurrentManagedThreadId;
        private readonly object _gate = new object();
        private readonly List<(double Due, TaskCompletionSource<bool> Done)> _waits = new List<(double, TaskCompletionSource<bool>)>();
        private readonly bool _otherThreads;
        private List<Action> _posted = new List<Action>();
        private string? _postedFromElsewhere;

        private Player(bool otherThreads) => _otherThreads = otherThreads;

        /// <summary>The player whose main thread this is. Throws on any other thread, as most of Unity's API does.</summary>
        internal static Player Running => _running ?? throw new InvalidOperationException("This can only be called from the main thread.");

        internal Network Network { get; } = new Network();

        /// <summary>Simulated seconds since the player started.</summary>
        internal double Time { get; private set; }

        /// <inheritdoc />
        public long MonotonicTicks => (long)(Time * TimeSpan.TicksPerSecond);

        /// <inheritdoc />
        public long UtcTicks => Start.Ticks + MonotonicTicks;

        /// <summary>Starts a player on this thread and runs frames until the game's task is done.</summary>
        /// <param name="game">Runs on the player's main thread.</param>
        /// <param name="otherThreads">Allows work from other threads, which exist in the editor and in other players.</param>
        internal static void Run(Func<Player, Task> game, bool otherThreads = false)
        {
            SynchronizationContext? before = Current;
            var player = new Player(otherThreads);
            _running = player;
            SetSynchronizationContext(player);
            try
            {
                Task task = game(player);
                for (int frame = 0; !task.IsCompleted; frame++)
                {
                    if (frame == MaxFrames)
                    {
                        throw new TimeoutException("The game is still waiting after ten simulated minutes.");
                    }

                    player.Frame();
                }

                task.GetAwaiter().GetResult();
                if (player.Network.Live != 0)
                {
                    throw new InvalidOperationException(player.Network.Live + " web requests or handlers were not disposed.");
                }
            }
            finally
            {
                SetSynchronizationContext(before);
                _running = null;
            }
        }

        /// <summary>Waits like <c>WaitForSecondsRealtime</c>: in frames, without a timer.</summary>
        internal Task WaitAsync(double seconds)
        {
            var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _waits.Add((Time + seconds, done));
            return done.Task;
        }

        /// <inheritdoc />
        public override void Post(SendOrPostCallback d, object? state)
        {
            lock (_gate)
            {
                if (!_otherThreads && Environment.CurrentManagedThreadId != _thread)
                {
                    _postedFromElsewhere ??= Environment.StackTrace;
                }

                _posted.Add(() => d(state));
            }
        }

        /// <inheritdoc />
        public override SynchronizationContext CreateCopy() => this;

        private void Frame()
        {
            if (_otherThreads)
            {
                Thread.Sleep(1); // Let them run: simulated time is not theirs.
            }

            Time += FrameSeconds;
            Network.Update();
            foreach ((double _, TaskCompletionSource<bool> done) in _waits.FindAll(w => w.Due <= Time))
            {
                done.SetResult(true);
            }

            _waits.RemoveAll(w => w.Due <= Time);

            List<Action> work;
            lock (_gate)
            {
                if (_postedFromElsewhere != null)
                {
                    throw new InvalidOperationException("Work came back from a thread that a WebGL player does not have:\n" + _postedFromElsewhere);
                }

                work = _posted;
                _posted = new List<Action>();
            }

            foreach (Action action in work)
            {
                action();
            }
        }
    }
}
