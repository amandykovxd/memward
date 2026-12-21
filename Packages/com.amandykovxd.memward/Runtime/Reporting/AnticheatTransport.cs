#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;

namespace MemWard.Reporting
{
    /// <summary>
    /// Carries the requests of the anticheat receiver protocol (version 1) to a receiver.
    /// <see cref="AnticheatReceiverClient"/> decides what to send; a transport only moves bytes and adds
    /// the endpoint bearer token, TLS settings and timeouts.
    /// </summary>
    /// <remarks>
    /// The optional MemWard.Reporting.Http assembly provides one built on <c>HttpClient</c>. Where
    /// <c>HttpClient</c> cannot reach the network (WebGL players), implement this interface with
    /// <c>UnityWebRequest</c>. <see cref="AnticheatReceiverClient"/> does not switch threads, so a
    /// transport called from Unity's main thread runs its continuations there.
    /// </remarks>
    public interface IAnticheatTransport
    {
        /// <summary>Sends one request to the receiver and returns its answer.</summary>
        /// <param name="method"><c>POST</c> or <c>GET</c>.</param>
        /// <param name="path">An absolute path such as <c>/v1/sessions</c>, to append to the receiver's base URL.</param>
        /// <param name="jsonBody">
        /// For <c>POST</c>, the body: send it as UTF-8 with <c>Content-Type: application/json</c> and a
        /// <c>Content-Length</c> header. <c>null</c> for <c>GET</c>.
        /// </param>
        /// <param name="cancellationToken">Cancels the request.</param>
        /// <returns>
        /// The status code and body of the receiver's response, whatever the status. Throw only when no
        /// response arrived (connection failure, timeout, cancellation): the client then treats the request
        /// as possibly delivered and repeats it byte for byte.
        /// </returns>
        Task<AnticheatTransportResponse> SendAsync(
            string method,
            string path,
            string? jsonBody,
            CancellationToken cancellationToken);
    }

    /// <summary>An HTTP response from the receiver, as returned by an <see cref="IAnticheatTransport"/>.</summary>
    public sealed class AnticheatTransportResponse
    {
        /// <summary>Creates a response.</summary>
        /// <param name="statusCode">The HTTP status code.</param>
        /// <param name="body">The response body, decoded as UTF-8; <c>null</c> is treated as empty.</param>
        public AnticheatTransportResponse(int statusCode, string? body)
        {
            StatusCode = statusCode;
            Body = body ?? string.Empty;
        }

        /// <summary>The HTTP status code.</summary>
        public int StatusCode { get; }

        /// <summary>The response body.</summary>
        public string Body { get; }
    }

    /// <summary>The receiver rejected a request, or answered in a way the protocol does not allow.</summary>
    public sealed class AnticheatReceiverException : Exception
    {
        /// <summary>Creates an exception with a generic message.</summary>
        public AnticheatReceiverException()
            : this("The anticheat receiver request failed.")
        {
        }

        /// <summary>Creates an exception with a message.</summary>
        public AnticheatReceiverException(string message)
            : this(message, null)
        {
        }

        /// <summary>Creates an exception with a message and a cause.</summary>
        public AnticheatReceiverException(string message, Exception? innerException)
            : this(0, "request_failed", message, false, innerException)
        {
        }

        /// <summary>Creates an exception describing a receiver error.</summary>
        /// <param name="statusCode">The HTTP status code, or 0 when the problem was found by the client.</param>
        /// <param name="code">The receiver's error code (for example <c>event_chain_invalid</c>), or the client's own.</param>
        /// <param name="message">A description.</param>
        /// <param name="isTransient">Whether repeating the request later can succeed.</param>
        /// <param name="innerException">The cause, if any.</param>
        public AnticheatReceiverException(int statusCode, string code, string message, bool isTransient, Exception? innerException = null)
            : base(message, innerException)
        {
            StatusCode = statusCode;
            Code = code ?? throw new ArgumentNullException(nameof(code));
            IsTransient = isTransient;
        }

        /// <summary>The HTTP status code, or 0 when the problem was found by the client.</summary>
        public int StatusCode { get; }

        /// <summary>
        /// The receiver's error code, such as <c>authentication_required</c> or <c>session_terminal</c>.
        /// Problems found by the client use <c>response_invalid</c> (the receiver broke the protocol) and
        /// <c>client_stopped</c> (an earlier permanent error stopped the client).
        /// </summary>
        public string Code { get; }

        /// <summary>
        /// True for answers that do not reject the request itself (HTTP 5xx, 408, 429): the client keeps
        /// the request and repeats it, unchanged, on the next call.
        /// </summary>
        public bool IsTransient { get; }
    }
}
