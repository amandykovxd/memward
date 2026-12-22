#nullable enable
using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine.Networking;

namespace MemWard.WebGLPlayer
{
    /// <summary>The network a <see cref="Player"/> sees, and the servers on it.</summary>
    internal sealed class Network
    {
        /// <summary>Decides what happens to each request, whichever host it is for.</summary>
        internal Func<ServerRequest, ServerAnswer> Server { get; set; } = _ => ServerAnswer.NoConnection;

        /// <summary>Every request a server got, in order, including those sent on by a redirect.</summary>
        internal List<ServerRequest> Requests { get; } = new List<ServerRequest>();

        /// <summary>
        /// Whether requests fail as in a WebGL player: with status 500, whatever happened. Otherwise they
        /// have the status that arrived, if any, which also shows a redirect that was not followed.
        /// </summary>
        internal bool IsBrowser { get; set; } = true;

        /// <summary>Requests aborted while in progress.</summary>
        internal int Aborted { get; set; }

        /// <summary>Body bytes handed to download handlers.</summary>
        internal long BytesReceived { get; set; }

        /// <summary>Requests and handlers that were created and not yet disposed.</summary>
        internal int Live { get; set; }

        internal List<UnityWebRequest> InFlight { get; } = new List<UnityWebRequest>();

        internal void Update()
        {
            foreach (UnityWebRequest request in InFlight.ToArray())
            {
                request.Update();
            }
        }
    }

    /// <summary>One request, as the server sees it.</summary>
    internal sealed class ServerRequest
    {
        internal ServerRequest(string method, Uri uri, IReadOnlyDictionary<string, string> headers, byte[]? body)
        {
            Method = method;
            Uri = uri;
            Headers = headers;
            Body = body;
        }

        internal string Method { get; }

        internal Uri Uri { get; }

        internal IReadOnlyDictionary<string, string> Headers { get; }

        internal byte[]? Body { get; }

        internal string? Text => Body is null ? null : Encoding.UTF8.GetString(Body);
    }

    /// <summary>What a server does with a request.</summary>
    internal sealed class ServerAnswer
    {
        /// <summary>No connection, or one that broke before the answer.</summary>
        internal static readonly ServerAnswer NoConnection = new ServerAnswer(0);

        /// <summary>The request arrived and is never answered.</summary>
        internal static readonly ServerAnswer Silence = new ServerAnswer(0);

        internal ServerAnswer(int status, string body = "")
            : this(status, Encoding.UTF8.GetBytes(body))
        {
        }

        internal ServerAnswer(int status, byte[] body)
        {
            Status = status;
            Body = body;
        }

        internal int Status { get; }

        internal byte[] Body { get; }

        /// <summary>Where a redirect leads.</summary>
        internal string? Location { get; set; }

        internal double DelaySeconds { get; set; }

        internal int BytesPerFrame { get; set; } = int.MaxValue;

        /// <summary>Whether the connection breaks after <see cref="Body"/>, before the end of the response.</summary>
        internal bool BreaksOff { get; set; }
    }
}
