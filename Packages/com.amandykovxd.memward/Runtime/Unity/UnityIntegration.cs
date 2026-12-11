#nullable enable
using System;
using UnityEngine;

namespace MemWard.Unity
{
    /// <summary>
    /// Stores a <see cref="SignedStore"/> blob as a Base64 string under one PlayerPrefs key.
    /// </summary>
    /// <remarks>
    /// PlayerPrefs lives in the registry (Windows), a plist (macOS/iOS), SharedPreferences (Android)
    /// or IndexedDB (WebGL): all easy for a player to edit, which is exactly why the content is signed.
    /// <see cref="Write"/> calls <c>PlayerPrefs.Save()</c>. Main thread only, like PlayerPrefs itself.
    /// </remarks>
    public sealed class PlayerPrefsSaveBackend : ISaveBackend
    {
        /// <summary>Creates a backend for <paramref name="prefsKey"/>.</summary>
        public PlayerPrefsSaveBackend(string prefsKey)
        {
            if (string.IsNullOrEmpty(prefsKey))
            {
                throw new ArgumentException("PlayerPrefs key must not be empty.", nameof(prefsKey));
            }

            PrefsKey = prefsKey;
        }

        /// <summary>The PlayerPrefs key used.</summary>
        public string PrefsKey { get; }

        /// <inheritdoc />
        public byte[]? Read()
        {
            if (!PlayerPrefs.HasKey(PrefsKey))
            {
                return null;
            }

            string text = PlayerPrefs.GetString(PrefsKey, string.Empty);
            try
            {
                return Convert.FromBase64String(text);
            }
            catch (FormatException)
            {
                // Not Base64 (hand-edited?). Hand the raw bytes over so the store reports it as corrupt.
                return System.Text.Encoding.UTF8.GetBytes(text);
            }
        }

        /// <inheritdoc />
        public void Write(byte[] data)
        {
            if (data is null)
            {
                throw new ArgumentNullException(nameof(data));
            }

            PlayerPrefs.SetString(PrefsKey, Convert.ToBase64String(data));
            PlayerPrefs.Save();
        }

        /// <inheritdoc />
        public void Delete()
        {
            PlayerPrefs.DeleteKey(PrefsKey);
            PlayerPrefs.Save();
        }
    }

    /// <summary>Helpers for binding saves to the current device.</summary>
    public static class UnityDeviceBinding
    {
        /// <summary>
        /// Gets <c>SystemInfo.deviceUniqueIdentifier</c>. Returns false on platforms where Unity reports
        /// it as unsupported. The identifier is not secret, and on some platforms it changes after an
        /// app reinstall or OS reset; see <see cref="SigningKey.DeriveForDevice"/> for consequences.
        /// </summary>
        public static bool TryGetDeviceId(out string deviceId)
        {
            deviceId = SystemInfo.deviceUniqueIdentifier;
            return !string.IsNullOrEmpty(deviceId) && deviceId != SystemInfo.unsupportedIdentifier;
        }

        /// <summary>
        /// Returns <paramref name="baseKey"/> bound to this device, or <paramref name="baseKey"/> itself if
        /// the platform has no device identifier.
        /// </summary>
        public static SigningKey ForThisDevice(SigningKey baseKey)
        {
            if (baseKey is null)
            {
                throw new ArgumentNullException(nameof(baseKey));
            }

            return TryGetDeviceId(out string id) ? baseKey.DeriveForDevice(id) : baseKey;
        }
    }

    /// <summary>A sink that writes each detection to the Unity console as a warning.</summary>
    public sealed class DebugLogSink : IDetectionSink
    {
        /// <inheritdoc />
        public void OnDetection(Detection detection) =>
            Debug.LogWarning("[MemWard] " + detection);
    }
}
