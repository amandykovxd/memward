# Contributing

Thanks for helping. Issues labelled
[good first issue](https://github.com/amandykovxd/memward/labels/good%20first%20issue) are a good
place to start; [help wanted](https://github.com/amandykovxd/memward/labels/help%20wanted) issues
need something the maintainer cannot easily do alone (for example testing on real Unity versions
and devices).

## Setup

- .NET 10 SDK (`global.json` allows newer feature bands) and the .NET 8 runtime for the core tests.
- Python 3 for `tools/unity_meta.py`.
- Unity is optional. The Unity layer is compiled against stubs in `build/UnityCompileCheck`.
- Optional: a checkout of [anticheat](https://github.com/amandykovxd/anticheat) and Python 3.9+.
  With `MEMWARD_ANTICHEAT_DIR` set to the checkout's absolute path, four reporting tests run
  anticheat's reference receiver, shipper and verifier; without it they are skipped. CI sets
  `MEMWARD_REQUIRE_ANTICHEAT=1`, which turns the skip into a failure.

```sh
dotnet build MemWard.sln
dotnet test MemWard.sln
dotnet format MemWard.sln --verify-no-changes
python3 tools/unity_meta.py check
```

`dotnet test tests/MemWard.Core.Tests` runs the suite on .NET 8 and .NET 10.
Its current xUnit test host targets modern .NET. Classic Mono 6.x does not run
those test targets. Verifying Unity's scripting runtime still requires a separate
Unity test run.

## Rules of thumb

- **Shared sources stay Unity-compatible:** C# 9 (no file-scoped namespaces, records with
  `init`-only setters, or `required`), `netstandard2.1` APIs only, no `UnityEngine` references in
  `Runtime/Core` except behind `#if UNITY_5_3_OR_NEWER`.
- **New files in the package need `.meta` files.** Run `python3 tools/unity_meta.py generate` and
  commit the result; never change an existing GUID.
- **Warnings are errors.** Analyzers, nullable annotations and formatting are enforced in CI.
- **Tests do not sleep.** Use `ManualTimeSource` for anything time-related.
- **The anticheat format is anticheat's.** `MemWard.Reporting` must match anticheat's
  `docs/event-schema.md` and `docs/transport-integration.md` exactly; do not add envelope fields.
  When anticheat changes them, update the pinned commit in `.github/workflows/ci.yml` together
  with the adapter.
- **Be honest in docs.** Do not claim protection the code does not provide, and do not publish
  benchmark numbers you did not measure (state the machine and runtime when you do).
- **Original work only.** Do not copy code, API names or documentation from commercial products.
- If you use the stubs in `build/UnityCompileCheck` for a new Unity API, mirror the real
  signature exactly and keep the body throwing.

## Pull requests

Keep them focused, describe what changed and how you tested it, and add a line to the
`[Unreleased]` section of `CHANGELOG.md`. CI must be green.

By contributing you agree that your contribution is licensed under the MIT license.
