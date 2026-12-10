using System.Runtime.CompilerServices;

// The test project asserts on a few internals — year normalisation and the certificate
// subject parser — because their edge cases matter more than their visibility.
[assembly: InternalsVisibleTo("Ahabal.Core.Tests")]
