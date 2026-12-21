using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Xunit;

namespace MemWard.Reporting.Tests
{
    public sealed class AnticheatJsonlWriterTests
    {
        private static string[] Lines(byte[] bytes)
        {
            string text = new UTF8Encoding(false, true).GetString(bytes);
            Assert.EndsWith("\n", text, StringComparison.Ordinal);
            return text.Substring(0, text.Length - 1).Split('\n');
        }

        [Fact]
        public void Writes_LF_terminated_UTF8_lines_without_a_byte_order_mark()
        {
            using var stream = new MemoryStream();
            using (var writer = new AnticheatJsonlWriter(stream, Records.FixedLog(), leaveOpen: true))
            {
                writer.OnDetection(AnticheatEventLogTests.GoldenValueTamperDetection());
                writer.OnDetection(AnticheatEventLogTests.GoldenSpeedHackDetection());
                Assert.Equal(3, writer.LastSequence);
                Assert.Equal(Records.FixedSeedHex, writer.ChainSeed);
            }

            byte[] bytes = stream.ToArray();
            Assert.Equal((byte)'{', bytes[0]);
            Assert.DoesNotContain((byte)'\r', bytes);
            Assert.Equal(
                new[] { AnticheatEventLogTests.GoldenOpening, AnticheatEventLogTests.GoldenValueTamper, AnticheatEventLogTests.GoldenSpeedHack },
                Lines(bytes));
        }

        [Fact]
        public async Task WriteAsync_works_as_the_delegate_of_a_BufferedDetectionReporter()
        {
            using var stream = new MemoryStream();
            using var writer = new AnticheatJsonlWriter(stream, new AnticheatEventOptions(), leaveOpen: true);
            var reporter = new BufferedDetectionReporter(writer.WriteAsync, capacity: 64, maxBatchSize: 4);
            for (int i = 0; i < 10; i++)
            {
                reporter.OnDetection(Records.Numbered(i));
            }

            Assert.Equal(10, await reporter.FlushAsync());

            string[] lines = Lines(stream.ToArray());
            Assert.Equal(11, lines.Length);
            Records.VerifyChain(lines);
            Assert.Equal(writer.ChainHead, Records.Parse(lines[^1]).GetProperty("chain").GetString());
        }

        [Fact]
        public async Task A_batch_with_a_failing_severity_mapping_writes_nothing()
        {
            using var stream = new MemoryStream();
            var options = new AnticheatEventOptions
            {
                Severity = d => d.Source == "bad" ? throw new InvalidOperationException("mapping failed") : AnticheatSeverity.Low,
            };
            using var writer = new AnticheatJsonlWriter(stream, options, leaveOpen: true);
            var batch = new[] { Records.Numbered(1), new Detection(DetectionKind.Custom, "bad", "m", Records.Start) };

            await Assert.ThrowsAsync<InvalidOperationException>(() => writer.WriteAsync(batch));
            writer.OnDetection(Records.Numbered(2));

            string[] lines = Lines(stream.ToArray());
            Assert.Equal(2, lines.Length);
            Records.VerifyChain(lines);
        }

        [Fact]
        public void Open_appends_a_new_segment_to_an_existing_file()
        {
            string path = Path.Combine(Path.GetTempPath(), "memward-" + Guid.NewGuid().ToString("N") + ".jsonl");
            try
            {
                string firstSeed;
                using (AnticheatJsonlWriter first = AnticheatJsonlWriter.Open(path))
                {
                    first.OnDetection(Records.Numbered(1));
                    firstSeed = first.ChainSeed;
                }

                using (AnticheatJsonlWriter second = AnticheatJsonlWriter.Open(path))
                {
                    second.OnDetection(Records.Numbered(2));
                    second.OnDetection(Records.Numbered(3));
                    Assert.NotEqual(firstSeed, second.ChainSeed);
                }

                string[] lines = Lines(File.ReadAllBytes(path));
                Assert.Equal(new[] { 1L, 2L, 1L, 2L, 3L }, Records.VerifyChain(lines).Select(r => r.GetProperty("seq").GetInt64()));
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Fact]
        public void Open_ends_a_partial_last_line_before_the_new_segment()
        {
            string path = Path.Combine(Path.GetTempPath(), "memward-" + Guid.NewGuid().ToString("N") + ".jsonl");
            try
            {
                File.WriteAllText(path, "{\"seq\":7,\"timest");
                using (AnticheatJsonlWriter writer = AnticheatJsonlWriter.Open(path))
                {
                    writer.OnDetection(Records.Numbered(1));
                }

                string[] lines = Lines(File.ReadAllBytes(path));
                Assert.Equal("{\"seq\":7,\"timest", lines[0]);
                Records.VerifyChain(lines.Skip(1));
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Fact]
        public async Task A_failed_write_stops_the_writer()
        {
            using var stream = new FailingStream(failAfterWrites: 2);
            using var writer = new AnticheatJsonlWriter(stream);
            writer.OnDetection(Records.Numbered(1));

            Assert.Throws<IOException>(() => writer.OnDetection(Records.Numbered(2)));
            InvalidOperationException stopped = Assert.Throws<InvalidOperationException>(() => writer.OnDetection(Records.Numbered(3)));
            Assert.IsType<IOException>(stopped.InnerException);
            await Assert.ThrowsAsync<InvalidOperationException>(() => writer.WriteAsync(new[] { Records.Numbered(4) }));
        }

        [Fact]
        public void Dispose_closes_the_stream_unless_asked_to_leave_it_open()
        {
            var kept = new MemoryStream();
            new AnticheatJsonlWriter(kept, leaveOpen: true).Dispose();
            Assert.True(kept.CanWrite);

            var closed = new MemoryStream();
            var writer = new AnticheatJsonlWriter(closed);
            writer.Dispose();
            writer.Dispose();
            Assert.False(closed.CanWrite);
            Assert.Throws<ObjectDisposedException>(() => writer.OnDetection(Records.Numbered(1)));
        }

        [Fact]
        public async Task Arguments_are_checked()
        {
            Assert.Throws<ArgumentNullException>(() => new AnticheatJsonlWriter(null!));
            Assert.Throws<ArgumentException>(() => new AnticheatJsonlWriter(new MemoryStream(new byte[8], writable: false)));
            Assert.Throws<ArgumentNullException>(() => AnticheatJsonlWriter.Open(null!));
            using var writer = new AnticheatJsonlWriter(new MemoryStream());
            Assert.Throws<ArgumentNullException>(() => writer.OnDetection(null!));
            await Assert.ThrowsAsync<ArgumentNullException>(() => writer.WriteAsync(null!));
            await Assert.ThrowsAsync<ArgumentException>(() => writer.WriteAsync(new List<Detection> { null! }));
        }

        private sealed class FailingStream : MemoryStream
        {
            private int _writesLeft;

            internal FailingStream(int failAfterWrites) => _writesLeft = failAfterWrites;

            public override void Write(byte[] buffer, int offset, int count)
            {
                if (_writesLeft-- <= 0)
                {
                    throw new IOException("disk full");
                }

                base.Write(buffer, offset, count);
            }
        }
    }
}
