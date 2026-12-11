using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using MemWard.Testing;
using Xunit;

namespace MemWard.Tests
{
    public sealed class SignedStoreTests
    {
        private static readonly byte[] KeyBytes = Encoding.ASCII.GetBytes("0123456789abcdef0123456789abcdef");
        private static readonly SigningKey Key = SigningKey.FromBytes(KeyBytes);
        private static readonly SigningKey OtherKey = SigningKey.FromBytes(Encoding.ASCII.GetBytes("fedcba9876543210fedcba9876543210"));

        private readonly DetectionHub _hub = new DetectionHub();
        private readonly RecordingSink _sink = new RecordingSink();

        public SignedStoreTests() => _hub.Subscribe(_sink);

        private SignedStoreOptions Options(Action<SignedStoreOptions>? configure = null)
        {
            var options = new SignedStoreOptions { DetectionHub = _hub };
            configure?.Invoke(options);
            return options;
        }

        private SignedStore NewStore(ISaveBackend backend, SigningKey? key = null, Action<SignedStoreOptions>? configure = null) =>
            new SignedStore(backend, key ?? Key, Options(configure));

        private static void Fill(SignedStore store)
        {
            store.SetInt32("coins", 1500);
            store.SetInt64("xp", 1L << 42);
            store.SetSingle("volume", 0.75f);
            store.SetDouble("best-time", 83.125);
            store.SetBoolean("tutorial-done", true);
            store.SetString("name", "Player Ünïcödé 😀");
            store.SetBytes("blob", new byte[] { 0, 1, 2, 255 });
        }

        // ---- Round trip -------------------------------------------------------------------

        [Fact]
        public void All_value_types_round_trip()
        {
            var backend = new InMemorySaveBackend();
            SignedStore store = NewStore(backend);
            Fill(store);
            store.Save();

            SignedStore loaded = NewStore(backend);
            StoreLoadResult result = loaded.Load();

            Assert.Equal(StoreLoadStatus.Loaded, result.Status);
            Assert.Equal(StoreLoadNotes.None, result.Notes);
            Assert.Equal(1, result.Generation);
            Assert.Equal(1500, loaded.GetInt32("coins"));
            Assert.Equal(1L << 42, loaded.GetInt64("xp"));
            Assert.Equal(0.75f, loaded.GetSingle("volume"));
            Assert.Equal(83.125, loaded.GetDouble("best-time"));
            Assert.True(loaded.GetBoolean("tutorial-done"));
            Assert.Equal("Player Ünïcödé 😀", loaded.GetString("name"));
            Assert.True(loaded.TryGetBytes("blob", out byte[] bytes));
            Assert.Equal(new byte[] { 0, 1, 2, 255 }, bytes);
            Assert.Equal(new[] { "best-time", "blob", "coins", "name", "tutorial-done", "volume", "xp" }, loaded.Keys);
            Assert.Equal(0, _sink.Count);
        }

        [Fact]
        public void Missing_save_loads_as_empty()
        {
            SignedStore store = NewStore(new InMemorySaveBackend());
            StoreLoadResult result = store.Load();
            Assert.Equal(StoreLoadStatus.Empty, result.Status);
            Assert.True(result.Succeeded);
            Assert.Equal(0, store.Count);
        }

        [Fact]
        public void Typed_getters_do_not_coerce()
        {
            SignedStore store = NewStore(new InMemorySaveBackend());
            store.SetInt32("n", 5);
            Assert.False(store.TryGetInt64("n", out _));
            Assert.False(store.TryGetString("n", out _));
            Assert.Equal(-1L, store.GetInt64("n", -1));
            Assert.Equal("fallback", store.GetString("missing", "fallback"));
        }

        [Fact]
        public void Byte_arrays_are_copied_in_and_out()
        {
            SignedStore store = NewStore(new InMemorySaveBackend());
            var data = new byte[] { 1, 2, 3 };
            store.SetBytes("b", data);
            data[0] = 9;
            store.TryGetBytes("b", out byte[] read);
            read[1] = 9;
            store.TryGetBytes("b", out byte[] again);
            Assert.Equal(new byte[] { 1, 2, 3 }, again);
        }

