#nullable enable
using System;
using System.IO;
using MemWard.Unity;
using UnityEngine;

namespace MemWard.Samples
{
    /// <summary>
    /// Shows the three MemWard pieces together. See README.md in this folder for scene setup.
    /// Call the public methods from UI buttons.
    /// </summary>
    public sealed class QuickStartExample : MonoBehaviour
    {
        // Replace with your own key: run SigningKey.GenerateBase64() once and paste the result.
        // Anything shipped in the build can be extracted; this only stops casual save editing.
        private const string SaveKeyBase64 = "";

        [SerializeField]
        private ProtectedInt _coins = 100;

        [SerializeField]
        private ProtectedString _playerName = "Player";

        [SerializeField]
        private ProtectedVector3 _checkpoint;

        private SignedStore? _save;
        private IDisposable? _logSubscription;

        /// <summary>Current coin count (decoded on every read).</summary>
        public int Coins => _coins;

        private void Awake()
        {
            // 1. Log every detection (memory tamper, save tamper, speed hack) to the console.
            _logSubscription = DetectionHub.Default.Subscribe(new DebugLogSink());

            // 2. A signed save in PlayerPrefs, bound to this device, with a rollback anchor in a file.
            SigningKey key = UnityDeviceBinding.ForThisDevice(LoadKey());
            var options = new SignedStoreOptions
            {
                SchemaVersion = 1,
                Context = "slot-0",
                RollbackAnchor = new FileSaveBackend(Path.Combine(Application.persistentDataPath, "memward-anchor.bin")),
            };
            _save = new SignedStore(new PlayerPrefsSaveBackend("memward.save.slot-0"), key, options);

            StoreLoadResult result = _save.Load();
            Debug.Log("[MemWard sample] Save load: " + result);
            if (result.Status == StoreLoadStatus.Loaded)
            {
                _coins = _save.GetInt32("coins", _coins);
                _playerName = _save.GetString("name", _playerName.Value ?? "Player");
            }

            // 3. Speed hack detection: add the monitor if the scene does not have one.
            if (GetComponent<SpeedhackMonitor>() == null)
            {
                gameObject.AddComponent<SpeedhackMonitor>();
            }
        }

        private void OnDestroy()
        {
            _logSubscription?.Dispose();
        }

        /// <summary>Hook this to a UI button.</summary>
        public void EarnCoins(int amount)
        {
            _coins += amount; // decoded, added, re-masked with a new key
        }

        /// <summary>Hook this to a UI button.</summary>
        public void SaveGame()
        {
            if (_save is null)
            {
                return;
            }

            _save.SetInt32("coins", _coins);
            _save.SetString("name", _playerName.Value ?? string.Empty);
            _save.Save();
        }

        /// <summary>Remember the player's position as a protected vector.</summary>
        public void SetCheckpoint(Vector3 position)
        {
            _checkpoint = position;
        }

        private static SigningKey LoadKey()
        {
            if (SaveKeyBase64.Length == 0)
            {
                Debug.LogWarning("[MemWard sample] SaveKeyBase64 is empty; using a random key, so saves will not survive a restart.");
                return SigningKey.FromBase64(SigningKey.GenerateBase64());
            }

            return SigningKey.FromBase64(SaveKeyBase64);
        }
    }
}
