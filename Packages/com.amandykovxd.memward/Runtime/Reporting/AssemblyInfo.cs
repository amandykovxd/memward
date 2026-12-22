using System.Runtime.CompilerServices;

// The transports share the checks in AnticheatEndpoint.
[assembly: InternalsVisibleTo("MemWard.Reporting.Http")]
[assembly: InternalsVisibleTo("MemWard.Reporting.UnityWebRequest")]

// The tests check the record format against fixed chain seeds, which only the internal
// constructor of AnticheatEventLog accepts.
[assembly: InternalsVisibleTo("MemWard.Reporting.Tests")]
