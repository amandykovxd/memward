// A working fake of the UnityWebRequest members that UnityWebRequestAnticheatTransport uses, for tests. It
// contains no Unity code. The public members have the signatures of the compile-check stubs (a test compares
// them). They behave as Unity's scripting reference says, not as the engine was seen to behave:
//  - everything runs on the main thread, and results arrive in later frames through AsyncOperation.completed;
//  - nothing can be changed after SendWebRequest;
//  - timeout and Abort end the request with an error;
//  - a redirect is followed up to redirectLimit times, with the same headers, and is an error at limit 0;
//  - the body goes to DownloadHandler.ReceiveData in pieces, and returning false aborts the request. A null
//    buffer comes first, because the example in Unity's manual expects null and empty ones.
// Not documented, but seen in logs on Unity's forum and in third-party copies of its browser code: in WebGL
// every request that fails has status 500 (see Network.IsBrowser).
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using MemWard.WebGLPlayer;

namespace UnityEngine.Networking
{
    public class UnityWebRequestAsyncOperation : AsyncOperation
    {
    }

    public class UnityWebRequest : IDisposable
    {
        private readonly Player _player = Player.Running;
        private readonly Dictionary<string, string> _headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly string _method;
        private Uri _uri;
        private UnityWebRequestAsyncOperation? _operation;
        private ServerAnswer? _answer;
        private UploadHandler? _uploadHandler;
        private DownloadHandler? _downloadHandler;
        private int _redirectLimit = 32;
        private int _timeout;
        private int _redirects;
        private int _received;
        private double _sentAt;
        private long _responseCode;
        private string? _error;
        private Result _result;
        private bool _aborted;
        private bool _disposed;

        public UnityWebRequest(Uri uri, string method)
        {
            if (!uri.IsAbsoluteUri)
            {
                throw new ArgumentException("URI must be absolute");
            }

            _uri = uri;
            _method = method;
            _player.Network.Live++;
        }

        public enum Result
        {
            InProgress = 0,
            Success = 1,
            ConnectionError = 2,
            ProtocolError = 3,
            DataProcessingError = 4,
        }

        public string? error => Usable()._error;

        public long responseCode => Usable()._responseCode;

        public Result result => Usable()._result;

        public int redirectLimit { get => Usable()._redirectLimit; set => Unsent()._redirectLimit = value; }

        public int timeout { get => Usable()._timeout; set => Unsent()._timeout = value; }

        public UploadHandler? uploadHandler { get => Usable()._uploadHandler; set => Unsent()._uploadHandler = value; }

        public DownloadHandler? downloadHandler { get => Usable()._downloadHandler; set => Unsent()._downloadHandler = value; }

        public void SetRequestHeader(string name, string value) => Unsent()._headers[name] = value;

        public UnityWebRequestAsyncOperation SendWebRequest()
        {
            Unsent();
            _sentAt = _player.Time;
            _operation = new UnityWebRequestAsyncOperation();
            _answer = Deliver();
            _player.Network.InFlight.Add(this);
            return _operation;
        }

