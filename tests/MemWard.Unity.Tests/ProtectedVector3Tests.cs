using System;
using FsCheck.Xunit;
using MemWard.Testing;
using Xunit;
using Vector3 = UnityEngine.Vector3;

namespace MemWard.Unity.Tests
{
    [CollectionDefinition(Name, DisableParallelization = true)]
    public sealed class DefaultHubGroup
    {
        public const string Name = "Default detection hub";
    }

    [Collection(DefaultHubGroup.Name)]
    public sealed class ProtectedVector3Tests : IDisposable
    {
        private readonly RecordingSink _sink = new RecordingSink();
        private readonly IDisposable _subscription;

        public ProtectedVector3Tests() => _subscription = DetectionHub.Default.Subscribe(_sink);

        public void Dispose() => _subscription.Dispose();

        [Property(MaxTest = 1000)]
        public bool Round_trips_bit_exact(float x, float y, float z)
        {
            Vector3 v = new ProtectedVector3(new Vector3(x, y, z)).Value;
            return BitConverter.SingleToInt32Bits(v.x) == BitConverter.SingleToInt32Bits(x)
                && BitConverter.SingleToInt32Bits(v.y) == BitConverter.SingleToInt32Bits(y)
                && BitConverter.SingleToInt32Bits(v.z) == BitConverter.SingleToInt32Bits(z);
        }

        [Property(MaxTest = 300)]
        public bool Editing_any_single_component_is_always_detected(float x, float y, float z, int xorMask)
        {
            if (xorMask == 0)
            {
                return true;
            }

            foreach (string field in new[] { "_x", "_y", "_z", "_check" })
            {
                ProtectedVector3 p = new Vector3(x, y, z);
                int current = (int)TamperSimulator.GetField(p, field)!;
                TamperSimulator.SetField(ref p, field, current ^ xorMask);
                if (p.IsIntact)
                {
                    return false;
                }
            }

            return true;
        }

        [Fact]
        public void Components_do_not_appear_in_plain_form()
        {
            var v = new Vector3(123.5f, -7.25f, 1e6f);
            ProtectedVector3 p = v;
            foreach (string field in new[] { "_x", "_y", "_z", "_check" })
            {
                int stored = (int)TamperSimulator.GetField(p, field)!;
                Assert.NotEqual(BitConverter.SingleToInt32Bits(v.x), stored);
                Assert.NotEqual(BitConverter.SingleToInt32Bits(v.y), stored);
                Assert.NotEqual(BitConverter.SingleToInt32Bits(v.z), stored);
            }
        }

        [Fact]
        public void Default_is_an_intact_zero_vector()
        {
            Assert.True(default(ProtectedVector3).IsIntact);
            Assert.Equal(new Vector3(0, 0, 0), default(ProtectedVector3).Value);
            Assert.Equal(0, _sink.Count);
        }

        [Fact]
        public void Reading_a_tampered_vector_reports_once_per_read()
        {
            ProtectedVector3 p = new Vector3(1, 2, 3);
            TamperSimulator.SetField(ref p, "_y", (int)TamperSimulator.GetField(p, "_y")! ^ 0x100);
            Assert.False(p.TryGetValue(out _));
            Assert.Equal(0, _sink.Count);
            _ = p.Value;
            Detection d = Assert.Single(_sink.Detections);
            Assert.Equal(DetectionKind.ValueTamper, d.Kind);
            Assert.Equal("ProtectedVector3", d.Source);
        }

        [Fact]
        public void Equality_ignores_the_key()
        {
            ProtectedVector3 a = new Vector3(1, 2, 3);
            ProtectedVector3 b = new Vector3(1, 2, 3);
            Assert.NotEqual(TamperSimulator.GetField(a, "_key"), TamperSimulator.GetField(b, "_key"));
            Assert.True(a == b);
            Assert.Equal(a.GetHashCode(), b.GetHashCode());
            Assert.True(a != new ProtectedVector3(new Vector3(1, 2, 4)));
        }

        [Fact]
        public void Encode_and_decode_used_by_the_inspector_agree()
        {
            var v = new Vector3(9, 8, 7);
            ProtectedVector3.Encode(v, out int key, out int x, out int y, out int z, out int check);
            Assert.True(ProtectedVector3.TryDecode(key, x, y, z, check, out Vector3 back));
            Assert.Equal(v, back);
        }
    }
}
