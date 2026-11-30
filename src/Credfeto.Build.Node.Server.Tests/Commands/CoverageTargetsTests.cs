using Credfeto.Build.Node.Server.Commands;
using Credfeto.Build.Node.Server.Detection;
using Credfeto.Build.Node.Server.Tests.Helpers;
using FunFair.Test.Common;
using Xunit;

namespace Credfeto.Build.Node.Server.Tests.Commands;

public sealed class CoverageTargetsTests : TestBase
{
    private const string ROOT = "/work/repo";

    [Theory]
    [InlineData("@example/missing")]
    [InlineData(SampleWorkspace.ROOT_NAME)]
    public static void APackageThatIsMissingOrCannotBeMeasuredPlansNothing(string choice)
    {
        NodeRepository repository = SampleWorkspace.Create(ROOT);

        CoveragePlan plan = CoverageTargets.Plan(repository: repository, choice: choice);

        Assert.Empty(plan.Targets);
        Assert.Empty(plan.NotMeasured);
        Assert.Empty(plan.RemovedComponents);
    }
}