        [Fact]
        public void Generation_increments_and_dirty_tracking_works()
        {
            var backend = new InMemorySaveBackend();
            SignedStore store = NewStore(backend);
            Assert.False(store.IsDirty);
            store.SetInt32("a", 1);
            Assert.True(store.IsDirty);
            store.Save();
            store.Save();
            Assert.False(store.IsDirty);
            Assert.Equal(2, store.Generation);
            Assert.True(store.Remove("a"));
            Assert.False(store.Remove("a"));
            Assert.True(store.IsDirty);

            SignedStore reloaded = NewStore(backend);
            Assert.Equal(2, reloaded.Load().Generation);
        }

        [Fact]
        public void Invalid_keys_and_values_are_rejected()
        {
            SignedStore store = NewStore(new InMemorySaveBackend());
            Assert.Throws<ArgumentException>(() => store.SetInt32("", 1));
            Assert.Throws<ArgumentException>(() => store.SetInt32(null!, 1));
            Assert.Throws<ArgumentNullException>(() => store.SetString("s", null!));
            Assert.Throws<ArgumentNullException>(() => store.SetBytes("b", null!));
            Assert.Throws<ArgumentException>(() => SigningKey.FromBytes(new byte[15]));
            Assert.Throws<ArgumentOutOfRangeException>(() => new SignedStore(new InMemorySaveBackend(), Key, new SignedStoreOptions { SchemaVersion = 0 }));
        }

        // ---- Tamper evidence --------------------------------------------------------------

        [Fact]
        public void Flipping_any_single_bit_anywhere_is_rejected()
        {
            var backend = new InMemorySaveBackend();
            SignedStore store = NewStore(backend);
            Fill(store);
            store.Save();
            byte[] original = backend.Data!;

            for (int i = 0; i < original.Length; i++)
            {
                for (int bit = 0; bit < 8; bit++)
                {
                    byte[] copy = (byte[])original.Clone();
                    copy[i] ^= (byte)(1 << bit);
                    backend.Data = copy;
                    StoreLoadStatus status = NewStore(backend).Load().Status;
                    Assert.True(
                        status == StoreLoadStatus.Tampered || status == StoreLoadStatus.Corrupt || status == StoreLoadStatus.UnsupportedFormat,
                        $"byte {i} bit {bit} -> {status}");
                }
            }
        }

        [Fact]
        public void Editing_a_value_is_reported_and_leaves_the_store_empty()
        {
            var backend = new InMemorySaveBackend();
            SignedStore store = NewStore(backend);
            store.SetInt32("coins", 100);
            store.Save();

            // The int payload is the 4 bytes just before the tag.
            byte[] blob = backend.Data!;
            int payload = blob.Length - SignedStore.TagLength - 4;
            BitConverter.GetBytes(999_999).CopyTo(blob, payload);
            backend.Data = blob;

            SignedStore loaded = NewStore(backend);
            StoreLoadResult result = loaded.Load();

            Assert.Equal(StoreLoadStatus.Tampered, result.Status);
            Assert.False(result.Succeeded);
            Assert.Equal(0, loaded.Count);
            Detection d = Assert.Single(_sink.Detections);
            Assert.Equal(DetectionKind.SaveTamper, d.Kind);
            Assert.Equal("SignedStore", d.Source);
            Assert.Equal("default", d.Data["context"]);
        }

