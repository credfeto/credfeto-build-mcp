using System.Diagnostics;

namespace Credfeto.Build.Core.Coverage;

// One row of a COVERAGE.md table: the percentage and the line counts it came from
[DebuggerDisplay("Name={Name}, Percentage={Percentage}, Covered={Covered}, Coverable={Coverable}")]
public sealed record CoverageRow(string Name, string Percentage, int Covered, int Coverable)
{
    public static CoverageRow Measured(string name, int covered, int coverable)
    {
        return new(
            Name: name,
            Percentage: CoverageMarkdown.OneDecimalPlace(covered: covered, coverable: coverable) + "%",
            Covered: covered,
            Coverable: coverable
        );
    }
}
