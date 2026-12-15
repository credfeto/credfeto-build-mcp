using System.Diagnostics;

namespace Credfeto.Build.Core.Coverage;

// Where a report's lines under a directory (relative to the report's own root, "." for all of it) are counted: the
// component they are reported as, or null to leave them out because another run measures them
[DebuggerDisplay("Directory={Directory}, Component={Component}")]
public sealed record CoverageRoute(string Directory, string? Component);