        [Fact]
        public void Reordered_entries_are_rejected_even_when_resigned_by_an_attacker_without_the_key()
        {
            var backend = new InMemorySaveBackend();
            SignedStore store = NewStore(backend);
            store.SetInt32("a", 1);
            store.SetInt32("b", 2);
            store.Save();

            byte[] blob = backend.Data!;
            // Entries: [len=1]['a'][type][4 bytes] then [len=1]['b'][type][4 bytes]; swap them.
            int start = SignedStore.HeaderLength;
            const int entry = 1 + 1 + 1 + 4;
            byte[] swapped = (byte[])blob.Clone();
            Buffer.BlockCopy(blob, start, swapped, start + entry, entry);
            Buffer.BlockCopy(blob, start + entry, swapped, start, entry);
            backend.Data = swapped;
            Assert.Equal(StoreLoadStatus.Tampered, NewStore(backend).Load().Status);
        }

        [Fact]
        public void Reordered_entries_are_rejected_even_with_a_valid_signature()
        {
            // Someone who has the key could re-sign anything; the parser still insists on the
            // canonical (sorted, unique) form so that one logical state has exactly one encoding.
            byte[] blob = BuildBlob(KeyBytes, "default", schema: 1, generation: 1, w =>
            {
                WriteEntry(w, "b", 1, BitConverter.GetBytes(2));
                WriteEntry(w, "a", 1, BitConverter.GetBytes(1));
            }, count: 2);
            var backend = new InMemorySaveBackend { Data = blob };
            Assert.Equal(StoreLoadStatus.Corrupt, NewStore(backend).Load().Status);
        }

        [Fact]
        public void Swapping_values_between_keys_is_rejected()
        {
            var backend = new InMemorySaveBackend();
            SignedStore store = NewStore(backend);
            store.SetInt32("gems", 5);
            store.SetInt32("gold", 50_000);
            store.Save();

            byte[] blob = backend.Data!;
            int first = SignedStore.HeaderLength + 1 + 4 + 1;   // len, "gems", type
            int second = first + 4 + 1 + 4 + 1;                // payload, len, "gold", type
            byte[] swapped = (byte[])blob.Clone();
            Buffer.BlockCopy(blob, first, swapped, second, 4);
            Buffer.BlockCopy(blob, second, swapped, first, 4);
            backend.Data = swapped;
            Assert.Equal(StoreLoadStatus.Tampered, NewStore(backend).Load().Status);
        }

        [Fact]
        public void Truncated_or_extended_blobs_are_rejected()
        {
            var backend = new InMemorySaveBackend();
            SignedStore store = NewStore(backend);
            Fill(store);
            store.Save();
            byte[] blob = backend.Data!;

            for (int length = 0; length < blob.Length; length++)
            {
                backend.Data = blob.AsSpan(0, length).ToArray();
                Assert.False(NewStore(backend).Load().Succeeded, $"length {length}");
            }

            var longer = new byte[blob.Length + 1];
            blob.CopyTo(longer, 0);
            backend.Data = longer;
            Assert.Equal(StoreLoadStatus.Tampered, NewStore(backend).Load().Status);
        }

        [Fact]
        public void Garbage_is_reported_as_corrupt_not_tampered()
        {
            var backend = new InMemorySaveBackend { Data = Encoding.UTF8.GetBytes("{\"coins\": 999999}") };
            Assert.Equal(StoreLoadStatus.Corrupt, NewStore(backend).Load().Status);
            Assert.Equal(0, _sink.Count);
        }

        [Fact]
        public void Wrong_key_is_rejected()
        {
            var backend = new InMemorySaveBackend();
            SignedStore store = NewStore(backend);
            Fill(store);
            store.Save();
            Assert.Equal(StoreLoadStatus.Tampered, NewStore(backend, OtherKey).Load().Status);
        }

        [Fact]
        public void Blob_from_another_context_is_rejected()
        {
            var slot1 = new InMemorySaveBackend();
            SignedStore store = NewStore(slot1, configure: o => o.Context = "slot1");
            store.SetInt32("level", 99);
            store.Save();

            var slot2 = new InMemorySaveBackend { Data = slot1.Data };
            Assert.Equal(StoreLoadStatus.Tampered, NewStore(slot2, configure: o => o.Context = "slot2").Load().Status);
            Assert.Equal(StoreLoadStatus.Loaded, NewStore(slot2, configure: o => o.Context = "slot1").Load().Status);
        }

