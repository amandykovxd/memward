using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MemWard.Reporting;
using MemWard.Reporting.Tests;
using MemWard.WebGLPlayer;
using Xunit;

namespace MemWard.WebGL.Tests
{
    /// <summary>
    /// The way of a detection from the reporter through the client and the <c>UnityWebRequest</c> transport
    /// to an in-memory receiver, on a player's only thread.
    /// </summary>
    public sealed class SendPathTests
    {
        [Fact]
        public void A_flush_continues_after_its_first_batch() => Player.Run(async player =>
        {
            var receiver = new FakeReceiver();
            AnticheatReceiverClient client = NewClient(player, request => Answer(receiver, request));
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
            var receiver = new FakeReceiver();
            AnticheatReceiverClient client = NewClient(player, request => Answer(receiver, request));
            var reporter = new BufferedDetectionReporter(client.SendAsync);
            Report(reporter, 1, 3);

            // The token makes a difference: .NET's SemaphoreSlim, which must not come back into the client, needs
            // the thread pool only for a wait that can be cancelled. Unity's always does.
            using var cancellation = new CancellationTokenSource();
            CancellationToken token = cancellation.Token;
            await Task.WhenAll(
                reporter.FlushAsync(token), client.FlushAsync(token), client.HeartbeatAsync(token), client.FlushAsync(token));

            Assert.Equal(Messages(1, 3), receiver.DeliveredMessages());
            Assert.Equal(0, client.PendingRecordCount);
        });

        // The receiver refuses a repeated request that is not the same to the byte, which would stop the client.
        [Fact]
        public void Every_detection_arrives_exactly_once_despite_failures() => Player.Run(async player =>
        {
            var random = new Random(20260301);
            var receiver = new FakeReceiver();
            bool failing = true;
            AnticheatReceiverClient client = NewClient(player, request =>
            {
                int luck = failing ? random.Next(12) : int.MaxValue;
                if (luck == 0)
                {
                    return ServerAnswer.NoConnection; // before the receiver got the request
                }

                if (luck == 1)
                {
                    return new ServerAnswer(503, "Service Unavailable");
                }

                ServerAnswer answer = Answer(receiver, request);
                answer.DelaySeconds = 0.2;
                answer.BytesPerFrame = 40;
                answer.BreaksOff = luck == 2;
                return luck switch
                {
                    3 => ServerAnswer.NoConnection,
                    4 => ServerAnswer.Silence,
                    _ => answer,
                };
            });
            var reporter = new BufferedDetectionReporter(client.SendAsync, maxBatchSize: 4);
            int reported = 0;

            for (int round = 0; round < 60; round++)
            {
                int count = random.Next(10);
                Report(reporter, reported + 1, count);
                reported += count;
                failing = round < 55;
                try
                {
                    await reporter.FlushAsync();
                    await client.FlushAsync();
                }
                catch (Exception ex) when (failing && (ex is IOException || (ex is AnticheatReceiverException { IsTransient: true })))
                {
                    // The next round repeats the request.
                }

                await player.WaitAsync(5);
            }

            Assert.True(receiver.Duplicates > 0);
            Assert.Null(client.Fault);
            Assert.Equal(reported, client.DeliveredCount);
            Assert.Equal(Messages(1, reported), receiver.DeliveredMessages());
            FakeReceiver.Session session = Assert.Single(receiver.Sessions);
            Records.VerifyChain(session.Records);
            Assert.True(session.LastHeartbeatSeq > 0);
        });

        private static AnticheatReceiverClient NewClient(Player player, Func<ServerRequest, ServerAnswer> server)
        {
            player.Network.Server = server;
            return new AnticheatReceiverClient(
                new UnityWebRequestAnticheatTransport(new Uri("https://receiver.test"), "0123456789abcdef0123456789abcdef"),
                new AnticheatReceiverOptions { CollectorId = "game-web", TimeSource = player });
        }

        private static ServerAnswer Answer(FakeReceiver receiver, ServerRequest request)
        {
            AnticheatTransportResponse response =
                receiver.SendAsync(request.Method, request.Uri.AbsolutePath, request.Text, CancellationToken.None).GetAwaiter().GetResult();
            return new ServerAnswer(response.StatusCode, response.Body);
        }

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
