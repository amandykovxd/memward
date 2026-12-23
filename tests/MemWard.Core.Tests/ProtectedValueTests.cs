using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.Serialization;
using FsCheck;
using FsCheck.Xunit;
using MemWard.Testing;
using Xunit;

namespace MemWard.Tests
{
    [Collection(DefaultHubGroup.Name)]
    public sealed class ProtectedValueTests : IDisposable
    {
        private readonly DefaultHubRecorder _recorder = new DefaultHubRecorder();

        public void Dispose() => _recorder.Dispose();

        // ---- Round trips (property-based) -------------------------------------------------

        [Property(MaxTest = 1000)]
        public bool Int_round_trips(int value) => new ProtectedInt(value).Value == value && new ProtectedInt(value).IsIntact;

        [Property(MaxTest = 1000)]
        public bool Long_round_trips(long value) => new ProtectedLong(value).Value == value;

        [Property(MaxTest = 1000)]
        public bool Float_round_trips_bit_exact(float value) =>
            BitConverter.SingleToInt32Bits(new ProtectedFloat(value).Value) == BitConverter.SingleToInt32Bits(value);

        [Property(MaxTest = 1000)]
        public bool Double_round_trips_bit_exact(double value) =>
            BitConverter.DoubleToInt64Bits(new ProtectedDouble(value).Value) == BitConverter.DoubleToInt64Bits(value);

        [Property(MaxTest = 1000)]
        public bool Bool_round_trips(bool value) => new ProtectedBool(value).Value == value;

        [Property(MaxTest = 1000)]
        public bool String_round_trips(string? value) => string.Equals(new ProtectedString(value).Value, value, StringComparison.Ordinal);

        [Fact]
        public void Float_and_double_keep_special_bit_patterns()
        {
            float[] floats = { float.NaN, float.PositiveInfinity, float.NegativeInfinity, -0f, float.Epsilon, BitConverter.Int32BitsToSingle(0x7FC00123) };
            foreach (float f in floats)
            {
                Assert.Equal(BitConverter.SingleToInt32Bits(f), BitConverter.SingleToInt32Bits(new ProtectedFloat(f).Value));
            }

            double[] doubles = { double.NaN, double.PositiveInfinity, double.NegativeInfinity, -0d, double.Epsilon, BitConverter.Int64BitsToDouble(0x7FF8000000000ABCL) };
            foreach (double d in doubles)
            {
                Assert.Equal(BitConverter.DoubleToInt64Bits(d), BitConverter.DoubleToInt64Bits(new ProtectedDouble(d).Value));
            }

            Assert.Equal(0, _recorder.Sink.Count);
        }

        [Fact]
        public void Strings_with_surrogates_and_control_characters_round_trip()
        {
            string[] samples = { string.Empty, "\0", "a\u0000b", "😀 emoji", "\uDFFF lone low surrogate", new string('x', 10_000), "Ünïcödé" };
            foreach (string s in samples)
            {
                Assert.Equal(s, new ProtectedString(s).Value);
            }
        }

        [Fact]
        public void Null_and_empty_strings_are_distinct()
        {
            Assert.Null(new ProtectedString(null).Value);
            Assert.Equal(string.Empty, new ProtectedString(string.Empty).Value);
            Assert.NotEqual(new ProtectedString(null), new ProtectedString(string.Empty));
            Assert.Null(default(ProtectedString).Value);
        }

        // ---- Defaults -----------------------------------------------------------------------

        [Fact]
        public void Default_instances_are_intact_zero_values()
        {
            Assert.True(default(ProtectedInt).IsIntact);
            Assert.Equal(0, default(ProtectedInt).Value);
            Assert.Equal(0L, default(ProtectedLong).Value);
            Assert.Equal(0f, default(ProtectedFloat).Value);
            Assert.Equal(0d, default(ProtectedDouble).Value);
            Assert.False(default(ProtectedBool).Value);
            Assert.Null(default(ProtectedString).Value);
            Assert.Equal(0, _recorder.Sink.Count);
        }

        [Fact]
        public void Default_struct_inside_array_is_usable()
        {
            var coins = new ProtectedInt[4];
            coins[2] += 7;
            Assert.Equal(7, coins[2].Value);
            Assert.Equal(0, coins[0].Value);
            Assert.Equal(0, _recorder.Sink.Count);
        }

        [Fact]
        public void Unity_style_empty_array_with_zero_key_reads_as_null()
        {
            // Unity's serializer never stores null arrays; a default ProtectedString comes back with an empty one.
            var s = default(ProtectedString);
            TamperSimulator.SetField(ref s, "_masked", Array.Empty<char>());
            Assert.True(s.IsIntact);
            Assert.Null(s.Value);
        }

