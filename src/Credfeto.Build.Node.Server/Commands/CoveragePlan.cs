using System.Collections.Generic;
using System.Diagnostics;

namespace Credfeto.Build.Node.Server.Commands;

// What a coverage run measures, the workspace packages it cannot measure (each with why), and the rows a
// single-package run removes from COVERAGE.md as it adds its own
[DebuggerDisplay("Targets={Targets.Count}, NotMeasured={NotMeasured.Count}")]
public sealed record CoveragePlan(
    IReadOnlyList<CoverageTarget> Targets,
    IReadOnlyList<string> NotMeasured,
    IReadOnlyList<string> RemovedComponents
);
