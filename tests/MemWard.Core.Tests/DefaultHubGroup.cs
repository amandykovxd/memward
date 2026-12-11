using System;
using MemWard.Testing;
using Xunit;

namespace MemWard.Tests
{
    /// <summary>
    /// Protected value types report to the process-wide <see cref="DetectionHub.Default"/>. Every test
    /// that reads a tampered protected value belongs to this collection so those tests never run in
    /// parallel with each other; all other tests use their own hub instances.
    /// </summary>
    [CollectionDefinition(Name, DisableParallelization = true)]
    public sealed class DefaultHubGroup
    {
        public const string Name = "Default detection hub";
    }

    /// <summary>Subscribes a <see cref="RecordingSink"/> to the default hub for the lifetime of a test.</summary>
    public sealed class DefaultHubRecorder : IDisposable
    {
        private readonly IDisposable _subscription;

        public DefaultHubRecorder()
        {
            _subscription = DetectionHub.Default.Subscribe(Sink);
        }

        public RecordingSink Sink { get; } = new RecordingSink();

        public void Dispose() => _subscription.Dispose();
    }
}
