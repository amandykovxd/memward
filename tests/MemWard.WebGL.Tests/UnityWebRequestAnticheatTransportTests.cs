using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MemWard.Reporting;
using MemWard.WebGLPlayer;
using Xunit;

namespace MemWard.WebGL.Tests
{
    /// <summary>
    /// The transport against the fake <c>UnityWebRequest</c>. <see cref="Player.Run"/> also checks, in every
    /// test, that no request is left undisposed and that nothing needs a second thread.
    /// </summary>
    public sealed class UnityWebRequestAnticheatTransportTests
    {
        private const string Token = "0123456789abcdef0123456789abcdef";
        private const int MaxResponseBytes = 1024 * 1024;

        private static readonly Uri Receiver = new Uri("https://receiver.test");

        [Fact]
        public void Posts_JSON_with_the_token_and_returns_the_answer() => Player.Run(async player =>
        {
            // One byte per frame, so every character of more than one byte arrives in pieces.
            player.Network.Server = _ => new ServerAnswer(201, "{\"name\":\"Zoë 玩家 🎮\"}") { BytesPerFrame = 1 };
            var transport = new UnityWebRequestAnticheatTransport(new Uri("https://receiver.test:8443/anticheat/"), Token);

            AnticheatTransportResponse response = await transport.SendAsync("POST", "/v1/sessions", "{\"n\":\"é🎮\"}", CancellationToken.None);

            Assert.Equal(201, response.StatusCode);
            Assert.Equal("{\"name\":\"Zoë 玩家 🎮\"}", response.Body);
            ServerRequest request = Assert.Single(player.Network.Requests);
            Assert.Equal("POST", request.Method);
            Assert.Equal("https://receiver.test:8443/anticheat/v1/sessions", request.Uri.AbsoluteUri);
            Assert.Equal(new UTF8Encoding(false).GetBytes("{\"n\":\"é🎮\"}"), request.Body);
            Assert.Equal(
                new Dictionary<string, string>
                {
                    ["Accept"] = "application/json",
                    ["Authorization"] = "Bearer " + Token,
                    ["Content-Type"] = "application/json",
                },
                request.Headers.ToDictionary(h => h.Key, h => h.Value));
        });

        [Fact]
        public void Gets_without_a_body() => Player.Run(async player =>
        {
            player.Network.Server = _ => new ServerAnswer(200);
            var transport = new UnityWebRequestAnticheatTransport(Receiver, Token);

            AnticheatTransportResponse response = await transport.SendAsync("GET", "/v1/sessions/ab", null, CancellationToken.None);

            Assert.Equal(200, response.StatusCode);
            Assert.Empty(response.Body);
            ServerRequest request = Assert.Single(player.Network.Requests);
            Assert.Equal("GET", request.Method);
            Assert.Null(request.Body);
            Assert.Equal(new[] { "Accept", "Authorization" }, request.Headers.Keys.Order());
        });

        [Theory]
        [InlineData(400)]
        [InlineData(401)]
        [InlineData(404)]
        [InlineData(409)]
        [InlineData(413)]
        [InlineData(422)]
        [InlineData(429)]
        [InlineData(500)]
        [InlineData(503)]
        public void Returns_HTTP_errors_with_their_body(int status) => Player.Run(async player =>
        {
            player.Network.Server = _ => new ServerAnswer(status, "{\"error\":{\"code\":\"x\"}}");
            var transport = new UnityWebRequestAnticheatTransport(Receiver, Token);

            AnticheatTransportResponse response = await transport.SendAsync("POST", "/v1/sessions", "{}", CancellationToken.None);

            Assert.Equal(status, response.StatusCode);
            Assert.Equal("{\"error\":{\"code\":\"x\"}}", response.Body);
        });

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Throws_when_no_complete_answer_arrives(bool browser) => Player.Run(async player =>
        {
            player.Network.IsBrowser = browser;
            var transport = new UnityWebRequestAnticheatTransport(Receiver, Token);
            ServerAnswer[] failures =
            {
                ServerAnswer.NoConnection,
                new ServerAnswer(200, "{\"accepted\":tr") { BreaksOff = true },
                new ServerAnswer(409, "{\"error\":{\"code\":\"session_t") { BreaksOff = true },
                new ServerAnswer(503, "{\"err") { BreaksOff = true },
                new ServerAnswer(0), // finished, but without a status
            };
            foreach (ServerAnswer failure in failures)
            {
                player.Network.Server = _ => failure;

                await Assert.ThrowsAsync<IOException>(() => transport.SendAsync("POST", "/v1/sessions", "{}", CancellationToken.None));
            }

            Assert.Equal(failures.Length, player.Network.Requests.Count);
        });

