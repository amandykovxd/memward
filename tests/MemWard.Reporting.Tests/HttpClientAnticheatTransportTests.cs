using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace MemWard.Reporting.Tests
{
    public sealed class HttpClientAnticheatTransportTests
    {
        private const string Token = "0123456789abcdef0123456789abcdef-token";

        [Fact]
        public async Task Posts_UTF8_JSON_with_the_bearer_token()
        {
            using var handler = new RecordingHandler((_, _) => RespondAsync(HttpStatusCode.Created, "{\"session_id\":\"é\"}"));
            using var http = new HttpClient(handler);
            using var transport = new HttpClientAnticheatTransport(new Uri("https://receiver.test:8443"), Token, http);
            const string Body = "{\"collector_id\":\"é 😀\"}";

            AnticheatTransportResponse response = await transport.SendAsync("POST", "/v1/sessions", Body, CancellationToken.None);

            Assert.Equal(201, response.StatusCode);
            Assert.Equal("{\"session_id\":\"é\"}", response.Body);
            Captured request = Assert.Single(handler.Requests);
            Assert.Equal("POST", request.Method);
            Assert.Equal("https://receiver.test:8443/v1/sessions", request.Uri);
            Assert.Equal("Bearer " + Token, request.Authorization);
            Assert.Equal("application/json", request.Accept);
            Assert.Equal("application/json", request.ContentType);
            Assert.Equal(Encoding.UTF8.GetBytes(Body), request.Body);
            Assert.Equal(Encoding.UTF8.GetByteCount(Body), request.ContentLength);
        }

        [Fact]
        public async Task Gets_without_a_body()
        {
            using var handler = new RecordingHandler((_, _) => RespondAsync(HttpStatusCode.OK, "{}"));
            using var http = new HttpClient(handler);
            using var transport = new HttpClientAnticheatTransport(new Uri("https://receiver.test/"), Token, http);

            await transport.SendAsync("GET", "/v1/sessions/00", null, CancellationToken.None);

            Captured request = Assert.Single(handler.Requests);
            Assert.Equal("GET", request.Method);
            Assert.Equal("https://receiver.test/v1/sessions/00", request.Uri);
            Assert.Null(request.Body);
        }

        [Fact]
        public async Task Keeps_the_path_of_the_endpoint()
        {
            using var handler = new RecordingHandler((_, _) => RespondAsync(HttpStatusCode.OK, "{}"));
            using var http = new HttpClient(handler);
            using var transport = new HttpClientAnticheatTransport(new Uri("https://example.test/telemetry/"), Token, http);

            await transport.SendAsync("POST", "/v1/sessions", "{}", CancellationToken.None);

            Assert.Equal("https://example.test/telemetry/v1/sessions", Assert.Single(handler.Requests).Uri);
        }

        [Fact]
        public async Task Returns_error_answers_instead_of_throwing()
        {
            const string Error = "{\"error\":{\"code\":\"session_terminal\",\"message\":\"m\",\"details\":{\"state\":\"heartbeat_timeout\"}}}";
            using var handler = new RecordingHandler((_, _) => RespondAsync(HttpStatusCode.Conflict, Error));
            using var http = new HttpClient(handler);
            using var transport = new HttpClientAnticheatTransport(new Uri("https://receiver.test"), Token, http);

            AnticheatTransportResponse response = await transport.SendAsync("POST", "/v1/sessions/00/batches", "{}", CancellationToken.None);

            Assert.Equal(409, response.StatusCode);
            Assert.Equal(Error, response.Body);
        }

        [Fact]
        public async Task Network_failures_propagate()
        {
            using var handler = new RecordingHandler((_, _) => throw new HttpRequestException("connection refused"));
            using var http = new HttpClient(handler);
            using var transport = new HttpClientAnticheatTransport(new Uri("https://receiver.test"), Token, http);

            await Assert.ThrowsAsync<HttpRequestException>(() => transport.SendAsync("POST", "/v1/sessions", "{}", CancellationToken.None));
        }

        [Theory]
        [InlineData(301)]
        [InlineData(302)]
        [InlineData(303)]
        [InlineData(307)]
        [InlineData(308)]
        public async Task Does_not_follow_redirects(int status)
        {
            using var elsewhere = new LoopbackServer("200 OK", string.Empty);
            using var receiver = new LoopbackServer(
                status.ToString(CultureInfo.InvariantCulture) + " Redirect",
                "Location: " + elsewhere.Url + "\r\n");
            using var transport = new HttpClientAnticheatTransport(new Uri(receiver.Url), Token, allowInsecureHttp: true);

            AnticheatTransportResponse response = await transport.SendAsync("POST", "/v1/sessions", "{}", CancellationToken.None);

            Assert.Equal(status, response.StatusCode);
            Assert.Contains("Authorization: Bearer " + Token, Assert.Single(receiver.Requests), StringComparison.Ordinal);
            Assert.Empty(elsewhere.Requests);
        }

        [Theory]
        [InlineData("http://receiver.test")]
        [InlineData("ftp://receiver.test")]
        [InlineData("https://user:secret@receiver.test")]
        [InlineData("https://receiver.test/?token=1")]
        [InlineData("https://receiver.test/#fragment")]
        public void Rejects_insecure_or_unusable_endpoints(string endpoint)
        {
            Assert.Throws<ArgumentException>(() => new HttpClientAnticheatTransport(new Uri(endpoint), Token));
        }

        [Fact]
        public void Accepts_plain_HTTP_only_when_allowed()
        {
            using var transport = new HttpClientAnticheatTransport(new Uri("http://127.0.0.1:8080"), Token, allowInsecureHttp: true);
            Assert.Throws<ArgumentException>(() => new HttpClientAnticheatTransport(new Uri("/v1", UriKind.Relative), Token, allowInsecureHttp: true));
            Assert.Throws<ArgumentException>(() => new HttpClientAnticheatTransport(new Uri("ftp://receiver.test"), Token, allowInsecureHttp: true));
        }

        [Theory]
        [InlineData("too-short")]
        [InlineData("0123456789abcdef0123456789abcdef with space")]
        [InlineData("0123456789abcdef0123456789abcdef\r\nX-Injected: 1")]
        public void Rejects_unusable_tokens(string token)
        {
            Assert.Throws<ArgumentException>(() => new HttpClientAnticheatTransport(new Uri("https://receiver.test"), token));
        }

        [Fact]
        public void Checks_its_arguments()
        {
            Assert.Throws<ArgumentNullException>(() => new HttpClientAnticheatTransport(null!, Token));
            Assert.Throws<ArgumentNullException>(() => new HttpClientAnticheatTransport(new Uri("https://receiver.test"), null!));
        }

        [Fact]
        public async Task Rejects_relative_request_paths()
        {
            using var transport = new HttpClientAnticheatTransport(new Uri("https://receiver.test"), Token);

            await Assert.ThrowsAsync<ArgumentException>(() => transport.SendAsync("POST", "v1/sessions", "{}", CancellationToken.None));
            await Assert.ThrowsAsync<ArgumentNullException>(() => transport.SendAsync(null!, "/v1/sessions", "{}", CancellationToken.None));
        }

        [Fact]
        public async Task Leaves_a_supplied_HttpClient_open()
        {
            using var handler = new RecordingHandler((_, _) => RespondAsync(HttpStatusCode.OK, "{}"));
            using var http = new HttpClient(handler);
            var transport = new HttpClientAnticheatTransport(new Uri("https://receiver.test"), Token, http);

            transport.Dispose();

            using HttpResponseMessage response = await http.GetAsync(new Uri("https://receiver.test/healthz"));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        [Fact]
        public async Task Carries_the_receiver_client_end_to_end()
        {
            var receiver = new FakeReceiver();
            using var handler = new RecordingHandler(async (request, cancellationToken) =>
            {
                string? body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
                AnticheatTransportResponse answer =
                    await receiver.SendAsync(request.Method.Method, request.RequestUri!.AbsolutePath, body, cancellationToken);
                return Respond((HttpStatusCode)answer.StatusCode, answer.Body);
            });
            using var http = new HttpClient(handler);
            using var transport = new HttpClientAnticheatTransport(new Uri("https://receiver.test"), Token, http);
            var client = new AnticheatReceiverClient(transport, new AnticheatReceiverOptions { CollectorId = "game-eu-1" });

            await client.SendAsync(new[] { Records.Numbered(1), new Detection(DetectionKind.SpeedHack, "s", "é \u2028 😀", Records.Start) });
            long? serverTime = await client.HeartbeatAsync();

            Assert.Equal(FakeReceiver.ServerTimeMs, serverTime);
            Assert.Equal(new[] { "detection 1", "é \u2028 😀" }, receiver.DeliveredMessages());
            Assert.All(handler.Requests, r => Assert.Equal("Bearer " + Token, r.Authorization));
        }

        private static HttpResponseMessage Respond(HttpStatusCode status, string body) =>
            new HttpResponseMessage(status) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(body)) };

        private static Task<HttpResponseMessage> RespondAsync(HttpStatusCode status, string body) => Task.FromResult(Respond(status, body));

        private sealed record Captured(
            string Method,
            string Uri,
            string? Authorization,
            string? Accept,
            string? ContentType,
            long? ContentLength,
            byte[]? Body);

        private sealed class RecordingHandler : HttpMessageHandler
        {
            private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _respond;

            internal RecordingHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) => _respond = respond;

            internal List<Captured> Requests { get; } = new List<Captured>();

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                byte[]? body = request.Content is null ? null : await request.Content.ReadAsByteArrayAsync(cancellationToken);
                Requests.Add(new Captured(
                    request.Method.Method,
                    request.RequestUri!.AbsoluteUri,
                    request.Headers.Authorization?.ToString(),
                    string.Join(",", request.Headers.Accept.Select(a => a.ToString())),
                    request.Content?.Headers.ContentType?.ToString(),
                    request.Content?.Headers.ContentLength,
                    body));
                return await _respond(request, cancellationToken);
            }
        }

        /// <summary>Gives every request on a loopback port the same answer, without a body, and keeps the request heads.</summary>
        private sealed class LoopbackServer : IDisposable
        {
            private readonly TcpListener _listener = new TcpListener(IPAddress.Loopback, 0);
            private readonly byte[] _answer;

            internal LoopbackServer(string status, string headers)
            {
                _answer = Encoding.ASCII.GetBytes("HTTP/1.1 " + status + "\r\n" + headers + "Content-Length: 0\r\nConnection: close\r\n\r\n");
                _listener.Start();
                _ = ServeAsync();
            }

            internal string Url => "http://" + _listener.LocalEndpoint;

            internal ConcurrentQueue<string> Requests { get; } = new ConcurrentQueue<string>();

            public void Dispose() => _listener.Stop();

            private async Task ServeAsync()
            {
                while (true)
                {
                    using TcpClient connection = await _listener.AcceptTcpClientAsync();
                    using var reader = new StreamReader(connection.GetStream(), Encoding.ASCII);
                    var head = new StringBuilder();
                    int bodyLength = 0;
                    while (await reader.ReadLineAsync() is { Length: > 0 } line)
                    {
                        head.Append(line).Append('\n');
                        if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                        {
                            bodyLength = int.Parse(line.AsSpan("Content-Length:".Length), NumberStyles.AllowLeadingWhite, CultureInfo.InvariantCulture);
                        }
                    }

                    await reader.ReadBlockAsync(new char[bodyLength]);
                    Requests.Enqueue(head.ToString());
                    await connection.GetStream().WriteAsync(_answer);
                }
            }
        }
    }
}
