using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MemWard.Reporting;
using MemWard.Reporting.Tests;
using MemWard.WebGLPlayer;
using Xunit;

namespace MemWard.WebGL.Tests
{
    /// <summary>The way of a detection from the reporter to the receiver, on a player's only thread.</summary>
    public sealed class SendPathTests
    {
        [Fact]
        public void A_flush_continues_after_its_first_batch() => Player.Run(async player =>
        {
            var receiver = new FakeReceiver { Yield = true };
            AnticheatReceiverClient client = NewClient(receiver, player);
            var reporter = new BufferedDetectionReporter(client.SendAsync);
            Report(reporter, 1, 70); // three batches of up to 32

            Assert.Equal(70, await reporter.FlushAsync());

            Report(reporter, 71, 1);
            Assert.Equal(1, await reporter.FlushAsync());
            Assert.Equal(Messages(1, 71), receiver.DeliveredMessages());
        });

        [Fact]
        public void Overlapping_calls_all_finish() => Player.Run(async player =>
        {
            var receiver = new FakeReceiver { Yield = true };
            AnticheatReceiverClient client = NewClient(receiver, player);
            var reporter = new BufferedDetectionReporter(client.SendAsync);
            Report(reporter, 1, 3);

            await Task.WhenAll(reporter.FlushAsync(), client.FlushAsync(), client.HeartbeatAsync(), client.FlushAsync());

            Assert.Equal(Messages(1, 3), receiver.DeliveredMessages());
            Assert.Equal(0, client.PendingRecordCount);
        });

        private static AnticheatReceiverClient NewClient(IAnticheatTransport transport, Player player) =>
            new AnticheatReceiverClient(transport, new AnticheatReceiverOptions { CollectorId = "game-web", TimeSource = player });

        private static void Report(BufferedDetectionReporter reporter, int first, int count)
        {
            foreach (int i in Enumerable.Range(first, count))
            {
                reporter.OnDetection(Records.Numbered(i));
            }
        }

        private static IEnumerable<string> Messages(int first, int count) =>
            Enumerable.Range(first, count).Select(i => Records.Numbered(i).Message);
    }
}
