using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace MemWard.Tests
{
    public sealed class BufferedDetectionReporterTests
    {
        private static Detection Numbered(int i) =>
            new Detection(DetectionKind.Custom, "s", i.ToString(System.Globalization.CultureInfo.InvariantCulture), DateTime.UtcNow);

        [Fact]
        public async Task Flush_sends_in_batches_in_order()
        {
            var batches = new List<List<string>>();
            var reporter = new BufferedDetectionReporter(
                (batch, _) =>
                {
                    batches.Add(new List<Detection>(batch).ConvertAll(d => d.Message));
                    return Task.CompletedTask;
                },
                capacity: 100,
                maxBatchSize: 3);
            for (int i = 0; i < 7; i++)
            {
                reporter.OnDetection(Numbered(i));
            }

            int sent = await reporter.FlushAsync();

            Assert.Equal(7, sent);
            Assert.Equal(new[] { 3, 3, 1 }, batches.ConvertAll(b => b.Count));
            Assert.Equal("0", batches[0][0]);
            Assert.Equal("6", batches[2][0]);
            Assert.Equal(0, reporter.PendingCount);
        }

        [Fact]
        public void Overflow_drops_the_oldest()
        {
            var reporter = new BufferedDetectionReporter((_, _) => Task.CompletedTask, capacity: 3);
            for (int i = 0; i < 5; i++)
            {
                reporter.OnDetection(Numbered(i));
            }

            Assert.Equal(3, reporter.PendingCount);
            Assert.Equal(2, reporter.DroppedCount);
        }

        [Fact]
        public async Task Failed_send_keeps_the_batch_for_the_next_flush()
        {
            bool fail = true;
            var received = new List<string>();
            var reporter = new BufferedDetectionReporter(
                (batch, _) =>
                {
                    if (fail)
                    {
                        throw new System.Net.Http.HttpRequestException("offline");
                    }

                    foreach (Detection d in batch)
                    {
                        received.Add(d.Message);
                    }

                    return Task.CompletedTask;
                },
                capacity: 10,
                maxBatchSize: 2);
            reporter.OnDetection(Numbered(1));
            reporter.OnDetection(Numbered(2));
            reporter.OnDetection(Numbered(3));

            await Assert.ThrowsAsync<System.Net.Http.HttpRequestException>(() => reporter.FlushAsync());
            Assert.Equal(3, reporter.PendingCount);

            fail = false;
            Assert.Equal(3, await reporter.FlushAsync());
            Assert.Equal(new[] { "1", "2", "3" }, received);
        }

        [Fact]
        public async Task Cancellation_requeues_and_propagates()
        {
            using var cts = new CancellationTokenSource();
            var reporter = new BufferedDetectionReporter(
                (_, ct) =>
                {
                    cts.Cancel();
                    ct.ThrowIfCancellationRequested();
                    return Task.CompletedTask;
                });
            reporter.OnDetection(Numbered(1));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reporter.FlushAsync(cts.Token));
            Assert.Equal(1, reporter.PendingCount);
        }

        [Fact]
        public async Task Concurrent_flush_returns_immediately()
        {
            var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var reporter = new BufferedDetectionReporter((_, _) => gate.Task);
            reporter.OnDetection(Numbered(1));
            Task<int> first = reporter.FlushAsync();
            Assert.Equal(0, await reporter.FlushAsync());
            gate.SetResult(true);
            Assert.Equal(1, await first);
        }

        [Fact]
        public void Works_as_a_hub_sink()
        {
            var hub = new DetectionHub();
            var reporter = new BufferedDetectionReporter((_, _) => Task.CompletedTask);
            using IDisposable sub = hub.Subscribe(reporter);
            hub.Report(DetectionKind.Custom, "s", "m");
            Assert.Equal(1, reporter.PendingCount);
        }

        [Fact]
        public void Invalid_arguments_are_rejected()
        {
            Assert.Throws<ArgumentNullException>(() => new BufferedDetectionReporter(null!));
            Assert.Throws<ArgumentOutOfRangeException>(() => new BufferedDetectionReporter((_, _) => Task.CompletedTask, capacity: 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => new BufferedDetectionReporter((_, _) => Task.CompletedTask, maxBatchSize: 0));
        }
    }
}
