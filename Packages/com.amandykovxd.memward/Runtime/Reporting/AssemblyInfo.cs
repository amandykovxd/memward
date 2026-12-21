using System.Runtime.CompilerServices;

// The tests check the record format against fixed chain seeds, which only the internal
// constructor of AnticheatEventLog accepts.
[assembly: InternalsVisibleTo("MemWard.Reporting.Tests")]
