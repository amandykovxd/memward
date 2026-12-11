using System.Runtime.CompilerServices;

// The inspector drawers encode and decode ProtectedVector3 fields directly; the tests check them.
[assembly: InternalsVisibleTo("MemWard.Unity.Editor")]
[assembly: InternalsVisibleTo("MemWard.Unity.Tests")]