        [Fact]
        public void Device_bound_key_rejects_saves_copied_from_another_device()
        {
            SigningKey phoneA = Key.DeriveForDevice("device-A");
            SigningKey phoneB = Key.DeriveForDevice("device-B");
            var backend = new InMemorySaveBackend();
            SignedStore store = NewStore(backend, phoneA);
            store.SetInt32("gems", 10);
            store.Save();

            Assert.Equal(StoreLoadStatus.Loaded, NewStore(backend, Key.DeriveForDevice("device-A")).Load().Status);
            Assert.Equal(StoreLoadStatus.Tampered, NewStore(backend, phoneB).Load().Status);
            Assert.Equal(StoreLoadStatus.Tampered, NewStore(backend, Key).Load().Status);
            Assert.Throws<ArgumentException>(() => Key.DeriveForDevice(""));
        }

        [Fact]
        public void Device_key_derivation_matches_the_documented_construction()
        {
            byte[] message = Encoding.UTF8.GetBytes("memward/device-key/v1\0device-A");
            byte[] expected;
            using (var hmac = new HMACSHA256(KeyBytes))
            {
                expected = hmac.ComputeHash(message);
            }

            var backend = new InMemorySaveBackend();
            NewStore(backend, SigningKey.FromBytes(expected)).Save();
            Assert.Equal(StoreLoadStatus.Loaded, NewStore(backend, Key.DeriveForDevice("device-A")).Load().Status);
        }

        [Fact]
        public void Format_matches_the_documented_layout()
        {
            // Build a v1 blob by hand from the spec in the SignedStore docs and make sure it loads.
            byte[] blob = BuildBlob(KeyBytes, "default", schema: 1, generation: 7, w =>
            {
                WriteEntry(w, "a", 1, BitConverter.GetBytes(42));
                using var tmp = new MemoryStream();
                using (var sw = new BinaryWriter(tmp, Encoding.UTF8, leaveOpen: true))
                {
                    sw.Write("hi");
                }

                WriteEntry(w, "b", 6, tmp.ToArray());
            }, count: 2);
            var backend = new InMemorySaveBackend { Data = blob };
            SignedStore store = NewStore(backend);
            StoreLoadResult result = store.Load();
            Assert.Equal(StoreLoadStatus.Loaded, result.Status);
            Assert.Equal(7, result.Generation);
            Assert.Equal(42, store.GetInt32("a"));
            Assert.Equal("hi", store.GetString("b"));

            // And what we write is byte-for-byte what the spec says.
            var target = new InMemorySaveBackend();
            var fresh = new SignedStore(target, Key, Options());
            fresh.SetInt32("a", 42);
            fresh.SetString("b", "hi");
            for (int i = 0; i < 7; i++)
            {
                fresh.Save();
            }

            Assert.Equal(blob, target.Data);
        }