        [Theory]
        [InlineData(null, 10)]
        [InlineData(3, 3)]
        public void Gives_up_after_the_timeout(int? timeoutSeconds, int expected) => Player.Run(async player =>
        {
            UnityWebRequestAnticheatTransport transport = timeoutSeconds is int seconds
                ? new UnityWebRequestAnticheatTransport(Receiver, Token, seconds)
                : new UnityWebRequestAnticheatTransport(Receiver, Token);

            player.Network.Server = _ => new ServerAnswer(200) { DelaySeconds = expected - 0.5 };
            Assert.Equal(200, (await transport.SendAsync("POST", "/v1/sessions", "{}", CancellationToken.None)).StatusCode);

            double start = player.Time;
            player.Network.Server = _ => ServerAnswer.Silence;
            IOException error = await Assert.ThrowsAsync<IOException>(
                () => transport.SendAsync("POST", "/v1/sessions", "{}", CancellationToken.None));

            Assert.Contains("timeout", error.Message, StringComparison.Ordinal);
            Assert.InRange(player.Time - start, expected, expected + 0.1);
        });

        [Fact]
        public void Cancellation_aborts_the_request() => Player.Run(async player =>
        {
            player.Network.Server = _ => ServerAnswer.Silence;
            var transport = new UnityWebRequestAnticheatTransport(Receiver, Token);
            using var cancellation = new CancellationTokenSource();

            Task<AnticheatTransportResponse> sending = transport.SendAsync("POST", "/v1/sessions", "{}", cancellation.Token);
            await player.WaitAsync(1);
            Assert.False(sending.IsCompleted);
            cancellation.Cancel();

            OperationCanceledException canceled = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sending);
            Assert.Equal(cancellation.Token, canceled.CancellationToken);
            Assert.Equal(1, player.Network.Aborted);
            Assert.InRange(player.Time, 1, 1.1);
        });

