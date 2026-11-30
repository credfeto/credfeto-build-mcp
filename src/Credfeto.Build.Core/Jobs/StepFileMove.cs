using System.Diagnostics;

namespace Credfeto.Build.Core.Jobs;

// A file a step writes to a place the next step would overwrite, moved where it is read from once the step ends
[DebuggerDisplay("{Source} -> {Destination}")]
public sealed record StepFileMove(string Source, string Destination);