        [Theory]
        [InlineData("count-too-large")]
        [InlineData("negative-count")]
        [InlineData("duplicate-key")]
        [InlineData("empty-key")]
        [InlineData("bad-bool")]
        [InlineData("unknown-type")]
        [InlineData("trailing-bytes")]
        [InlineData("bytes-length-overflow")]
        [InlineData("invalid-utf8")]
        public void Malformed_bodies_with_valid_signatures_are_corrupt(string variant)
        {
            byte[] blob = variant switch
            {
                "count-too-large" => BuildBlob(KeyBytes, "default", 1, 1, w => WriteEntry(w, "a", 1, new byte[4]), count: 1000),
                "negative-count" => BuildBlob(KeyBytes, "default", 1, 1, _ => { }, count: -1),
                "duplicate-key" => BuildBlob(KeyBytes, "default", 1, 1, w =>
                {
                    WriteEntry(w, "a", 1, new byte[4]);
                    WriteEntry(w, "a", 1, new byte[4]);
                }, count: 2),
                "empty-key" => BuildBlob(KeyBytes, "default", 1, 1, w => WriteEntry(w, "", 5, new byte[] { 1 }), count: 1),
                "bad-bool" => BuildBlob(KeyBytes, "default", 1, 1, w => WriteEntry(w, "a", 5, new byte[] { 2 }), count: 1),
                "unknown-type" => BuildBlob(KeyBytes, "default", 1, 1, w => WriteEntry(w, "a", 99, new byte[4]), count: 1),
                "trailing-bytes" => BuildBlob(KeyBytes, "default", 1, 1, w =>
                {
                    WriteEntry(w, "a", 1, new byte[4]);
                    w.Write((byte)0);
                }, count: 1),
                "bytes-length-overflow" => BuildBlob(KeyBytes, "default", 1, 1, w => WriteEntry(w, "a", 7, BitConverter.GetBytes(int.MaxValue)), count: 1),
                "invalid-utf8" => BuildBlob(KeyBytes, "default", 1, 1, w =>
                {
                    w.Write((byte)1);
                    w.Write((byte)0xFF);
                    w.Write((byte)5);
                    w.Write((byte)1);
                }, count: 1),
                _ => throw new ArgumentOutOfRangeException(nameof(variant)),
            };
            SignedStore store = NewStore(new InMemorySaveBackend { Data = blob });
            Assert.Equal(StoreLoadStatus.Corrupt, store.Load().Status);
            Assert.Equal(0, store.Count);
        }

        [Fact]
        public void Unknown_format_version_is_reported_as_unsupported()
        {
            var backend = new InMemorySaveBackend();
            SignedStore store = NewStore(backend);
            store.Save();
            byte[] blob = backend.Data!;
            blob[4] = 2;
            backend.Data = blob;
            Assert.Equal(StoreLoadStatus.UnsupportedFormat, NewStore(backend).Load().Status);
        }

        // ---- Rollback ----------------------------------------------------------------------

        [Fact]
        public void Without_an_anchor_an_old_authentic_save_is_accepted()
        {
            // Documented limitation: a signature alone cannot tell an old save from a new one.
            var backend = new InMemorySaveBackend();
            SignedStore store = NewStore(backend);
            store.SetInt32("coins", 1000);
            store.Save();
            byte[] richSave = backend.Data!;
            store.SetInt32("coins", 0);
            store.Save();

            backend.Data = richSave;
            SignedStore loaded = NewStore(backend);
            Assert.Equal(StoreLoadStatus.Loaded, loaded.Load().Status);
            Assert.Equal(1000, loaded.GetInt32("coins"));
        }

        [Fact]
        public void Anchor_detects_rollback_to_an_older_save()
        {
            var backend = new InMemorySaveBackend();
            var anchor = new InMemorySaveBackend();
            SignedStore store = NewStore(backend, configure: o => o.RollbackAnchor = anchor);
            store.SetInt32("coins", 1000);
            store.Save();
            byte[] richSave = backend.Data!;
            store.SetInt32("coins", 0);
            store.Save();

            backend.Data = richSave;
            SignedStore loaded = NewStore(backend, configure: o => o.RollbackAnchor = anchor);
            StoreLoadResult result = loaded.Load();

            Assert.Equal(StoreLoadStatus.RolledBack, result.Status);
            Assert.Equal(1, result.Generation);
            Assert.Equal(0, loaded.Count);
            Detection d = Assert.Single(_sink.Detections);
            Assert.Equal(DetectionKind.SaveRollback, d.Kind);
            Assert.Equal("1", d.Data["saveGeneration"]);
            Assert.Equal("2", d.Data["anchorGeneration"]);

            // Starting over must not produce a generation the anchor has already seen.
            loaded.Save();
            Assert.Equal(3, loaded.Generation);
            Assert.Equal(StoreLoadStatus.Loaded, NewStore(backend, configure: o => o.RollbackAnchor = anchor).Load().Status);
        }

