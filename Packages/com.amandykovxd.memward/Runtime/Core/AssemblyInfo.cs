using System.Runtime.CompilerServices;

// The Unity layer and its inspector drawers reuse the masking primitives; the tests and
// benchmarks check them directly. Nothing else should depend on internals.
[assembly: InternalsVisibleTo("MemWard.Unity")]
[assembly: InternalsVisibleTo("MemWard.Unity.Editor")]
[assembly: InternalsVisibleTo("MemWard.Core.Tests")]
[assembly: InternalsVisibleTo("MemWard.Unity.Tests")]
[assembly: InternalsVisibleTo("MemWard.Benchmarks")]
