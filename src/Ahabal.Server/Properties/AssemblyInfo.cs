using System.Runtime.CompilerServices;

// The test project asserts on how a finished sync reports itself. That rule — a sync that
// brought nothing back does not report success — was broken twice at two different layers,
// and it is worth pinning where it is decided rather than where it is displayed.
[assembly: InternalsVisibleTo("Ahabal.Core.Tests")]