        [Fact]
        public void Restoring_both_save_and_anchor_is_not_detected()
        {
            // Documented limitation: the anchor only helps if it is not rolled back too.
            var backend = new InMemorySaveBackend();
            var anchor = new InMemorySaveBackend();
            SignedStore store = NewStore(backend, configure: o => o.RollbackAnchor = anchor);
            store.Save();
            byte[] oldSave = backend.Data!;
            byte[] oldAnchor = anchor.Data!;
            store.Save();
            backend.Data = oldSave;
            anchor.Data = oldAnchor;
            Assert.Equal(StoreLoadStatus.Loaded, NewStore(backend, configure: o => o.RollbackAnchor = anchor).Load().Status);
        }

        [Fact]
        public void Edited_anchor_is_ignored_and_reported()
        {
            var backend = new InMemorySaveBackend();
            var anchor = new InMemorySaveBackend();
            SignedStore store = NewStore(backend, configure: o => o.RollbackAnchor = anchor);
            store.Save();
            byte[] a = anchor.Data!;
            a[5] ^= 0x01;
            anchor.Data = a;

            StoreLoadResult result = NewStore(backend, configure: o => o.RollbackAnchor = anchor).Load();
            Assert.Equal(StoreLoadStatus.Loaded, result.Status);
            Assert.True(result.Notes.HasFlag(StoreLoadNotes.AnchorInvalid));
            Assert.Equal(DetectionKind.SaveTamper, Assert.Single(_sink.Detections).Kind);
        }

        [Fact]
        public void Anchor_cannot_be_substituted_for_a_save_or_vice_versa()
        {
            var backend = new InMemorySaveBackend();
            var anchor = new InMemorySaveBackend();
            SignedStore store = NewStore(backend, configure: o => o.RollbackAnchor = anchor);
            store.Save();
            var swappedSave = new InMemorySaveBackend { Data = anchor.Data };
            var swappedAnchor = new InMemorySaveBackend { Data = backend.Data };
            StoreLoadResult result = NewStore(swappedSave, configure: o => o.RollbackAnchor = swappedAnchor).Load();
            Assert.False(result.Succeeded);
            Assert.True(result.Notes.HasFlag(StoreLoadNotes.AnchorInvalid));
        }

        [Fact]
        public void Anchor_behind_the_save_is_noted_and_caught_up_on_next_save()
        {
            var backend = new InMemorySaveBackend();
            var anchor = new InMemorySaveBackend();
            SignedStore store = NewStore(backend, configure: o => o.RollbackAnchor = anchor);
            store.Save();
            byte[] staleAnchor = anchor.Data!;
            store.Save();
            anchor.Data = staleAnchor; // e.g. the anchor write failed

            SignedStore loaded = NewStore(backend, configure: o => o.RollbackAnchor = anchor);
            StoreLoadResult result = loaded.Load();
            Assert.Equal(StoreLoadStatus.Loaded, result.Status);
            Assert.True(result.Notes.HasFlag(StoreLoadNotes.AnchorBehind));
            loaded.Save();
            Assert.Equal(StoreLoadNotes.None, NewStore(backend, configure: o => o.RollbackAnchor = anchor).Load().Notes);
        }

        // ---- Versioning and migration -----------------------------------------------------

