#nullable enable
using System;
using System.Collections.Generic;

namespace MemWard
{
    /// <summary>Configuration for <see cref="SignedStore"/>.</summary>
    public sealed class SignedStoreOptions
    {
        /// <summary>
        /// Version of your data layout. When a save with a lower version is loaded, the
        /// <see cref="Migrations"/> registered for each intermediate version run in order.
        /// Saves with a higher version are refused with <see cref="StoreLoadStatus.NewerSchema"/>.
        /// Default 1.
        /// </summary>
        public int SchemaVersion { get; set; } = 1;

        /// <summary>
        /// Distinguishes stores that share a key, e.g. "slot1" and "slot2". It is mixed into the MAC
        /// (not stored), so a blob copied from one context does not verify in another. Default "default".
        /// </summary>
        public string Context { get; set; } = "default";

        /// <summary>
        /// Older keys that are still accepted when loading. A blob verified with one of them loads
        /// with <see cref="StoreLoadNotes.LegacyKeyUsed"/> and is re-signed with the current key on the next save.
        /// </summary>
        public IList<SigningKey> PreviousKeys { get; } = new List<SigningKey>();

        /// <summary>Upgrade steps keyed by the version they upgrade from. Missing steps are no-ops.</summary>
        public IList<StoreMigration> Migrations { get; } = new List<StoreMigration>();

        /// <summary>
        /// Optional second location that records the latest saved generation (signed). When set,
        /// loading a save that is older than the anchor fails with <see cref="StoreLoadStatus.RolledBack"/>.
        /// Put it somewhere other than the save itself (another file, PlayerPrefs vs. file, a cloud value);
        /// it only helps if a player who restores an old save does not also restore the anchor.
        /// </summary>
        public ISaveBackend? RollbackAnchor { get; set; }

        /// <summary>Where detections are reported. <c>null</c> means <see cref="DetectionHub.Default"/>.</summary>
        public DetectionHub? DetectionHub { get; set; }

        /// <summary>Whether failed verification is reported as a <see cref="Detection"/>. Default true.</summary>
        public bool ReportDetections { get; set; } = true;

        internal SignedStoreOptions ValidatedCopy()
        {
            if (SchemaVersion < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(SchemaVersion), "Schema version must be at least 1.");
            }

            if (Context is null)
            {
                throw new ArgumentException("Context must not be null.", nameof(Context));
            }

            var seen = new HashSet<int>();
            foreach (StoreMigration migration in Migrations)
            {
                if (migration is null)
                {
                    throw new ArgumentException("Migrations must not contain null.", nameof(Migrations));
                }

                if (!seen.Add(migration.FromVersion))
                {
                    throw new ArgumentException(
                        "More than one migration is registered for version " + migration.FromVersion + ".",
                        nameof(Migrations));
                }
            }

            foreach (SigningKey key in PreviousKeys)
            {
                if (key is null)
                {
                    throw new ArgumentException("PreviousKeys must not contain null.", nameof(PreviousKeys));
                }
            }

            var copy = new SignedStoreOptions
            {
                SchemaVersion = SchemaVersion,
                Context = Context,
                RollbackAnchor = RollbackAnchor,
                DetectionHub = DetectionHub,
                ReportDetections = ReportDetections,
            };
            foreach (SigningKey key in PreviousKeys)
            {
                copy.PreviousKeys.Add(key);
            }

            foreach (StoreMigration migration in Migrations)
            {
                copy.Migrations.Add(migration);
            }

