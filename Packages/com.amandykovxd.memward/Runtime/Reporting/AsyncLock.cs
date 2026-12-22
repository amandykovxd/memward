#nullable enable
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace MemWard.Reporting
{
    /// <summary>Lets one asynchronous operation in at a time, in the order they asked.</summary>
    /// <remarks>
    /// It replaces <see cref="SemaphoreSlim"/> because of Unity WebGL players, which have no thread pool. In
    /// Unity's class library <c>SemaphoreSlim.Release</c> hands over to a waiting caller through the pool: in
    /// WebGL that caller never continues, yet it already owns the semaphore, so every later call waits
    /// forever too. Here a waiter resumes on the <see cref="SynchronizationContext"/> it is awaited on,
    /// which in Unity means the main thread.
    /// </remarks>
    internal sealed class AsyncLock
    {
        private readonly LinkedList<TaskCompletionSource<bool>> _waiters = new LinkedList<TaskCompletionSource<bool>>();
        private bool _held;

        /// <summary>Takes the lock once the callers before this one are done. A cancelled wait does not take it.</summary>
        internal Task EnterAsync(CancellationToken cancellationToken)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return Task.FromCanceled(cancellationToken);
            }

            LinkedListNode<TaskCompletionSource<bool>> waiter;
            lock (_waiters)
            {
                if (!_held)
                {
                    _held = true;
                    return Task.CompletedTask;
                }

                waiter = _waiters.AddLast(new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously));
            }

            return WaitAsync(waiter, cancellationToken);
        }

        /// <summary>Hands the lock to the caller that has waited longest, or frees it.</summary>
        internal void Exit()
        {
            TaskCompletionSource<bool> next;
            lock (_waiters)
            {
                if (_waiters.First is null)
                {
                    _held = false;
                    return;
                }

                next = _waiters.First.Value;
                _waiters.RemoveFirst();
            }

            next.SetResult(true);
        }

        private async Task WaitAsync(LinkedListNode<TaskCompletionSource<bool>> waiter, CancellationToken cancellationToken)
        {
            using (cancellationToken.Register(() => GiveUp(waiter, cancellationToken)))
            {
                await waiter.Value.Task;
            }
        }

        private void GiveUp(LinkedListNode<TaskCompletionSource<bool>> waiter, CancellationToken cancellationToken)
        {
            lock (_waiters)
            {
                if (waiter.List is null)
                {
                    return; // The lock is already on its way to this waiter, who will release it.
                }

                _waiters.Remove(waiter);
            }

            waiter.Value.TrySetCanceled(cancellationToken);
        }
    }
}
