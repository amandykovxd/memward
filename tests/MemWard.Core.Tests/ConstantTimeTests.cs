using System;
using Xunit;

namespace MemWard.Tests
{
    public sealed class ConstantTimeTests
    {
        [Fact]
        public void Constant_time_compare_is_correct()
        {
            var a = new byte[] { 1, 2, 3, 4 };
            Assert.True(ConstantTime.BytesEqual(a, new byte[] { 1, 2, 3, 4 }));
            Assert.False(ConstantTime.BytesEqual(a, new byte[] { 1, 2, 3, 5 }));
            Assert.False(ConstantTime.BytesEqual(a, new byte[] { 1, 2, 3 }));
            Assert.True(ConstantTime.BytesEqual(a, 1, new byte[] { 9, 2, 3 }, 1, 2));
            Assert.Throws<ArgumentOutOfRangeException>(() => ConstantTime.BytesEqual(a, 3, a, 0, 2));
            Assert.Throws<ArgumentNullException>(() => ConstantTime.BytesEqual(null!, a));
        }
    }
}
