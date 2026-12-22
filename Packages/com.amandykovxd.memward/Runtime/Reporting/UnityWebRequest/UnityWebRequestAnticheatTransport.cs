#nullable enable
using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine.Networking;

namespace MemWard.Reporting
{
    /// <summary>
    /// Sends anticheat receiver requests with <see cref="UnityWebRequest"/>, for WebGL players, where
    /// <c>HttpClient</c> does not work: endpoint bearer token, 10 second timeout, no redirects, HTTPS only
    /// unless plain HTTP is allowed explicitly.
    /// </summary>
    /// <remarks>
    /// <para>
    /// In a WebGL build the browser sends the requests, so a receiver on another origin than the game's page
    /// has to allow them with CORS headers, and every player can read the token. The README covers both.
    /// </para>
    /// <para>
    /// Requests run on Unity's main thread, whichever thread <see cref="SendAsync"/> is called from, and
    /// finish in later frames. Blocking the main thread on one (<c>Wait()</c>, <c>Result</c>) never returns.
    /// </para>
    /// </remarks>
    public sealed class UnityWebRequestAnticheatTransport : IAnticheatTransport
    {
        /// <summary>The timeout unless another one is given, as in the anticheat shipper.</summary>
        public const int DefaultTimeoutSeconds = 10;

        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        private readonly AnticheatEndpoint _endpoint;
        private readonly string _authorization;
        private readonly int _timeoutSeconds;
        private readonly SynchronizationContext _mainThread;
        private readonly int _mainThreadId;

        /// <summary>Creates a transport. Call this on Unity's main thread, for example from <c>Awake</c>.</summary>
        /// <param name="endpoint">The receiver's base URL, for example <c>https://telemetry.example.com:8443</c>.</param>
        /// <param name="bearerToken">The receiver's endpoint token (at least 32 characters, as the receiver requires).</param>
        /// <param name="timeoutSeconds">How long one request may take, answer included. At least 1.</param>
        /// <param name="allowInsecureHttp">
        /// Allows an <c>http://</c> endpoint, for local tests only: the token and records travel in clear text.
        /// Newer Unity versions also have a player setting that has to allow it.
        /// </param>
        /// <exception cref="InvalidOperationException">This is not Unity's main thread.</exception>
        public UnityWebRequestAnticheatTransport(
            Uri endpoint,
            string bearerToken,
            int timeoutSeconds = DefaultTimeoutSeconds,
            bool allowInsecureHttp = false)
        {
            _endpoint = new AnticheatEndpoint(endpoint, bearerToken, allowInsecureHttp);
            if (timeoutSeconds < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(timeoutSeconds), "The timeout must be at least one second.");
            }

            _authorization = "Bearer " + bearerToken;
            _timeoutSeconds = timeoutSeconds;
            _mainThread = SynchronizationContext.Current
                ?? throw new InvalidOperationException("Create the transport on Unity's main thread.");
            _mainThreadId = Environment.CurrentManagedThreadId;
        }

        /// <inheritdoc />
        public async Task<AnticheatTransportResponse> SendAsync(
            string method,
            string path,
            string? jsonBody,
            CancellationToken cancellationToken)
        {
            Uri uri = _endpoint.RequestUri(method, path);
            if (Environment.CurrentManagedThreadId == _mainThreadId)
            {
                return await ExchangeAsync(method, uri, jsonBody, cancellationToken);
            }

            // Never the case in a WebGL player, which has no other thread (and no pool to continue on).
            var started = new TaskCompletionSource<Task<AnticheatTransportResponse>>(TaskCreationOptions.RunContinuationsAsynchronously);
            _mainThread.Post(_ => started.SetResult(ExchangeAsync(method, uri, jsonBody, cancellationToken)), null);
            Task<AnticheatTransportResponse> exchange = await started.Task.ConfigureAwait(false);
            return await exchange.ConfigureAwait(false);
        }

        private async Task<AnticheatTransportResponse> ExchangeAsync(
            string method,
            Uri uri,
            string? jsonBody,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using (var request = new UnityWebRequest(uri, method))
            {
                var body = new BoundedBody();
                request.downloadHandler = body;
                request.redirectLimit = 0; // A redirect would take the token along to wherever it points.
                request.timeout = _timeoutSeconds;
                request.SetRequestHeader("Authorization", _authorization);
                request.SetRequestHeader("Accept", "application/json");
                if (jsonBody != null)
                {
                    request.uploadHandler = new UploadHandlerRaw(Utf8.GetBytes(jsonBody));
                    request.SetRequestHeader("Content-Type", "application/json");
                }

                var finished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                request.SendWebRequest().completed += _ => finished.TrySetResult(true);
                using (cancellationToken.Register(() => Cancel(request, finished, cancellationToken)))
                {
                    await finished.Task;
                }

                return Answer(request, body);
            }
        }

        private void Cancel(UnityWebRequest request, TaskCompletionSource<bool> finished, CancellationToken cancellationToken)
        {
            if (Environment.CurrentManagedThreadId != _mainThreadId)
            {
                _mainThread.Post(_ => Cancel(request, finished, cancellationToken), null);
            }
            else if (finished.TrySetCanceled(cancellationToken))
            {
                request.Abort();
            }
        }

        /// <summary>The receiver's answer, or an <see cref="IOException"/> when there is no complete one.</summary>
        private static AnticheatTransportResponse Answer(UnityWebRequest request, BoundedBody body)
        {
            if (body.IsTooLarge)
            {
                throw new IOException(
                    "The receiver's answer is larger than "
                    + AnticheatEndpoint.MaxResponseBytes.ToString(CultureInfo.InvariantCulture) + " bytes.");
            }

            // The status alone proves nothing: failed requests seem to have status 500 in WebGL players. Unity
            // reports a refused redirect as a connection error, too, but if its status can be seen (not in a
            // browser), it is the receiver's answer.
            long status = request.responseCode;
            bool answered = request.result == UnityWebRequest.Result.Success
                || request.result == UnityWebRequest.Result.ProtocolError
                || (status >= 300 && status <= 399);
            if (status <= 0 || !answered)
            {
                throw new IOException("No complete answer from the receiver: " + request.error);
            }

            return new AnticheatTransportResponse((int)status, body.Text);
        }

        /// <summary>Collects the answer's body, and aborts the request when it gets too large.</summary>
        private sealed class BoundedBody : DownloadHandlerScript
        {
            private readonly MemoryStream _bytes = new MemoryStream();

            internal bool IsTooLarge { get; private set; }

            internal string Text => Utf8.GetString(_bytes.GetBuffer(), 0, (int)_bytes.Length);

            protected override bool ReceiveData(byte[] data, int dataLength)
            {
                IsTooLarge |= _bytes.Length + dataLength > AnticheatEndpoint.MaxResponseBytes;
                if (!IsTooLarge && dataLength > 0) // Unity's manual allows for null and empty buffers.
                {
                    _bytes.Write(data, 0, dataLength);
                }

                return !IsTooLarge;
            }
        }
    }
}
