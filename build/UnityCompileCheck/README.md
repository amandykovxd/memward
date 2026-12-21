# Unity compile check

Unity is not available on the CI runners, and redistributing Unity's own assemblies is not
something this project is licensed to do. Instead, `UnityStubs/` contains **hand-written
reference stubs** that declare only the handful of UnityEngine/UnityEditor members MemWard
uses, with the same names and signatures as the real API. Every stub body throws.

The projects here compile the package exactly as Unity's asmdefs split it:

| Project | Unity assembly | Sources | Defines |
|---|---|---|---|
| `Core/` | `MemWard.Core` | `Runtime/Core/**` | `UNITY_5_3_OR_NEWER`, `UNITY_2021_3_OR_NEWER` |
| `Runtime/` | `MemWard.Unity` | `Runtime/Unity/**` | same |
| `Editor/` | `MemWard.Unity.Editor` | `Editor/**` | same + `UNITY_EDITOR` |
| `Samples/` | (imported sample) | `Samples~/**` | same |

`MemWard.Reporting` and `MemWard.Reporting.Http` (`Runtime/Reporting/**`) have no Unity-specific
code and set `noEngineReferences`, so they are compiled only by `src/MemWard.Reporting` and
`src/MemWard.Reporting.Http`, with the same language version and target.

What this proves: the Unity-specific code paths (`#if UNITY_5_3_OR_NEWER`) compile with C# 9,
nullable annotations and the repository's analyzers, against the API surface as the stubs
describe it.

What it does **not** prove: that the stubs match Unity exactly, that the code behaves correctly
inside the editor or a player, or that IL2CPP/AOT builds work. Those need a real Unity project;
see the roadmap in the main README.
