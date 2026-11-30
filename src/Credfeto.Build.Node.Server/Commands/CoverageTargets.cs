using System;
using System.Collections.Generic;
using System.Linq;
using Credfeto.Build.Node.Server.Detection;

namespace Credfeto.Build.Node.Server.Commands;

// Which packages coverage measures, each as its own row of COVERAGE.md. An install root with workspaces is measured
// one workspace at a time, so each gets its own figure and no single runner holds the whole repository at once: a
// workspace runs its own coverage script, otherwise its install root's script limited to the workspace's directory
// (only for Vitest and Jest, the runners known to take a path filter). The install root's own row is replaced by its
// workspaces' rows. An install root without workspaces runs its own script, as before
public static class CoverageTargets
{
    public static CoveragePlan Plan(NodeRepository repository, string choice)
    {
        return StringComparer.Ordinal.Equals(x: choice, y: ScriptTargets.ALL)
            ? All(repository)
            : One(repository: repository, choice: choice);
    }

    // The package names coverage can be asked for, sorted, after all
    public static IReadOnlyList<string> Choices(NodeRepository repository)
    {
        return
        [
            ScriptTargets.ALL,
            .. repository
                .Packages.Where(package => Measure(repository: repository, package: package) is not null)
                .Select(static package => package.Name)
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal),
        ];
    }

    public static CoverageTarget? Measure(NodeRepository repository, NodePackage package)
    {
        if (package.IsInstallRoot)
        {
            return HasWorkspaces(repository: repository, root: package)
                ? null
                : OwnScript(repository: repository, package: package);
        }

        return repository.IsCoverageExcluded(package)
            ? null
            : OwnScript(repository: repository, package: package) ?? Scoped(repository: repository, package: package);
    }

    private static CoveragePlan All(NodeRepository repository)
    {
        List<CoverageTarget> targets = [];
        List<string> notMeasured = [];

        foreach (NodePackage package in repository.Packages)
        {
            if (Measure(repository: repository, package: package) is { } target)
            {
                targets.Add(target);
            }
            else if (!package.IsInstallRoot && !repository.IsCoverageExcluded(package))
            {
                notMeasured.Add(package.Name);
            }
        }

        return new(Targets: targets, NotMeasured: notMeasured, RemovedComponents: []);
    }

    private static CoveragePlan One(NodeRepository repository, string choice)
    {
        NodePackage? package = repository.Packages.FirstOrDefault(candidate =>
            StringComparer.Ordinal.Equals(x: candidate.Name, y: choice)
        );

        if (package is null || Measure(repository: repository, package: package) is not { } target)
        {
            return new(Targets: [], NotMeasured: [], RemovedComponents: []);
        }

        // A workspace's row replaces its install root's row from before workspaces were measured one at a time
        IReadOnlyList<string> removed =
            !package.IsInstallRoot && RootOf(repository: repository, package: package) is { } root ? [root.Name] : [];

        return new(Targets: [target], NotMeasured: [], RemovedComponents: removed);
    }

    private static CoverageTarget? OwnScript(NodeRepository repository, NodePackage package)
    {
        return CoverageScripts.For(package: package, overrideScript: repository.CoverageScript) is { } script
            ? new(
                Component: package.Name,
                Run: new(Package: package, Script: script),
                ReportPath: CoverageScripts.ReportPath(repository: repository, package: package)
            )
            : null;
    }

    // The install root's script writes its report in the install root, where the next workspace's run would overwrite
    // it, so it is moved to where the workspace's own script would have written it
    private static CoverageTarget? Scoped(NodeRepository repository, NodePackage package)
    {
        if (
            RootOf(repository: repository, package: package) is not { } root
            || root.TestRunner is not (NodeTestRunner.Vitest or NodeTestRunner.Jest)
            || CoverageScripts.For(package: root, overrideScript: repository.CoverageScript) is not { } script
        )
        {
            return null;
        }

        string directory = NpmCommands.DirectoryInInstallRoot(package);
        string reportPath = CoverageScripts.ReportPath(repository: repository, package: package);

        return new(
            Component: package.Name,
            Run: new(Package: root, Script: script) { PathFilter = directory },
            ReportPath: reportPath
        )
        {
            Move = new(
                Source: CoverageScripts.ReportPath(repository: repository, package: root),
                Destination: reportPath
            ),
            Directory = directory,
        };
    }

    private static NodePackage? RootOf(NodeRepository repository, NodePackage package)
    {
        return repository.Packages.FirstOrDefault(candidate =>
            candidate.IsInstallRoot
            && StringComparer.Ordinal.Equals(x: candidate.RelativeDirectory, y: package.InstallRoot)
        );
    }

    private static bool HasWorkspaces(NodeRepository repository, NodePackage root)
    {
        return repository.Packages.Any(package =>
            !package.IsInstallRoot && StringComparer.Ordinal.Equals(x: package.InstallRoot, y: root.RelativeDirectory)
        );
    }
}
