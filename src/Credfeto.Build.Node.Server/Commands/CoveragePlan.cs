using System.Collections.Generic;
using System.Diagnostics;

namespace Credfeto.Build.Node.Server.Commands;

// What a coverage run measures, and the workspace packages it cannot measure (each with why)
[DebuggerDisplay("Targets={Targets.Count}, NotMeasured={NotMeasured.Count}")]
public sealed record CoveragePlan(IReadOnlyList<CoverageTarget> Targets, IReadOnlyList<string> NotMeasured);
