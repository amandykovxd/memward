#nullable enable
using System;
using System.IO;

namespace MemWard
{
    /// <summary>
    /// Where a <see cref="SignedStore"/> keeps its single signed blob. One backend instance
    /// represents one slot (one file, one PlayerPrefs key, ...).
    /// </summary>
    public interface ISaveBackend
    {
        /// <summary>Returns the stored bytes, or <c>null</c> if nothing has been saved.</summary>
        byte[]? Read();

        /// <summary>Replaces the stored bytes. Implementations should make this as atomic as the medium allows.</summary>
        void Write(byte[] data);

        /// <summary>Removes the stored bytes, if any.</summary>
        void Delete();
    }

    /// <summary>Keeps the blob in memory. Useful for tests and for servers that persist elsewhere. Thread-safe.</summary>
    public sealed class InMemorySaveBackend : ISaveBackend
    {
        private readonly object _gate = new object();
        private byte[]? _data;

        /// <summary>Direct access to the stored bytes (a copy), e.g. for tests that simulate tampering.</summary>
        public byte[]? Data
        {
            get
            {
                lock (_gate)
                {
                    return (byte[]?)_data?.Clone();
                }
            }

            set
            {
                lock (_gate)
                {
                    _data = (byte[]?)value?.Clone();
                }
            }
        }

        /// <inheritdoc />
        public byte[]? Read() => Data;

        /// <inheritdoc />
        public void Write(byte[] data) => Data = data ?? throw new ArgumentNullException(nameof(data));

        /// <inheritdoc />
        public void Delete() => Data = null;
    }

    /// <summary>
    /// Stores the blob in a file. Writes go to <c>path + ".tmp"</c> first, are flushed to disk,
    /// and then replace the target, so a crash mid-save leaves either the old or the new file.
    /// </summary>
    public sealed class FileSaveBackend : ISaveBackend
    {
        /// <summary>Creates a backend for <paramref name="path"/>. The directory is created on first write.</summary>
        public FileSaveBackend(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                throw new ArgumentException("Path must not be empty.", nameof(path));
            }

            Path = System.IO.Path.GetFullPath(path);
        }

        /// <summary>Absolute path of the save file.</summary>
        public string Path { get; }

        /// <inheritdoc />
        public byte[]? Read()
        {
            try
            {
                return File.ReadAllBytes(Path);
            }
            catch (FileNotFoundException)
            {
                return null;
            }
            catch (DirectoryNotFoundException)
            {
                return null;
            }
        }

        /// <inheritdoc />
        public void Write(byte[] data)
        {
            if (data is null)
            {
                throw new ArgumentNullException(nameof(data));
            }

            string? directory = System.IO.Path.GetDirectoryName(Path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            string temp = Path + ".tmp";
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                stream.Write(data, 0, data.Length);
                stream.Flush(flushToDisk: true);
            }

            if (File.Exists(Path))
            {
                File.Replace(temp, Path, destinationBackupFileName: null);
            }
            else
            {
                File.Move(temp, Path);
            }
        }

        /// <inheritdoc />
        public void Delete()
        {
            DeleteIfExists(Path);
            DeleteIfExists(Path + ".tmp");
        }

        private static void DeleteIfExists(string path)
        {
            // File.Delete ignores a missing file but throws for a missing directory.
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }
}
