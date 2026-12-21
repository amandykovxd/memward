using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MemWard.Testing;
using Xunit;

namespace MemWard.Reporting.Tests
{
    /// <summary>Fixtures and an independent checker for the anticheat record format.</summary>
    internal static class Records
    {
        internal const string ChainMarker = ",\"chain\":\"";

        internal const string FixedSeedHex = "000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f";

        internal static readonly DateTime Start = new DateTime(2026, 3, 1, 12, 0, 0, DateTimeKind.Utc);

        internal static byte[] FixedSeed() => Convert.FromHexString(FixedSeedHex);

        internal static ManualTimeSource Clock() => new ManualTimeSource(Start.Ticks, 0);

        internal static AnticheatEventLog FixedLog(int processId = 4242, Func<Detection, AnticheatSeverity>? severity = null) =>
            new AnticheatEventLog(
                new AnticheatEventOptions { ProcessId = processId, TimeSource = Clock(), Severity = severity },
                FixedSeed());

        internal static Detection Numbered(int i) =>
            new Detection(DetectionKind.Custom, "test", "detection " + i.ToString(System.Globalization.CultureInfo.InvariantCulture), Start.AddSeconds(i));

        /// <summary>The part of a record that is hashed: everything before <c>,"chain":"</c>.</summary>
        internal static string Body(string line) => line.Substring(0, line.LastIndexOf(ChainMarker, StringComparison.Ordinal));

        internal static JsonElement Parse(string json)
        {
            using JsonDocument document = JsonDocument.Parse(json);
            return document.RootElement.Clone();
        }

        /// <summary>
        /// Checks records the way anticheat's verify_log.py and receiver do: every line ends with
        /// <c>,"chain":"&lt;64 hex&gt;"}</c>, <c>chain = SHA256(previous chain || UTF-8 body)</c>, the chain
        /// starts from the seed in each <c>log_segment_opened</c>, and <c>seq</c> counts up from 1.
        /// </summary>
        internal static List<JsonElement> VerifyChain(IEnumerable<string> lines)
        {
            var parsed = new List<JsonElement>();
            byte[]? chain = null;
            long expected = 0;
            foreach (string line in lines)
            {
                Assert.DoesNotContain('\n', line);
                Assert.DoesNotContain('\r', line);
                int marker = line.LastIndexOf(ChainMarker, StringComparison.Ordinal);
                Assert.True(marker > 0, "The record has no chain suffix: " + line);
                string suffix = line.Substring(marker + ChainMarker.Length);
                Assert.Matches("^[0-9a-f]{64}\"}$", suffix);

                JsonElement record = Parse(line);
                long seq = record.GetProperty("seq").GetInt64();
                if (seq == 1 && record.GetProperty("event").GetString() == "log_segment_opened")
                {
                    chain = Convert.FromHexString(record.GetProperty("details").GetProperty("chain_seed").GetString()!);
                    expected = 1;
                }
                else
                {
                    expected++;
                }

                Assert.NotNull(chain);
                Assert.Equal(expected, seq);
                byte[] body = Encoding.UTF8.GetBytes(line.Substring(0, marker));
                var input = new byte[chain!.Length + body.Length];
                chain.CopyTo(input, 0);
                body.CopyTo(input, chain.Length);
                chain = SHA256.HashData(input);
                Assert.Equal(Convert.ToHexStringLower(chain), suffix.Substring(0, 64));
                parsed.Add(record);
            }

            return parsed;
        }
    }
}