        // ---- Masking ------------------------------------------------------------------------

        [Fact]
        public void Plain_value_is_not_stored_and_key_changes_on_every_write()
        {
            const int secret = 123456789;
            var keys = new HashSet<int>();
            int plainHits = 0;
            ProtectedInt p = default;
            for (int i = 0; i < 1000; i++)
            {
                p = secret;
                keys.Add((int)TamperSimulator.GetField(p, "_key")!);
                if ((int)TamperSimulator.GetField(p, "_masked")! == secret || (int)TamperSimulator.GetField(p, "_check")! == secret)
                {
                    plainHits++;
                }
            }

            // 1000 draws from a 2^32 space: a collision is possible but more than a handful would mean a broken generator.
            Assert.True(keys.Count >= 995, $"only {keys.Count} distinct keys");
            Assert.True(plainHits <= 1, $"plain value appeared {plainHits} times");
            Assert.DoesNotContain(0, keys);
        }

        [Fact]
        public void Rekey_changes_representation_but_not_value()
        {
            ProtectedLong p = 42L;
            object before = TamperSimulator.GetField(p, "_masked")!;
            Assert.True(p.Rekey());
            Assert.Equal(42L, p.Value);
            Assert.NotEqual(before, TamperSimulator.GetField(p, "_masked"));
        }

        [Fact]
        public void Keys_differ_across_threads()
        {
            var keys = new System.Collections.Concurrent.ConcurrentBag<int>();
            System.Threading.Tasks.Parallel.For(0, 64, _ => keys.Add((int)TamperSimulator.GetField(new ProtectedInt(1), "_key")!));
            Assert.True(new HashSet<int>(keys).Count >= 63);
        }

        // ---- Tamper detection -------------------------------------------------------------

        [Property(MaxTest = 500)]
        public bool Any_edit_of_the_masked_int_is_detected(int value, int xorMask)
        {
            if (xorMask == 0)
            {
                return true;
            }

            ProtectedInt p = value;
            TamperSimulator.CorruptMaskedField(ref p, xorMask);
            // The checksum is a bijection of the plain value for a fixed key, so this is not probabilistic.
            return !p.IsIntact && !p.TryGetValue(out _);
        }

        [Property(MaxTest = 500)]
        public bool Any_edit_of_the_masked_long_is_detected(long value, long xorMask) =>
            xorMask == 0 || Corrupted(new ProtectedLong(value), xorMask).IsIntact == false;

        [Property(MaxTest = 500)]
        public bool Any_edit_of_the_masked_double_is_detected(double value, long xorMask) =>
            xorMask == 0 || Corrupted(new ProtectedDouble(value), xorMask).IsIntact == false;

        [Property(MaxTest = 500)]
        public bool Any_edit_of_the_masked_float_is_detected(float value, int xorMask) =>
            xorMask == 0 || Corrupted(new ProtectedFloat(value), xorMask).IsIntact == false;

        [Property(MaxTest = 500)]
        public bool Any_edit_of_the_check_field_is_detected(int value, int xorMask)
        {
            if (xorMask == 0)
            {
                return true;
            }

            ProtectedInt p = value;
            int check = (int)TamperSimulator.GetField(p, "_check")!;
            TamperSimulator.SetField(ref p, "_check", check ^ xorMask);
            return !p.IsIntact;
        }

        [Fact]
        public void Editing_only_the_key_is_detected_with_overwhelming_probability()
        {
            var rng = new Random(1234);
            int missed = 0;
            for (int i = 0; i < 20_000; i++)
            {
                ProtectedInt p = rng.Next();
                int key = (int)TamperSimulator.GetField(p, "_key")!;
                int newKey = key ^ rng.Next(1, int.MaxValue);
                TamperSimulator.SetField(ref p, "_key", newKey);
                if (p.IsIntact)
                {
                    missed++;
                }
            }

            // Expected misses ~ 20000 / 2^32; zero in practice.
            Assert.Equal(0, missed);
        }

        [Fact]
        public void Zeroing_the_key_of_a_nonzero_value_is_detected()
        {
            ProtectedInt p = 500;
            TamperSimulator.SetField(ref p, "_key", 0);
            Assert.False(p.IsIntact);
        }

        [Fact]
        public void Bool_with_valid_checksum_but_out_of_range_payload_is_rejected()
        {
            // A "masked" bool decoding to 2 with a matching checksum can only be produced by someone
            // who knows the scheme; it still must not be accepted as true.
            var b = default(ProtectedBool);
            const int key = 0x1234567;
            TamperSimulator.SetField(ref b, "_key", key);
            TamperSimulator.SetField(ref b, "_masked", 2 ^ key);
            TamperSimulator.SetField(ref b, "_check", Mask32.Check(2, key));
            Assert.False(b.IsIntact);
        }

