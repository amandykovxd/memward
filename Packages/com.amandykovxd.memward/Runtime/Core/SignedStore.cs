#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace MemWard
{
    /// <summary>
    /// A tamper-evident key/value store. The whole store is serialized into one canonical blob and
    /// authenticated with HMAC-SHA256, so editing a value, reordering or splicing entries, swapping
    /// values between keys, truncating the file or copying it between contexts all fail verification.
    /// </summary>
    /// <remarks>
    /// <para>Thread-safe: every member takes an internal lock.</para>
    /// <para>
    /// Values are plain in memory once loaded. Copy values that matter into protected types
    /// (e.g. <see cref="ProtectedInt"/>) if you also care about memory scanners.
    /// </para>
    /// <para>
    /// Binary format v1 (little-endian): <c>"MWST"</c>, format version byte (1), int32 schema version,
    /// int64 generation, int32 entry count, then entries sorted by ordinal key: length-prefixed UTF-8 key,
    /// type byte, payload; finally a 32-byte HMAC-SHA256 tag over
    /// <c>UTF8(context) || 0x00 || everything before the tag</c>.
    /// </para>
    /// </remarks>
    public sealed class SignedStore
    {
        internal const int TagLength = 32;
        internal const byte FormatVersion = 1;
        internal const int HeaderLength = 4 + 1 + 4 + 8 + 4;
        private const int AnchorBodyLength = 4 + 1 + 8;
        private const string SourceName = nameof(SignedStore);

        private static readonly byte[] StoreMagic = { (byte)'M', (byte)'W', (byte)'S', (byte)'T' };
        private static readonly byte[] AnchorMagic = { (byte)'M', (byte)'W', (byte)'R', (byte)'A' };
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        private readonly object _gate = new object();
        private readonly ISaveBackend _backend;
        private readonly SigningKey _key;
        private readonly SignedStoreOptions _options;
        private readonly byte[] _contextPrefix;
        private readonly SortedDictionary<string, object> _entries =
            new SortedDictionary<string, object>(StringComparer.Ordinal);

        private long _generation;
        private bool _dirty;

        /// <summary>
        /// Creates a store. The options are validated and copied, so later changes to them have no
        /// effect. Nothing is read until <see cref="Load"/> is called.
        /// </summary>
        public SignedStore(ISaveBackend backend, SigningKey key, SignedStoreOptions? options = null)
        {
            _backend = backend ?? throw new ArgumentNullException(nameof(backend));
            _key = key ?? throw new ArgumentNullException(nameof(key));
            _options = (options ?? new SignedStoreOptions()).ValidatedCopy();
            byte[] context = StrictUtf8.GetBytes(_options.Context);
            _contextPrefix = new byte[context.Length + 1];
            Buffer.BlockCopy(context, 0, _contextPrefix, 0, context.Length);
        }

        private enum ValueType : byte
        {
            Int32 = 1,
            Int64 = 2,
            Single = 3,
            Double = 4,
            Boolean = 5,
            String = 6,
            Bytes = 7,
        }

        /// <summary>Number of saves performed on this data, as read from the last load or save.</summary>
        public long Generation
        {
            get
            {
                lock (_gate)
                {
                    return _generation;
                }
            }
        }

        /// <summary>True if the store changed since the last <see cref="Load"/> or <see cref="Save"/>.</summary>
        public bool IsDirty
        {
            get
            {
                lock (_gate)
                {
                    return _dirty;
                }
            }
        }

        /// <summary>Number of entries.</summary>
        public int Count
        {
            get
            {
                lock (_gate)
                {
                    return _entries.Count;
                }
            }
        }

        /// <summary>A snapshot of the keys in ordinal order.</summary>
        public IReadOnlyList<string> Keys
        {
            get
            {
                lock (_gate)
                {
                    return new List<string>(_entries.Keys);
                }
            }
        }

        /// <summary>
        /// Replaces the in-memory contents with the saved blob, verifying it first. On any status
        /// other than <see cref="StoreLoadStatus.Loaded"/> the store is left empty. Load never writes
        /// to the backend; call <see cref="Save"/> to persist migrations or to start over.
        /// </summary>
        public StoreLoadResult Load()
        {
            byte[]? blob = _backend.Read();
            byte[]? anchorBlob = _options.RollbackAnchor?.Read();
            var detections = new List<Detection>(2);
            StoreLoadResult result;
            lock (_gate)
            {
                result = LoadLocked(blob, anchorBlob, detections);
            }

            if (_options.ReportDetections)
            {
                DetectionHub hub = _options.DetectionHub ?? DetectionHub.Default;
                foreach (Detection detection in detections)
                {
                    hub.Report(detection);
                }
            }

            return result;
        }

        /// <summary>
        /// Increments <see cref="Generation"/>, signs the contents and writes them to the backend,
        /// then updates the rollback anchor if one is configured.
        /// </summary>
        public void Save()
        {
            byte[] blob;
            byte[]? anchor = null;
            lock (_gate)
            {
                long next = checked(_generation + 1);
                blob = Serialize(next);
                if (_options.RollbackAnchor != null)
                {
                    anchor = SerializeAnchor(next);
                }

                // Write while holding the lock so concurrent saves cannot reach the backend out of order.
                _backend.Write(blob);
                _options.RollbackAnchor?.Write(anchor!);
                _generation = next;
                _dirty = false;
            }
        }

        /// <summary>Removes all entries (in memory only until the next <see cref="Save"/>).</summary>
        public void Clear()
        {
            lock (_gate)
            {
                _dirty |= _entries.Count > 0;
                _entries.Clear();
            }
        }

        /// <summary>True if <paramref name="key"/> exists, whatever its type.</summary>
        public bool ContainsKey(string key)
        {
            ValidateKey(key);
            lock (_gate)
            {
                return _entries.ContainsKey(key);
            }
        }

        /// <summary>Removes <paramref name="key"/>. Returns false if it did not exist.</summary>
        public bool Remove(string key)
        {
            ValidateKey(key);
            lock (_gate)
            {
                bool removed = _entries.Remove(key);
                _dirty |= removed;
                return removed;
            }
        }

        /// <summary>Stores an <see cref="int"/>, replacing any existing value of any type.</summary>
        public void SetInt32(string key, int value) => SetObject(key, value);

        /// <summary>Stores a <see cref="long"/>, replacing any existing value of any type.</summary>
        public void SetInt64(string key, long value) => SetObject(key, value);

        /// <summary>Stores a <see cref="float"/>, replacing any existing value of any type.</summary>
        public void SetSingle(string key, float value) => SetObject(key, value);

        /// <summary>Stores a <see cref="double"/>, replacing any existing value of any type.</summary>
        public void SetDouble(string key, double value) => SetObject(key, value);

        /// <summary>Stores a <see cref="bool"/>, replacing any existing value of any type.</summary>
        public void SetBoolean(string key, bool value) => SetObject(key, value);

        /// <summary>Stores a string, replacing any existing value of any type.</summary>
        public void SetString(string key, string value) =>
            SetObject(key, value ?? throw new ArgumentNullException(nameof(value)));

        /// <summary>Stores a copy of a byte array, replacing any existing value of any type.</summary>
        public void SetBytes(string key, byte[] value) =>
            SetObject(key, (byte[])(value ?? throw new ArgumentNullException(nameof(value))).Clone());

        /// <summary>Gets an <see cref="int"/>; false if missing or stored as another type.</summary>
        public bool TryGetInt32(string key, out int value) => TryGet(key, out value);

        /// <summary>Gets a <see cref="long"/>; false if missing or stored as another type.</summary>
        public bool TryGetInt64(string key, out long value) => TryGet(key, out value);

        /// <summary>Gets a <see cref="float"/>; false if missing or stored as another type.</summary>
        public bool TryGetSingle(string key, out float value) => TryGet(key, out value);

        /// <summary>Gets a <see cref="double"/>; false if missing or stored as another type.</summary>
        public bool TryGetDouble(string key, out double value) => TryGet(key, out value);

        /// <summary>Gets a <see cref="bool"/>; false if missing or stored as another type.</summary>
        public bool TryGetBoolean(string key, out bool value) => TryGet(key, out value);

        /// <summary>Gets a string; false if missing or stored as another type.</summary>
        public bool TryGetString(string key, out string value)
        {
            bool found = TryGet(key, out string? s);
            value = s ?? string.Empty;
            return found;
        }

        /// <summary>Gets a copy of a byte array; false if missing or stored as another type.</summary>
        public bool TryGetBytes(string key, out byte[] value)
        {
            bool found = TryGet(key, out byte[]? bytes);
            value = bytes is null ? Array.Empty<byte>() : (byte[])bytes.Clone();
            return found;
        }

        /// <summary>Gets an <see cref="int"/>, or <paramref name="defaultValue"/>.</summary>
        public int GetInt32(string key, int defaultValue = 0) => TryGetInt32(key, out int v) ? v : defaultValue;

        /// <summary>Gets a <see cref="long"/>, or <paramref name="defaultValue"/>.</summary>
        public long GetInt64(string key, long defaultValue = 0) => TryGetInt64(key, out long v) ? v : defaultValue;

        /// <summary>Gets a <see cref="float"/>, or <paramref name="defaultValue"/>.</summary>
        public float GetSingle(string key, float defaultValue = 0f) => TryGetSingle(key, out float v) ? v : defaultValue;

        /// <summary>Gets a <see cref="double"/>, or <paramref name="defaultValue"/>.</summary>
        public double GetDouble(string key, double defaultValue = 0d) => TryGetDouble(key, out double v) ? v : defaultValue;

        /// <summary>Gets a <see cref="bool"/>, or <paramref name="defaultValue"/>.</summary>
        public bool GetBoolean(string key, bool defaultValue = false) => TryGetBoolean(key, out bool v) ? v : defaultValue;

        /// <summary>Gets a string, or <paramref name="defaultValue"/>.</summary>
        public string GetString(string key, string defaultValue = "") => TryGetString(key, out string v) ? v : defaultValue;

        private static void ValidateKey(string key)
        {
            if (string.IsNullOrEmpty(key))
            {
                throw new ArgumentException("Key must not be null or empty.", nameof(key));
            }
        }

        private void SetObject(string key, object value)
        {
            ValidateKey(key);
            lock (_gate)
            {
                _entries[key] = value;
                _dirty = true;
            }
        }

        private bool TryGet<T>(string key, out T value)
        {
            ValidateKey(key);
            lock (_gate)
            {
                if (_entries.TryGetValue(key, out object? boxed) && boxed is T typed)
                {
                    value = typed;
                    return true;
                }
            }

            value = default!;
            return false;
        }

        private StoreLoadResult LoadLocked(byte[]? blob, byte[]? anchorBlob, List<Detection> detections)
        {
            _entries.Clear();
            _dirty = false;
            _generation = 0;
            var notes = StoreLoadNotes.None;

            long anchorGeneration = 0;
            bool anchorValid = false;
            if (anchorBlob != null)
            {
                if (TryReadAnchor(anchorBlob, out anchorGeneration))
                {
                    anchorValid = true;
                }
                else
                {
                    notes |= StoreLoadNotes.AnchorInvalid;
                    detections.Add(MakeDetection(
                        DetectionKind.SaveTamper,
                        "Rollback anchor failed authentication and was ignored.",
                        null));
                }
            }

            // Whatever happens below, the next save must be newer than anything the anchor has seen.
            _generation = anchorValid ? anchorGeneration : 0;

            if (blob is null)
            {
                return new StoreLoadResult(StoreLoadStatus.Empty, notes, 0, 0);
            }

            if (blob.Length < HeaderLength + TagLength || !StartsWith(blob, StoreMagic))
            {
                return new StoreLoadResult(StoreLoadStatus.Corrupt, notes, 0, 0);
            }

            if (blob[4] != FormatVersion)
            {
                return new StoreLoadResult(StoreLoadStatus.UnsupportedFormat, notes, 0, 0);
            }

            int bodyLength = blob.Length - TagLength;
            if (VerifyTag(_key, blob, bodyLength))
            {
                // verified with the current key
            }
            else if (VerifyWithPreviousKeys(blob, bodyLength))
            {
                notes |= StoreLoadNotes.LegacyKeyUsed;
            }
            else
            {
                detections.Add(MakeDetection(
                    DetectionKind.SaveTamper,
                    "Save data failed HMAC verification.",
                    null));
                return new StoreLoadResult(StoreLoadStatus.Tampered, notes, 0, 0);
            }

            int schema = BitConverter.ToInt32(ToLittleEndian(blob, 5, 4), 0);
            long generation = BitConverter.ToInt64(ToLittleEndian(blob, 9, 8), 0);

            if (anchorValid && generation < anchorGeneration)
            {
                var data = new Dictionary<string, string>(2, StringComparer.Ordinal)
                {
                    ["saveGeneration"] = generation.ToString(CultureInfo.InvariantCulture),
                    ["anchorGeneration"] = anchorGeneration.ToString(CultureInfo.InvariantCulture),
                };
                detections.Add(MakeDetection(
                    DetectionKind.SaveRollback,
                    "Save is older than the last generation recorded by the rollback anchor.",
                    data));
                return new StoreLoadResult(StoreLoadStatus.RolledBack, notes, schema, generation);
            }

            if (anchorValid && generation > anchorGeneration)
            {
                notes |= StoreLoadNotes.AnchorBehind;
            }

            if (schema > _options.SchemaVersion)
            {
                return new StoreLoadResult(StoreLoadStatus.NewerSchema, notes, schema, generation);
            }

            if (!TryParseEntries(blob, bodyLength, _entries))
            {
                _entries.Clear();
                return new StoreLoadResult(StoreLoadStatus.Corrupt, notes, schema, generation);
            }

            _generation = Math.Max(generation, _generation);

            if (schema < _options.SchemaVersion)
            {
                RunMigrations(schema);
                notes |= StoreLoadNotes.Migrated;
                _dirty = true;
            }

            return new StoreLoadResult(StoreLoadStatus.Loaded, notes, schema, generation);
        }

        private void RunMigrations(int fromSchema)
        {
            for (int version = fromSchema; version < _options.SchemaVersion; version++)
            {
                foreach (StoreMigration migration in _options.Migrations)
                {
                    if (migration.FromVersion == version)
                    {
                        // The lock is re-entrant, so the migration can use the public API.
                        try
                        {
                            migration.Apply(this);
                        }
                        catch
                        {
                            _entries.Clear();
                            _dirty = false;
                            throw;
                        }

                        break;
                    }
                }
            }
        }

        private bool VerifyWithPreviousKeys(byte[] blob, int bodyLength)
        {
            foreach (SigningKey key in _options.PreviousKeys)
            {
                if (VerifyTag(key, blob, bodyLength))
                {
                    return true;
                }
            }

            return false;
        }

        private bool VerifyTag(SigningKey key, byte[] blob, int bodyLength)
        {
            byte[] expected = ComputeTag(key, blob, bodyLength);
            return ConstantTime.BytesEqual(expected, 0, blob, bodyLength, TagLength);
        }

        private byte[] ComputeTag(SigningKey key, byte[] body, int bodyLength)
        {
            var message = new byte[_contextPrefix.Length + bodyLength];
            Buffer.BlockCopy(_contextPrefix, 0, message, 0, _contextPrefix.Length);
            Buffer.BlockCopy(body, 0, message, _contextPrefix.Length, bodyLength);
            return key.ComputeMac(message, 0, message.Length);
        }

        private byte[] Serialize(long generation)
        {
            using (var stream = new MemoryStream())
            {
                using (var writer = new BinaryWriter(stream, StrictUtf8, leaveOpen: true))
                {
                    writer.Write(StoreMagic);
                    writer.Write(FormatVersion);
                    writer.Write(_options.SchemaVersion);
                    writer.Write(generation);
                    writer.Write(_entries.Count);
                    foreach (KeyValuePair<string, object> entry in _entries)
                    {
                        writer.Write(entry.Key);
                        WriteValue(writer, entry.Value);
                    }
                }

                byte[] body = stream.ToArray();
                byte[] tag = ComputeTag(_key, body, body.Length);
                var blob = new byte[body.Length + TagLength];
                Buffer.BlockCopy(body, 0, blob, 0, body.Length);
                Buffer.BlockCopy(tag, 0, blob, body.Length, TagLength);
                return blob;
            }
        }

        private static void WriteValue(BinaryWriter writer, object value)
        {
            switch (value)
            {
                case int i:
                    writer.Write((byte)ValueType.Int32);
                    writer.Write(i);
                    break;
                case long l:
                    writer.Write((byte)ValueType.Int64);
                    writer.Write(l);
                    break;
                case float f:
                    writer.Write((byte)ValueType.Single);
                    writer.Write(BitConverter.SingleToInt32Bits(f));
                    break;
                case double d:
                    writer.Write((byte)ValueType.Double);
                    writer.Write(BitConverter.DoubleToInt64Bits(d));
                    break;
                case bool b:
                    writer.Write((byte)ValueType.Boolean);
                    writer.Write(b ? (byte)1 : (byte)0);
                    break;
                case string s:
                    writer.Write((byte)ValueType.String);
                    writer.Write(s);
                    break;
                case byte[] bytes:
                    writer.Write((byte)ValueType.Bytes);
                    writer.Write(bytes.Length);
                    writer.Write(bytes);
                    break;
                default:
                    throw new InvalidOperationException("Unsupported value type " + value.GetType() + ".");
            }
        }

        private static bool TryParseEntries(byte[] blob, int bodyLength, SortedDictionary<string, object> into)
        {
            try
            {
                using (var stream = new MemoryStream(blob, 0, bodyLength, writable: false))
                using (var reader = new BinaryReader(stream, StrictUtf8))
                {
                    stream.Position = HeaderLength - 4;
                    int count = reader.ReadInt32();
                    // Every entry needs at least a 1-byte key length, 1 key byte, a type byte and a 1-byte payload.
                    if (count < 0 || count > (bodyLength - HeaderLength) / 4)
                    {
                        return false;
                    }

                    string? previous = null;
                    for (int i = 0; i < count; i++)
                    {
                        string key = reader.ReadString();
                        if (key.Length == 0 ||
                            (previous != null && string.CompareOrdinal(previous, key) >= 0))
                        {
                            return false; // not canonical: empty, duplicate or out of order
                        }

                        if (!TryReadValue(reader, stream, out object? value))
                        {
                            return false;
                        }

                        into.Add(key, value!);
                        previous = key;
                    }

                    return stream.Position == bodyLength;
                }
            }
            catch (EndOfStreamException)
            {
                return false;
            }
            catch (IOException)
            {
                return false;
            }
            catch (DecoderFallbackException)
            {
                return false;
            }
        }

        private static bool TryReadValue(BinaryReader reader, MemoryStream stream, out object? value)
        {
            value = null;
            switch ((ValueType)reader.ReadByte())
            {
                case ValueType.Int32:
                    value = reader.ReadInt32();
                    return true;
                case ValueType.Int64:
                    value = reader.ReadInt64();
                    return true;
                case ValueType.Single:
                    value = BitConverter.Int32BitsToSingle(reader.ReadInt32());
                    return true;
                case ValueType.Double:
                    value = BitConverter.Int64BitsToDouble(reader.ReadInt64());
                    return true;
                case ValueType.Boolean:
                    byte b = reader.ReadByte();
                    if (b > 1)
                    {
                        return false;
                    }

                    value = b == 1;
                    return true;
                case ValueType.String:
                    value = reader.ReadString();
                    return true;
                case ValueType.Bytes:
                    int length = reader.ReadInt32();
                    if (length < 0 || length > stream.Length - stream.Position)
                    {
                        return false;
                    }

                    value = reader.ReadBytes(length);
                    return true;
                default:
                    return false;
            }
        }

        private byte[] SerializeAnchor(long generation)
        {
            var body = new byte[AnchorBodyLength];
            Buffer.BlockCopy(AnchorMagic, 0, body, 0, 4);
            body[4] = FormatVersion;
            Buffer.BlockCopy(ToLittleEndian(BitConverter.GetBytes(generation), 0, 8), 0, body, 5, 8);
            byte[] tag = ComputeTag(_key, body, body.Length);
            var blob = new byte[AnchorBodyLength + TagLength];
            Buffer.BlockCopy(body, 0, blob, 0, AnchorBodyLength);
            Buffer.BlockCopy(tag, 0, blob, AnchorBodyLength, TagLength);
            return blob;
        }

        private bool TryReadAnchor(byte[] blob, out long generation)
        {
            generation = 0;
            if (blob.Length != AnchorBodyLength + TagLength || !StartsWith(blob, AnchorMagic) || blob[4] != FormatVersion)
            {
                return false;
            }

            bool valid = VerifyTag(_key, blob, AnchorBodyLength) || VerifyWithPreviousKeys(blob, AnchorBodyLength);
            if (!valid)
            {
                return false;
            }

            generation = BitConverter.ToInt64(ToLittleEndian(blob, 5, 8), 0);
            return generation >= 0;
        }

        private Detection MakeDetection(DetectionKind kind, string message, IReadOnlyDictionary<string, string>? data)
        {
            Dictionary<string, string> merged = data is null
                ? new Dictionary<string, string>(1, StringComparer.Ordinal)
                : new Dictionary<string, string>((IDictionary<string, string>)data, StringComparer.Ordinal);
            merged["context"] = _options.Context;
            return new Detection(kind, SourceName, message, DateTime.UtcNow, merged);
        }

        private static bool StartsWith(byte[] data, byte[] prefix)
        {
            if (data.Length < prefix.Length)
            {
                return false;
            }

            for (int i = 0; i < prefix.Length; i++)
            {
                if (data[i] != prefix[i])
                {
                    return false;
                }
            }

            return true;
        }

        // BinaryWriter/Reader are little-endian everywhere; BitConverter follows the CPU, so the
        // header fields we read with BitConverter go through this helper.
        private static byte[] ToLittleEndian(byte[] source, int offset, int count)
        {
            var copy = new byte[count];
            Buffer.BlockCopy(source, offset, copy, 0, count);
            if (!BitConverter.IsLittleEndian)
            {
                Array.Reverse(copy);
            }

            return copy;
        }
    }
}
