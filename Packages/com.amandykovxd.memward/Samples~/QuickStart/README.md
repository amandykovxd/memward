# Quick Start sample

Import it from **Window > Package Manager > MemWard > Samples > Quick Start**.

## Scene setup (no assets needed)

1. Create an empty scene and an empty GameObject named `MemWard Demo`.
2. Add the `QuickStartExample` component. It adds a `SpeedhackMonitor` to the same object
   at runtime if you have not added one yourself.
3. Optional UI: add a Canvas with two Buttons. Wire one to `QuickStartExample.EarnCoins`
   (argument `10`) and the other to `QuickStartExample.SaveGame`.
4. Enter Play mode. Detections are logged to the Console as `[MemWard] ...` warnings.

## Things to try

- **Memory edit:** open the process in a memory scanner and search for the coin count.
  The plain number is not in memory. If you find and change the masked field, the next
  read logs a `ValueTamper` warning.
- **Save edit:** save, quit, change the PlayerPrefs value (`memward.save.slot-0`), and
  restart. The load result is `Tampered` and the store starts empty.
- **Rollback:** save twice, then restore the first PlayerPrefs value. The load result is
  `RolledBack`, because the anchor file in `Application.persistentDataPath` records the
  newer generation.
- **Speed hack:** a timer speed hack logs a `SpeedHack` warning after about 10 seconds
  (two 5-second windows).

Before shipping anything based on this, set `SaveKeyBase64` to a key from
`SigningKey.GenerateBase64()`. With the empty placeholder, the sample uses a random key
per launch, so saves never load.