        [Fact]
        public void String_edits_are_detected()
        {
            ProtectedString s = "PlayerOne";
            TamperSimulator.CorruptMaskedField(ref s, 0x20);
            Assert.False(s.IsIntact);

            ProtectedString t = "abc";
            TamperSimulator.SetField(ref t, "_masked", new char[2]);
            Assert.False(t.IsIntact);

            ProtectedString n = null;
            TamperSimulator.SetField(ref n, "_check", 99);
            Assert.False(n.IsIntact);
        }

        [Fact]
        public void Reading_a_tampered_value_reports_one_detection_per_read()
        {
            ProtectedInt gold = 100;
            TamperSimulator.CorruptMaskedField(ref gold, 0x00FF0000);

            int seen = gold.Value;
            Assert.NotEqual(100, seen);
            _ = gold + 1;

            Assert.Equal(2, _recorder.Sink.Count);
            Detection d = _recorder.Sink.Detections[0];
            Assert.Equal(DetectionKind.ValueTamper, d.Kind);
            Assert.Equal("ProtectedInt", d.Source);
        }

        [Fact]
        public void TryGetValue_and_IsIntact_do_not_report()
        {
            ProtectedFloat f = 1.5f;
            TamperSimulator.CorruptMaskedField(ref f);
            Assert.False(f.TryGetValue(out _));
            Assert.False(f.IsIntact);
            Assert.Equal(0, _recorder.Sink.Count);
        }

        [Fact]
        public void Rekey_refuses_to_launder_a_tampered_value()
        {
            ProtectedInt p = 10;
            TamperSimulator.CorruptMaskedField(ref p, 0x40);
            Assert.False(p.Rekey());
            Assert.False(p.IsIntact);
            Assert.Equal(1, _recorder.Sink.CountOf(DetectionKind.ValueTamper));
        }

        [Fact]
        public void Assigning_a_new_value_after_tampering_yields_an_intact_value()
        {
            ProtectedInt p = 10;
            TamperSimulator.CorruptMaskedField(ref p);
            p = 11;
            Assert.True(p.IsIntact);
            Assert.Equal(11, p.Value);
        }

        [Fact]
        public void Every_type_reports_its_own_name()
        {
            ProtectedLong l = 1;
            ProtectedFloat f = 1;
            ProtectedDouble d = 1;
            ProtectedBool b = true;
            ProtectedString s = "x";
            TamperSimulator.CorruptMaskedField(ref l);
            TamperSimulator.CorruptMaskedField(ref f);
            TamperSimulator.CorruptMaskedField(ref d);
            TamperSimulator.CorruptMaskedField(ref b);
            TamperSimulator.CorruptMaskedField(ref s);
            _ = l.Value;
            _ = f.Value;
            _ = d.Value;
            _ = b.Value;
            _ = s.Value;
            var sources = new List<string>();
            foreach (Detection det in _recorder.Sink.Detections)
            {
                sources.Add(det.Source);
            }

            Assert.Equal(new[] { "ProtectedLong", "ProtectedFloat", "ProtectedDouble", "ProtectedBool", "ProtectedString" }, sources);
        }

        // ---- Operators, equality, formatting -------------------------------------------------

        [Fact]
        public void Arithmetic_works_through_implicit_conversions()
        {
            ProtectedInt coins = 10;
            coins += 5;
            coins -= 2;
            coins *= 3;
            coins++;
            coins--;
            ++coins;
            Assert.Equal(40, coins.Value);

            ProtectedFloat speed = 2.5f;
            speed *= 2f;
            speed++;
            Assert.Equal(6f, speed.Value);

            ProtectedLong xp = long.MaxValue;
            xp++;
            Assert.Equal(long.MinValue, xp.Value); // unchecked, like long

            ProtectedDouble ratio = 0.5;
            double result = ratio * 4 + 1;
            Assert.Equal(3.0, result);

            ProtectedBool alive = true;
            Assert.True(alive && true);
            alive = !alive;
            Assert.False(alive);
            Assert.Equal(0, _recorder.Sink.Count);
        }

        [Fact]
        public void Equality_and_hash_ignore_the_key()
        {
            ProtectedInt a = 7;
            ProtectedInt b = 7;
            Assert.NotEqual(TamperSimulator.GetField(a, "_key"), TamperSimulator.GetField(b, "_key"));
            Assert.True(a == b);
            Assert.False(a != b);
            Assert.Equal(a, b);
            Assert.Equal(a.GetHashCode(), b.GetHashCode());
            Assert.True(a.Equals((object)b));
            Assert.False(a.Equals((object)7));
            Assert.True(a == 7);

            var set = new HashSet<ProtectedString> { "a", "b", "a" };
            Assert.Equal(2, set.Count);
        }

