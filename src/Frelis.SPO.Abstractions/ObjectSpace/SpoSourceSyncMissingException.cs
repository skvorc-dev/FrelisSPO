namespace Frelis.SPO.Abstractions.ObjectSpace;

// Thrown by the sync members a source leaves out; the library turns it into SPO1324 (card P1.F5b.11).
internal sealed class SpoSourceSyncMissingException : NotSupportedException;