        [Fact]
        public void A_cancelled_token_sends_nothing() => Player.Run(async player =>
        {
            var transport = new UnityWebRequestAnticheatTransport(Receiver, Token);

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => transport.SendAsync("POST", "/v1/sessions", "{}", new CancellationToken(true)));

            Assert.Empty(player.Network.Requests);
        });

        [Fact]
        public void Cancelling_too_late_does_not_lose_the_answer() => Player.Run(async player =>
        {
            player.Network.Server = _ => new ServerAnswer(200);
            var transport = new UnityWebRequestAnticheatTransport(Receiver, Token);
            using var cancellation = new CancellationTokenSource();

            // The answer arrives at the start of the next frame. This runs then, before the transport reads it.
            Task<AnticheatTransportResponse> sending = transport.SendAsync("POST", "/v1/sessions", "{}", cancellation.Token);
            player.Post(_ => cancellation.Cancel(), null);

            Assert.Equal(200, (await sending).StatusCode);
            Assert.True(cancellation.IsCancellationRequested);
            Assert.Equal(0, player.Network.Aborted);
        });

        [Fact]
        public void Limits_the_size_of_the_answer() => Player.Run(async player =>
        {
            const int Piece = 64 * 1024;
            var transport = new UnityWebRequestAnticheatTransport(Receiver, Token);

            player.Network.Server = _ => new ServerAnswer(200, new string('x', MaxResponseBytes)) { BytesPerFrame = Piece };
            AnticheatTransportResponse largest = await transport.SendAsync("GET", "/v1/sessions/ab", null, CancellationToken.None);
            Assert.Equal(MaxResponseBytes, largest.Body.Length);

            // One byte more, with an error status too, and an answer that has to be stopped on the way.
            foreach ((int status, int size) in new[] { (200, MaxResponseBytes + 1), (500, MaxResponseBytes + 1), (200, 8 * MaxResponseBytes) })
            {
                player.Network.Server = _ => new ServerAnswer(status, new string('x', size)) { BytesPerFrame = Piece };
                player.Network.BytesReceived = 0;

                IOException error = await Assert.ThrowsAsync<IOException>(
                    () => transport.SendAsync("GET", "/v1/sessions/ab", null, CancellationToken.None));

                Assert.Contains("larger than 1048576 bytes", error.Message, StringComparison.Ordinal);
                Assert.InRange(player.Network.BytesReceived, MaxResponseBytes + 1, MaxResponseBytes + Piece);
            }
        });

        [Theory]
        [InlineData(301)]
        [InlineData(302)]
        [InlineData(303)]
        [InlineData(307)]
        [InlineData(308)]
        public void Never_follows_a_redirect(int status) => Player.Run(async player =>
        {
            player.Network.Server = request => request.Uri.Host == Receiver.Host
                ? new ServerAnswer(status) { Location = "https://elsewhere.test/v1/sessions" }
                : new ServerAnswer(200, "{}");
            var transport = new UnityWebRequestAnticheatTransport(Receiver, Token);

            player.Network.IsBrowser = false;
            AnticheatTransportResponse response = await transport.SendAsync("POST", "/v1/sessions", "{}", CancellationToken.None);
            Assert.Equal(status, response.StatusCode);

            player.Network.IsBrowser = true;
            await Assert.ThrowsAsync<IOException>(() => transport.SendAsync("POST", "/v1/sessions", "{}", CancellationToken.None));

            Assert.Equal(new[] { "receiver.test", "receiver.test" }, player.Network.Requests.Select(r => r.Uri.Host));
        });

        [Theory]
        [InlineData("http://receiver.test")]
        [InlineData("ftp://receiver.test")]
        [InlineData("https://user:password@receiver.test")]
        [InlineData("https://receiver.test/?token=1")]
        [InlineData("https://receiver.test/#top")]
        [InlineData("/relative")]
        public void Refuses_endpoints_that_are_not_plain_https_URLs(string endpoint) => Player.Run(_ =>
        {
            Assert.Throws<ArgumentException>(
                () => new UnityWebRequestAnticheatTransport(new Uri(endpoint, UriKind.RelativeOrAbsolute), Token));
            return Task.CompletedTask;
        });

        [Fact]
        public void Uses_plain_http_only_when_allowed() => Player.Run(async player =>
        {
            player.Network.Server = _ => new ServerAnswer(200);
            var local = new Uri("http://127.0.0.1:8080");
            Assert.Throws<ArgumentException>(() => new UnityWebRequestAnticheatTransport(local, Token));

            var transport = new UnityWebRequestAnticheatTransport(local, Token, allowInsecureHttp: true);
            await transport.SendAsync("POST", "/v1/sessions", "{}", CancellationToken.None);

            Assert.Equal("http://127.0.0.1:8080/v1/sessions", Assert.Single(player.Network.Requests).Uri.AbsoluteUri);
        });

        [Fact]
        public void Checks_its_arguments() => Player.Run(async player =>
        {
            Assert.Throws<ArgumentNullException>(() => new UnityWebRequestAnticheatTransport(null!, Token));
            Assert.Throws<ArgumentNullException>(() => new UnityWebRequestAnticheatTransport(Receiver, null!));
            Assert.Throws<ArgumentException>(() => new UnityWebRequestAnticheatTransport(Receiver, Token.Substring(1)));
            Assert.Throws<ArgumentException>(() => new UnityWebRequestAnticheatTransport(Receiver, Token + "\r\nX-Injected: 1"));

            // Zero would mean "no timeout" to Unity.
            Assert.Throws<ArgumentOutOfRangeException>(() => new UnityWebRequestAnticheatTransport(Receiver, Token, 0));

            var transport = new UnityWebRequestAnticheatTransport(Receiver, Token);
            await Assert.ThrowsAsync<ArgumentNullException>(() => transport.SendAsync(null!, "/v1/sessions", null, CancellationToken.None));
            await Assert.ThrowsAsync<ArgumentException>(() => transport.SendAsync("GET", "https://elsewhere.test/", null, CancellationToken.None));
            Assert.Empty(player.Network.Requests);
        });

        [Fact]
        public async Task Has_to_be_created_on_the_main_thread() =>
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => Task.Run(() => new UnityWebRequestAnticheatTransport(Receiver, Token)));

        // The fake request throws when it is touched on any thread but the player's.
        [Fact]
        public void Sends_on_the_main_thread_when_called_from_another() => Player.Run(
            async player =>
            {
                player.Network.Server = _ => new ServerAnswer(200, "{}");
                var transport = new UnityWebRequestAnticheatTransport(Receiver, Token);

                AnticheatTransportResponse response = await Task.Run(() => transport.SendAsync("POST", "/v1/sessions", "{}", CancellationToken.None));
                Assert.Equal(200, response.StatusCode);

                player.Network.Server = _ => ServerAnswer.NoConnection;
                await Assert.ThrowsAsync<IOException>(
                    () => Task.Run(() => transport.SendAsync("POST", "/v1/sessions", "{}", CancellationToken.None)));
            },
            otherThreads: true);

        [Fact]
        public void Aborts_on_the_main_thread_when_cancelled_from_another() => Player.Run(
            async player =>
            {
                player.Network.Server = _ => ServerAnswer.Silence;
                var transport = new UnityWebRequestAnticheatTransport(Receiver, Token, timeoutSeconds: 300);
                using var cancellation = new CancellationTokenSource();

                Task<AnticheatTransportResponse> sending = transport.SendAsync("POST", "/v1/sessions", "{}", cancellation.Token);
                await Task.Run(cancellation.Cancel);

                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sending);
                Assert.Equal(1, player.Network.Aborted);
            },
            otherThreads: true);

        [Fact]
        public void Cancelling_from_another_thread_too_late_is_harmless() => Player.Run(
            async player =>
            {
                player.Network.Server = _ => new ServerAnswer(200);
                var transport = new UnityWebRequestAnticheatTransport(Receiver, Token);
                using var cancellation = new CancellationTokenSource();

                // As in Cancelling_too_late_does_not_lose_the_answer, but the abort only gets back to the main
                // thread one frame later, when the request is already disposed.
                Task<AnticheatTransportResponse> sending = transport.SendAsync("POST", "/v1/sessions", "{}", cancellation.Token);
                player.Post(
                    _ =>
                    {
                        var other = new Thread(cancellation.Cancel); // Task.Run(...).Wait() may run it on this one.
                        other.Start();
                        other.Join();
                    },
                    null);

                Assert.Equal(200, (await sending).StatusCode);
                Assert.True(cancellation.IsCancellationRequested);
                await player.WaitAsync(0.1);
            },
            otherThreads: true);
    }
}
