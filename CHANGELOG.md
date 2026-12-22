# Changelog

All notable changes to this project are documented here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the project aims to follow
[Semantic Versioning](https://semver.org/) once released.

## [Unreleased]

### Added
- Protected value types `ProtectedInt`, `ProtectedLong`, `ProtectedFloat`, `ProtectedDouble`,
  `ProtectedBool`, `ProtectedString` (core) and `ProtectedVector3` (Unity): masked storage with
  a per-instance random key, a checksum, a fresh key on every write, and `ValueTamper` detection.
- `DetectionHub`, `IDetectionSink`, `Detection` (with dependency-free JSON) and
  `BufferedDetectionReporter` as an optional reporting hook.
- `SignedStore`: HMAC-SHA256 signed key/value store with a versioned binary format, per-context
  MAC, constant-time tag comparison, schema migrations, key rotation, device-bound keys and an
  optional signed rollback anchor. In-memory, file and PlayerPrefs backends.
- `SpeedhackDetector` and the `SpeedhackMonitor` MonoBehaviour: clock-ratio speedhack detection
  that tolerates hitches, suspend/backgrounding, wall-clock steps and NTP slew.
- `SpeedhackDetector.AddServerTime` (and the same on `SpeedhackMonitor`): checks the monotonic
  clock against trusted server timestamps, with latency bounds and a least-delayed-sample filter,
  so hacks that scale every local clock can be detected (#10). Speedhack detections now carry a
  `reference` entry (`wall` or `server`).
- Test helpers in `MemWard.Testing`: `RecordingSink`, `ManualTimeSource`, `TamperSimulator`.
- UPM package `com.amandykovxd.memward` with asmdefs, `.meta` files, inspector drawers for all
  protected types and a Quick Start sample.
- CI on Linux, Windows and macOS; the Unity layer is compiled against hand-written API stubs.
- Optional `MemWard.Reporting` assembly for the [anticheat](https://github.com/amandykovxd/anticheat)
  telemetry format (#11): `AnticheatEventLog` turns detections into hash-chained schema 5 events,
  `AnticheatReceiverClient` sends them to an anticheat receiver (protocol 1: sessions, ordered
  batches, heartbeats, byte-identical retries, new sessions after the receiver ends one) through a
  pluggable `IAnticheatTransport`, and `AnticheatJsonlWriter` writes them as a JSONL log for
  anticheat's verifier and shipper. `MemWard.Reporting.Http` adds an `HttpClient` transport. CI
  checks the output against anticheat's reference receiver, shipper and verifier.
- Optional `MemWard.Reporting.UnityWebRequest` assembly: a transport for WebGL players, where
  `HttpClient` does not work. The README says what the server needs for a browser and why the
  receiver's token must not be in such a build. Tested against a fake `UnityWebRequest` only (#4).

### Changed
- Run the core test project on both .NET 8 and .NET 10 (#9).

### Fixed
- `HttpClientAnticheatTransport` no longer follows redirects. A redirect could take the records, and
  probably also the endpoint token in some Unity players, to whatever host it named.
- `BufferedDetectionReporter.FlushAsync` and overlapping `AnticheatReceiverClient` calls no longer
  need a thread pool. WebGL players have none, so a flush would have stopped there after its first
  batch, and the client would have hung.

### Known limitations
- The Unity layer has not been run inside the Unity editor, a player or IL2CPP (#4).
- No benchmarks yet (#5).
- `MemWard.Reporting.Http` needs the .NET Standard 2.1 API compatibility level and does not work in
  WebGL players; use `MemWard.Reporting.UnityWebRequest` there.

[Unreleased]: https://github.com/amandykovxd/memward/commits/main
