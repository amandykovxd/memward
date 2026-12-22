// Hand-written compile-time stubs of the UnityWebRequest members that MemWard's WebGL-capable transport
// uses (the com.unity.modules.unitywebrequest module), with the signatures of Unity 2021.3. They contain no
// Unity code and every member throws if called. Tests run the transport against a working fake with the same
// signatures instead: tests/MemWard.WebGLPlayer/UnityEngine/UnityWebRequest.cs.
using System;

namespace UnityEngine.Networking
{
    public class UnityWebRequestAsyncOperation : AsyncOperation
    {
    }

    public class UnityWebRequest : IDisposable
    {
        public enum Result
        {
            InProgress = 0,
            Success = 1,
            ConnectionError = 2,
            ProtocolError = 3,
            DataProcessingError = 4,
        }

        public UnityWebRequest(Uri uri, string method) => throw Stub.Fail();

        public string error => throw Stub.Fail();

        public long responseCode => throw Stub.Fail();

        public Result result => throw Stub.Fail();

        public int redirectLimit { get => throw Stub.Fail(); set => throw Stub.Fail(); }

        public int timeout { get => throw Stub.Fail(); set => throw Stub.Fail(); }

        public UploadHandler uploadHandler { get => throw Stub.Fail(); set => throw Stub.Fail(); }

        public DownloadHandler downloadHandler { get => throw Stub.Fail(); set => throw Stub.Fail(); }

        public void SetRequestHeader(string name, string value) => throw Stub.Fail();

        public UnityWebRequestAsyncOperation SendWebRequest() => throw Stub.Fail();

        public void Abort() => throw Stub.Fail();

        public void Dispose() => throw Stub.Fail();
    }

    public class DownloadHandler : IDisposable
    {
        internal DownloadHandler()
        {
        }

        public virtual void Dispose() => throw Stub.Fail();

        protected virtual bool ReceiveData(byte[] data, int dataLength) => throw Stub.Fail();
    }

    public class DownloadHandlerScript : DownloadHandler
    {
        public DownloadHandlerScript() => throw Stub.Fail();
    }

    public class UploadHandler : IDisposable
    {
        internal UploadHandler()
        {
        }

        public virtual void Dispose() => throw Stub.Fail();
    }

    public sealed class UploadHandlerRaw : UploadHandler
    {
        public UploadHandlerRaw(byte[] data) => throw Stub.Fail();

        public override void Dispose() => throw Stub.Fail();
    }
}