        [Fact]
        public void Migrations_run_in_order_and_mark_the_store_dirty()
        {
            var backend = new InMemorySaveBackend();
            SignedStore v1 = NewStore(backend);
            v1.SetInt32("gold", 10);
            v1.Save();

            var order = new List<int>();
            SignedStore v3 = NewStore(backend, configure: o =>
            {
                o.SchemaVersion = 3;
                o.Migrations.Add(new StoreMigration(2, s =>
                {
                    order.Add(2);
                    s.SetInt64("coins", s.GetInt64("coins") * 100); // v3 stores cents
                }));
                o.Migrations.Add(new StoreMigration(1, s =>
                {
                    order.Add(1);
                    s.SetInt64("coins", s.GetInt32("gold")); // v2 renamed gold -> coins (long)
                    s.Remove("gold");
                }));
            });

            StoreLoadResult result = v3.Load();
            Assert.Equal(StoreLoadStatus.Loaded, result.Status);
            Assert.Equal(1, result.StoredSchemaVersion);
            Assert.True(result.Notes.HasFlag(StoreLoadNotes.Migrated));
            Assert.Equal(new[] { 1, 2 }, order);
            Assert.Equal(1000L, v3.GetInt64("coins"));
            Assert.False(v3.ContainsKey("gold"));
            Assert.True(v3.IsDirty);

            v3.Save();
            SignedStore again = NewStore(backend, configure: o => o.SchemaVersion = 3);
            StoreLoadResult second = again.Load();
            Assert.Equal(3, second.StoredSchemaVersion);
            Assert.Equal(StoreLoadNotes.None, second.Notes);
        }

        [Fact]
        public void Failing_migration_leaves_the_store_empty_and_propagates()
        {
            var backend = new InMemorySaveBackend();
            SignedStore v1 = NewStore(backend);
            v1.SetInt32("x", 1);
            v1.Save();
            SignedStore v2 = NewStore(backend, configure: o =>
            {
                o.SchemaVersion = 2;
                o.Migrations.Add(new StoreMigration(1, _ => throw new InvalidOperationException("bad migration")));
            });
            Assert.Throws<InvalidOperationException>(() => v2.Load());
            Assert.Equal(0, v2.Count);
        }

        [Fact]
        public void Newer_schema_is_refused_without_loading()
        {
            var backend = new InMemorySaveBackend();
            SignedStore v5 = NewStore(backend, configure: o => o.SchemaVersion = 5);
            v5.SetInt32("x", 1);
            v5.Save();

            SignedStore v4 = NewStore(backend, configure: o => o.SchemaVersion = 4);
            StoreLoadResult result = v4.Load();
            Assert.Equal(StoreLoadStatus.NewerSchema, result.Status);
            Assert.Equal(5, result.StoredSchemaVersion);
            Assert.Equal(0, v4.Count);
        }

        [Fact]
        public void Options_are_copied_at_construction()
        {
            var backend = new InMemorySaveBackend();
            SignedStore old = NewStore(backend, OtherKey);
            old.Save();

            var options = Options();
            var store = new SignedStore(backend, Key, options);
            options.PreviousKeys.Add(OtherKey);
            options.SchemaVersion = 0; // would be rejected by validation
            Assert.Equal(StoreLoadStatus.Tampered, store.Load().Status);
        }

        [Fact]
        public void Duplicate_migrations_are_rejected()
        {
            Assert.Throws<ArgumentException>(() => NewStore(new InMemorySaveBackend(), configure: o =>
            {
                o.Migrations.Add(new StoreMigration(1, _ => { }));
                o.Migrations.Add(new StoreMigration(1, _ => { }));
            }));
        }

        [Fact]
        public void Key_rotation_accepts_previous_keys_and_resigns_on_save()
        {
            var backend = new InMemorySaveBackend();
            SignedStore old = NewStore(backend, OtherKey);
            old.SetInt32("x", 5);
            old.Save();

            SignedStore rotated = NewStore(backend, Key, o => o.PreviousKeys.Add(OtherKey));
            StoreLoadResult result = rotated.Load();
            Assert.Equal(StoreLoadStatus.Loaded, result.Status);
            Assert.True(result.Notes.HasFlag(StoreLoadNotes.LegacyKeyUsed));
            rotated.Save();

            Assert.Equal(StoreLoadStatus.Loaded, NewStore(backend, Key).Load().Status);
            Assert.Equal(StoreLoadStatus.Tampered, NewStore(backend, OtherKey).Load().Status);
        }

        // ---- Backends, thread safety, misc --------------------------------------------------

