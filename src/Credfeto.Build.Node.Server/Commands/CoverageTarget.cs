using System.Diagnostics;
using Credfeto.Build.Core.Jobs;

namespace Credfeto.Build.Node.Server.Commands;

// One package's coverage measurement: the run that measures it, the report its row is read from, and for a run of
// its install root's script limited to its directory, where that script writes its report (moved to ReportPath once
// the run ends, before the next workspace's run overwrites it) and the directory its lines are limited to
[DebuggerDisplay("Component={Component}, ReportPath={ReportPath}, Directory={Directory}")]
public sealed record CoverageTarget(string Component, ScriptRun Run, string ReportPath)
{
    public StepFileMove? Move { get; init; }

    public string? Directory { get; init; }
}
