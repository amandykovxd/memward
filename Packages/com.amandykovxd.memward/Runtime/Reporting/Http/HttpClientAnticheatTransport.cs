#nullable enable
using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MemWard.Reporting
{
    /// <summary>
    /// An <see cref="IAnticheatTransport"/> built on <see cref="HttpClient"/>, sending requests the way the
    /// anticheat shipper does: <c>Authorization: Bearer</c>, <c>Content-Type: application/json</c>, a 10
    /// second timeout, no redirects, HTTPS only unless plain HTTP is allowed explicitly.
    /// </summary>
    /// <remarks>
    /// It lives in its own assembly (MemWard.Reporting.Http) so that MemWard.Reporting does not depend on
    /// <c>System.Net.Http</c>. In Unity it is compiled only with the .NET Standard 2.1 API compatibility
    /// level. WebGL players cannot use <see cref="HttpClient"/>; implement <see cref="IAnticheatTransport"/>
    /// with <c>UnityWebRequest</c> there.
    /// </remarks>
    public sealed class HttpClientAnticheatTransport : IAnticheatTransport, IDisposable
    {
        /// <summary>The timeout of the <see cref="HttpClient"/> this transport creates, as in the anticheat shipper.</summary>
        public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        private readonly HttpClient _client;
        private readonly bool _ownsClient;
        private readonly AnticheatEndpoint _endpoint;
        private readonly AuthenticationHeaderValue _authorization;

        /// <summary>Creates a transport.</summary>
        /// <param name="endpoint">The receiver's base URL, for example <c>https://telemetry.example.com:8443</c>.</param>
        /// <param name="bearerToken">The receiver's endpoint token (at least 32 characters, as the receiver requires).</param>
        /// <param name="httpClient">
        /// The client to send with; it is not disposed with the transport. <c>null</c> creates one with a 10
        /// second timeout that does not follow redirects, which the transport owns. Turn redirects off in
        /// your own client too (<see cref="HttpClientHandler.AllowAutoRedirect"/>): they can carry the
        /// records, and in some Unity players also the bearer token, to another host.
        /// </param>
        /// <param name="allowInsecureHttp">Allows an <c>http://</c> endpoint, for local tests only: the token and records travel in clear text.</param>
        public HttpClientAnticheatTransport(
            Uri endpoint,
            string bearerToken,
            HttpClient? httpClient = null,
            bool allowInsecureHttp = false)
        {
            _endpoint = new AnticheatEndpoint(endpoint, bearerToken, allowInsecureHttp);
            _authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
            if (httpClient is null)
            {
                _client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
                {
                    Timeout = DefaultTimeout,
                    MaxResponseContentBufferSize = AnticheatEndpoint.MaxResponseBytes,
                };
                _ownsClient = true;
            }
            else
            {
                _client = httpClient;
            }
        }

        /// <inheritdoc />
        public async Task<AnticheatTransportResponse> SendAsync(
            string method,
            string path,
            string? jsonBody,
            CancellationToken cancellationToken)
        {
            Uri uri = _endpoint.RequestUri(method, path);
            using (var request = new HttpRequestMessage(new HttpMethod(method), uri))
            {
                request.Headers.Authorization = _authorization;
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                if (jsonBody != null)
                {
                    request.Content = new ByteArrayContent(Utf8.GetBytes(jsonBody));
                    request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
                }

                using (HttpResponseMessage response = await _client
                    .SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken)
                    .ConfigureAwait(false))
                {
                    // Older HttpClient implementations (Unity's Mono) may leave Content null for an empty body.
                    byte[] body = response.Content is null
                        ? Array.Empty<byte>()
                        : await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                    return new AnticheatTransportResponse((int)response.StatusCode, Utf8.GetString(body));
                }
            }
        }

        /// <summary>Disposes the <see cref="HttpClient"/> if the transport created it.</summary>
        public void Dispose()
        {
            if (_ownsClient)
            {
                _client.Dispose();
            }
        }
    }
}