        [Fact]
        public void File_backend_round_trips_and_replaces_atomically()
        {
            string dir = Path.Combine(Path.GetTempPath(), "memward-tests-" + Guid.NewGuid().ToString("N"));
            try
            {
                var backend = new FileSaveBackend(Path.Combine(dir, "nested", "save.bin"));
                Assert.Null(backend.Read());
                backend.Delete(); // missing directory is fine

                SignedStore store = NewStore(backend);
                store.SetString("name", "file");
                store.Save();
                store.SetString("name", "file2");
                store.Save();

                Assert.False(File.Exists(backend.Path + ".tmp"));
                SignedStore loaded = NewStore(new FileSaveBackend(backend.Path));
                Assert.Equal(StoreLoadStatus.Loaded, loaded.Load().Status);
                Assert.Equal("file2", loaded.GetString("name"));

                backend.Delete();
                Assert.Null(backend.Read());
            }
            finally
            {
                if (Directory.Exists(dir))
                {
                    Directory.Delete(dir, recursive: true);
                }
            }
        }

        [Fact]
        public void Concurrent_writers_and_savers_produce_a_loadable_store()
        {
            var backend = new InMemorySaveBackend();
            SignedStore store = NewStore(backend);
            System.Threading.Tasks.Parallel.For(0, 8, t =>
            {
                for (int i = 0; i < 200; i++)
                {
                    store.SetInt32("k" + t + "-" + i, i);
                    if (i % 50 == 0)
                    {
                        store.Save();
                    }
                }
            });
            store.Save();
            SignedStore loaded = NewStore(backend);
            Assert.Equal(StoreLoadStatus.Loaded, loaded.Load().Status);
            Assert.Equal(1600, loaded.Count);
            Assert.Equal(store.Generation, loaded.Generation);
        }

        [Fact]
        public void Detections_can_be_disabled()
        {
            byte[] signedWithAnotherKey = BuildBlob(Encoding.ASCII.GetBytes("fedcba9876543210fedcba9876543210"), "default", 1, 1, _ => { }, 0);
            var backend = new InMemorySaveBackend { Data = signedWithAnotherKey };
            Assert.Equal(StoreLoadStatus.Tampered, NewStore(backend, configure: o => o.ReportDetections = false).Load().Status);
            Assert.Equal(0, _sink.Count);
        }

        [Fact]
        public void Signing_key_does_not_leak_through_ToString()
        {
            Assert.DoesNotContain("0123", Key.ToString(), StringComparison.Ordinal);
            string generated = SigningKey.GenerateBase64();
            Assert.Equal(32, Convert.FromBase64String(generated).Length);
            Assert.NotNull(SigningKey.FromBase64(generated));
        }

        // ---- Helpers that build blobs straight from the documented format -------------------

        private static byte[] BuildBlob(byte[] key, string context, int schema, long generation, Action<BinaryWriter> entries, int count)
        {
            using var body = new MemoryStream();
            using (var w = new BinaryWriter(body, Encoding.UTF8, leaveOpen: true))
            {
                w.Write(Encoding.ASCII.GetBytes("MWST"));
                w.Write((byte)1);
                w.Write(schema);
                w.Write(generation);
                w.Write(count);
                entries(w);
            }

            byte[] bodyBytes = body.ToArray();
            byte[] ctx = Encoding.UTF8.GetBytes(context);
            var message = new byte[ctx.Length + 1 + bodyBytes.Length];
            ctx.CopyTo(message, 0);
            bodyBytes.CopyTo(message, ctx.Length + 1);
            byte[] tag;
            using (var hmac = new HMACSHA256(key))
            {
                tag = hmac.ComputeHash(message);
            }

            var blob = new byte[bodyBytes.Length + tag.Length];
            bodyBytes.CopyTo(blob, 0);
            tag.CopyTo(blob, bodyBytes.Length);
            return blob;
        }

        private static void WriteEntry(BinaryWriter w, string key, byte type, byte[] payload)
        {
            w.Write(key);
            w.Write(type);
            w.Write(payload);
        }
    }
}