        public void Abort()
        {
            Usable();
            if (_result == Result.InProgress)
            {
                _aborted = true;
                _player.Network.Aborted++;
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            Usable();
            _uploadHandler?.Dispose();
            _downloadHandler?.Dispose();
            _player.Network.InFlight.Remove(this);
            _player.Network.Live--;
            _disposed = true;
        }

        /// <summary>One frame of a request that was sent and is not finished.</summary>
        internal void Update()
        {
            double elapsed = _player.Time - _sentAt;
            if (_aborted)
            {
                Finish(Result.ConnectionError, "Request aborted");
            }
            else if (_timeout > 0 && elapsed >= _timeout)
            {
                Finish(Result.ConnectionError, "Request timeout");
            }
            else if (_answer == ServerAnswer.NoConnection)
            {
                Finish(Result.ConnectionError, "Cannot connect to destination host");
            }
            else if (_answer != ServerAnswer.Silence && elapsed >= _answer!.DelaySeconds)
            {
                if (_answer.Location != null)
                {
                    Redirect(_answer.Location);
                }
                else
                {
                    Receive(_answer);
                }
            }
        }

        private void Redirect(string location)
        {
            if (_redirects == _redirectLimit)
            {
                _responseCode = _answer!.Status;
                Finish(Result.ConnectionError, "Redirect limit exceeded");
                return;
            }

            _redirects++;
            _uri = new Uri(_uri, location);
            _answer = Deliver();
        }

        private void Receive(ServerAnswer answer)
        {
            if (_received == 0)
            {
                _downloadHandler?.Receive(null);
            }

            _responseCode = answer.Status;
            int length = Math.Min(answer.BytesPerFrame, answer.Body.Length - _received);
            if (length > 0)
            {
                var piece = new byte[length];
                Buffer.BlockCopy(answer.Body, _received, piece, 0, length);
                _received += length;
                _player.Network.BytesReceived += length;
                if (_downloadHandler != null && !_downloadHandler.Receive(piece))
                {
                    Finish(Result.DataProcessingError, "Data Processing Error");
                    return;
                }
            }

            if (_received == answer.Body.Length)
            {
                if (answer.BreaksOff)
                {
                    Finish(Result.ConnectionError, "Connection reset by peer");
                }
                else if (answer.Status >= 400)
                {
                    Finish(Result.ProtocolError, "HTTP/1.1 " + answer.Status.ToString(CultureInfo.InvariantCulture));
                }
                else
                {
                    Finish(Result.Success, null);
                }
            }
        }

        private ServerAnswer Deliver()
        {
            var request = new ServerRequest(_method, _uri, new Dictionary<string, string>(_headers, StringComparer.OrdinalIgnoreCase), _uploadHandler?.Data);
            _player.Network.Requests.Add(request);
            return _player.Network.Server(request);
        }

        private void Finish(Result result, string? error)
        {
            if (_player.Network.IsBrowser && (result == Result.ConnectionError || result == Result.DataProcessingError))
            {
                _responseCode = 500;
            }

            _result = result;
            _error = error;
            _player.Network.InFlight.Remove(this);
            _operation!.Complete();
        }

        private UnityWebRequest Usable()
        {
            if (Player.Running != _player)
            {
                throw new InvalidOperationException("The request belongs to another player.");
            }

            return _disposed ? throw new ObjectDisposedException(nameof(UnityWebRequest)) : this;
        }

        private UnityWebRequest Unsent() =>
            Usable()._operation is null ? this : throw new InvalidOperationException("UnityWebRequest has already been sent and cannot be altered");
    }

    public class DownloadHandler : IDisposable
    {
        private readonly Network _network = Player.Running.Network;
        private bool _disposed;

        internal DownloadHandler() => _network.Live++;

        public virtual void Dispose()
        {
            _network.Live -= _disposed ? 0 : 1;
            _disposed = true;
        }

        internal bool Receive(byte[]? data) => ReceiveData(data!, data?.Length ?? 0);

        protected virtual bool ReceiveData(byte[] data, int dataLength) => true;
    }

    public class DownloadHandlerScript : DownloadHandler
    {
        public DownloadHandlerScript()
        {
        }
    }

    public class UploadHandler : IDisposable
    {
        internal UploadHandler()
        {
        }

        internal virtual byte[]? Data => null;

        public virtual void Dispose()
        {
        }
    }

    public sealed class UploadHandlerRaw : UploadHandler
    {
        private readonly Network _network = Player.Running.Network;
        private readonly byte[] _data;
        private bool _disposed;

        public UploadHandlerRaw(byte[] data)
        {
            _data = (byte[])data.Clone();
            _network.Live++;
        }

        internal override byte[] Data => _data;

        public override void Dispose()
        {
            _network.Live -= _disposed ? 0 : 1;
            _disposed = true;
        }
    }
}
