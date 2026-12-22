using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace MemWard.Reporting.Tests
{
    public sealed class AsyncLockTests
    {
        [Fact]
        public async Task Waiters_enter_one_at_a_time_in_order()
        {
            var gate = new AsyncLock();
            Task first = gate.EnterAsync(CancellationToken.None);
            Task second = gate.EnterAsync(CancellationToken.None);
            Task third = gate.EnterAsync(CancellationToken.None);
            Assert.True(first.IsCompletedSuccessfully);

            gate.Exit();
            await second;
            Assert.False(third.IsCompleted);

            gate.Exit();
            await third;

            gate.Exit();
            Assert.True(gate.EnterAsync(CancellationToken.None).IsCompletedSuccessfully);
        }

        [Fact]
        public async Task A_cancelled_wait_gives_up_its_place()
        {
            var gate = new AsyncLock();
            using var cancellation = new CancellationTokenSource();
            await gate.EnterAsync(CancellationToken.None);
            Task cancelled = gate.EnterAsync(cancellation.Token);
            Task next = gate.EnterAsync(CancellationToken.None);

            await cancellation.CancelAsync();

            var exception = await Assert.ThrowsAsync<TaskCanceledException>(() => cancelled);
            Assert.Equal(cancellation.Token, exception.CancellationToken);
            Assert.False(next.IsCompleted);
            gate.Exit();
            await next;
        }

        [Fact]
        public async Task Cancelling_after_the_lock_was_handed_over_changes_nothing()
        {
            var gate = new AsyncLock();
            using var cancellation = new CancellationTokenSource();
            await gate.EnterAsync(CancellationToken.None);
            Task second = gate.EnterAsync(cancellation.Token);
            gate.Exit();

            await cancellation.CancelAsync();

            await second;
            Assert.False(gate.EnterAsync(CancellationToken.None).IsCompleted);
        }

        [Fact]
        public async Task A_cancelled_token_does_not_take_a_free_lock()
        {
            var gate = new AsyncLock();

            await Assert.ThrowsAsync<TaskCanceledException>(() => gate.EnterAsync(new CancellationToken(canceled: true)));

            Assert.True(gate.EnterAsync(CancellationToken.None).IsCompletedSuccessfully);
        }

        [Fact]
        public void A_waiter_resumes_on_its_own_context_after_Exit_returns()
        {
            var context = new ManualContext();
            SynchronizationContext? before = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(context);
            try
            {
                var gate = new AsyncLock();
                bool entered = false;
                async Task EnterAsync()
                {
                    await gate.EnterAsync(CancellationToken.None);
                    entered = true;
                }

                _ = gate.EnterAsync(CancellationToken.None);
                Task waiting = EnterAsync();

                gate.Exit();
                Assert.False(entered);
                context.RunPosted();

                Assert.True(entered);
                Assert.True(waiting.IsCompletedSuccessfully);
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(before);
            }
        }

        /// <summary>Runs posted work only when told to.</summary>
        private sealed class ManualContext : SynchronizationContext
        {
            private readonly Queue<Action> _posted = new Queue<Action>();

            public override void Post(SendOrPostCallback d, object? state) => _posted.Enqueue(() => d(state));

            internal void RunPosted()
            {
                while (_posted.TryDequeue(out Action? work))
                {
                    work();
                }
            }
        }
    }
}