            return copy;
        }
    }

    /// <summary>One schema upgrade step for <see cref="SignedStore"/>.</summary>
    public sealed class StoreMigration
    {
        /// <summary>Creates a step that upgrades data from <paramref name="fromVersion"/> to <c>fromVersion + 1</c>.</summary>
        /// <param name="fromVersion">The schema version the data is in before this step.</param>
        /// <param name="apply">Edits the store in place (rename keys, convert types, fill defaults...).</param>
        public StoreMigration(int fromVersion, Action<SignedStore> apply)
        {
            if (fromVersion < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(fromVersion), "Versions start at 1.");
            }

            FromVersion = fromVersion;
            Apply = apply ?? throw new ArgumentNullException(nameof(apply));
        }

        /// <summary>The version this step upgrades from.</summary>
        public int FromVersion { get; }

        /// <summary>The upgrade action.</summary>
        public Action<SignedStore> Apply { get; }
    }

    /// <summary>Outcome of <see cref="SignedStore.Load"/>.</summary>
    public enum StoreLoadStatus
    {
        /// <summary>A valid save was loaded.</summary>
        Loaded = 0,

        /// <summary>No save exists yet. The store is empty.</summary>
        Empty = 1,

        /// <summary>The save failed authentication. The store is empty; a detection was reported.</summary>
        Tampered = 2,

        /// <summary>The data is not a MemWard save or is truncated. The store is empty.</summary>
        Corrupt = 3,

        /// <summary>The save uses a container format this version cannot read. The store is empty.</summary>
        UnsupportedFormat = 4,

        /// <summary>The save was written with a newer <see cref="SignedStoreOptions.SchemaVersion"/>. The store is empty.</summary>
        NewerSchema = 5,

        /// <summary>The save is authentic but older than the rollback anchor. The store is empty; a detection was reported.</summary>
        RolledBack = 6,
    }

    /// <summary>Additional facts about a load.</summary>
    [Flags]
    public enum StoreLoadNotes
    {
        /// <summary>Nothing to note.</summary>
        None = 0,

        /// <summary>One or more migrations ran. Call <see cref="SignedStore.Save"/> to persist the upgrade.</summary>
        Migrated = 1,

        /// <summary>The save verified with a key from <see cref="SignedStoreOptions.PreviousKeys"/>.</summary>
        LegacyKeyUsed = 2,

        /// <summary>The rollback anchor exists but failed authentication and was ignored; a detection was reported.</summary>
        AnchorInvalid = 4,

        /// <summary>The save is newer than the anchor (e.g. the anchor write failed). The next save updates it.</summary>
        AnchorBehind = 8,
    }

    /// <summary>Result of <see cref="SignedStore.Load"/>.</summary>
    public readonly struct StoreLoadResult : IEquatable<StoreLoadResult>
    {
        internal StoreLoadResult(StoreLoadStatus status, StoreLoadNotes notes, int storedSchemaVersion, long generation)
        {
            Status = status;
            Notes = notes;
            StoredSchemaVersion = storedSchemaVersion;
            Generation = generation;
        }

        /// <summary>Overall outcome.</summary>
        public StoreLoadStatus Status { get; }

        /// <summary>Additional facts.</summary>
        public StoreLoadNotes Notes { get; }

        /// <summary>Schema version found in the save (0 if none could be read).</summary>
        public int StoredSchemaVersion { get; }

        /// <summary>Generation counter found in the save (0 if none could be read).</summary>
        public long Generation { get; }

        /// <summary>True for <see cref="StoreLoadStatus.Loaded"/> and <see cref="StoreLoadStatus.Empty"/>.</summary>
        public bool Succeeded => Status == StoreLoadStatus.Loaded || Status == StoreLoadStatus.Empty;

        /// <inheritdoc />
        public bool Equals(StoreLoadResult other) =>
            Status == other.Status && Notes == other.Notes &&
            StoredSchemaVersion == other.StoredSchemaVersion && Generation == other.Generation;

        /// <inheritdoc />
        public override bool Equals(object? obj) => obj is StoreLoadResult other && Equals(other);

        /// <inheritdoc />
        public override int GetHashCode() =>
            ((int)Status * 397) ^ ((int)Notes * 31) ^ StoredSchemaVersion ^ Generation.GetHashCode();

        /// <summary>Equality operator.</summary>
        public static bool operator ==(StoreLoadResult left, StoreLoadResult right) => left.Equals(right);

        /// <summary>Inequality operator.</summary>
        public static bool operator !=(StoreLoadResult left, StoreLoadResult right) => !left.Equals(right);

        /// <inheritdoc />
        public override string ToString() =>
            $"{Status} (notes: {Notes}, schema {StoredSchemaVersion}, generation {Generation})";
    }
}