        [Fact]
        public void Comparison_operators_and_sorting()
        {
            var list = new List<ProtectedInt> { 5, -3, 12, 0 };
            list.Sort();
            Assert.Equal(new[] { -3, 0, 5, 12 }, list.ConvertAll(p => p.Value));
            ProtectedDouble small = 1.0;
            ProtectedDouble large = 2.0;
            Assert.True(small < large && large > small && small <= 1.0 && large >= 2.0);
            Assert.Equal(1, new ProtectedInt(1).CompareTo(null));
            Assert.Throws<ArgumentException>(() => new ProtectedInt(1).CompareTo("x"));
        }

        [Fact]
        public void Float_equality_follows_ieee_semantics()
        {
            ProtectedFloat nan = float.NaN;
            ProtectedFloat otherNan = float.NaN;
            Assert.False(nan == otherNan);
            Assert.True(nan.Equals(otherNan));
            ProtectedDouble dnan = double.NaN;
            ProtectedDouble otherDnan = double.NaN;
            Assert.False(dnan == otherDnan);
            Assert.True(dnan.Equals(otherDnan));
        }

        [Fact]
        public void Formatting_uses_the_decoded_value()
        {
            ProtectedInt i = 1234;
            Assert.Equal("1,234", i.ToString("N0", CultureInfo.InvariantCulture));
            ProtectedDouble d = 1.5;
            Assert.Equal("1.5", d.ToString(null, CultureInfo.InvariantCulture));
            Assert.Equal("True", new ProtectedBool(true).ToString());
            Assert.Equal(string.Empty, default(ProtectedString).ToString());
        }

        // ---- Serialization -----------------------------------------------------------------

        [Fact]
        public void Serialized_form_contains_only_masked_fields_and_round_trips()
        {
            // DataContractSerializer honours [Serializable] by writing every instance field, which is
            // also what Unity's serializer does with the [SerializeField] fields in a Unity build.
            var save = new SampleSave { Coins = 987654, Name = "Hero", Alive = true, Speed = 3.25f, Xp = 1L << 40, Ratio = 0.125 };
            var serializer = new DataContractSerializer(typeof(SampleSave));
            byte[] bytes;
            using (var ms = new MemoryStream())
            {
                serializer.WriteObject(ms, save);
                bytes = ms.ToArray();
            }

            string xml = System.Text.Encoding.UTF8.GetString(bytes);
            // A masked value is a random number, so 987654 can be a part of it by chance.
            Assert.DoesNotMatch(@"(?<![0-9])987654(?![0-9])", xml);
            Assert.DoesNotContain("Hero", xml, StringComparison.Ordinal);

            SampleSave copy;
            using (var ms = new MemoryStream(bytes))
            {
                copy = (SampleSave)serializer.ReadObject(ms)!;
            }

            Assert.Equal(987654, copy.Coins.Value);
            Assert.Equal("Hero", copy.Name.Value);
            Assert.True(copy.Alive.Value);
            Assert.Equal(3.25f, copy.Speed.Value);
            Assert.Equal(1L << 40, copy.Xp.Value);
            Assert.Equal(0.125, copy.Ratio.Value);
            Assert.True(copy.Coins.IsIntact && copy.Name.IsIntact);
            Assert.Equal(0, _recorder.Sink.Count);
        }

        [Fact]
        public void Struct_state_is_self_contained_and_survives_field_by_field_copy()
        {
            // Simulates any serializer that copies private fields into a fresh instance
            // (Unity's included): no process-wide secret is needed to decode afterwards.
            ProtectedInt original = 31337;
            ProtectedInt copy = default;
            foreach (string field in new[] { "_key", "_masked", "_check" })
            {
                TamperSimulator.SetField(ref copy, field, TamperSimulator.GetField(original, field)!);
            }

            Assert.True(copy.IsIntact);
            Assert.Equal(31337, copy.Value);
        }

        private static T Corrupted<T>(T value, long mask)
            where T : struct
        {
            TamperSimulator.CorruptMaskedField(ref value, mask);
            return value;
        }

        [DataContract]
        private sealed class SampleSave
        {
            [DataMember] public ProtectedInt Coins { get; set; }

            [DataMember] public ProtectedString Name { get; set; }

            [DataMember] public ProtectedBool Alive { get; set; }

            [DataMember] public ProtectedFloat Speed { get; set; }

            [DataMember] public ProtectedLong Xp { get; set; }

            [DataMember] public ProtectedDouble Ratio { get; set; }
        }
    }
}
