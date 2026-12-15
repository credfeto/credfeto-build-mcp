using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Credfeto.Build.Core.Coverage;
using Credfeto.Build.Node.Server.Detection;

namespace Credfeto.Build.Node.Server.Commands;

// Which packages coverage measures, each as its own row of COVERAGE.md. An install root with workspaces is measured
// one workspace at a time, so no single runner holds the whole repository at once: a workspace runs its own coverage
// script, otherwise its install root's script limited to the workspace's directory (only for Vitest and Jest, the
// runners known to take a path filter). The install root's script also reports the files its configuration covers
// outside every workspace (a shared source directory, build scripts, a patched package), so in a run of everything
// each of its reports is split by directory: a row per workspace and per shared directory, a line hit by any run
// counting as hit, which adds up to what one run of the whole repository reports. One more run of the install root's
// script limited to the shared directories runs the tests kept there. An install root without workspaces runs its own
// script, as before
public static class CoverageTargets
{
    // Tells the runner that a shared directory without tests is no failure; Jest and Vitest both take it
    public const string PASS_WITH_NO_TESTS = "--passWithNoTests";

    public static CoveragePlan Plan(NodeRepository repository, string choice)
    {
        return StringComparer.Ordinal.Equals(x: choice, y: ScriptTargets.ALL)
            ? All(repository)
            : One(repository: repository, choice: choice);
    }

    // The package names and shared directories coverage can be asked for, sorted, after all
    public static IReadOnlyList<string> Choices(NodeRepository repository)
    {
        return
        [
            ScriptTargets.ALL,
            .. repository
                .Packages.Where(package => Measure(repository: repository, package: package) is not null)
                .Select(static package => package.Name)
                .Concat(MeasurableShared(repository).Select(static shared => shared.Directory.RelativeDirectory))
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
                targets.Add(Routed(repository: repository, package: package, target: target));
            }
            else if (!package.IsInstallRoot && !repository.IsCoverageExcluded(package))
            {
                notMeasured.Add(package.Name);
            }
        }

        targets.AddRange(
            repository
                .Packages.Where(static package => package.IsInstallRoot)
                .Select(root => SharedRun(repository: repository, root: root))
                .OfType<CoverageTarget>()
        );

        return new(Targets: targets, NotMeasured: notMeasured, RemovedComponents: []);
    }

    private static CoveragePlan One(NodeRepository repository, string choice)
    {
        NodePackage? package = repository.Packages.FirstOrDefault(candidate =>
            StringComparer.Ordinal.Equals(x: candidate.Name, y: choice)
        );

        if (package is null)
        {
            return OneShared(repository: repository, choice: choice);
        }

        if (Measure(repository: repository, package: package) is not { } target)
        {
            return new(Targets: [], NotMeasured: [], RemovedComponents: []);
        }

        // A workspace's row replaces its install root's row from before workspaces were measured one at a time
        IReadOnlyList<string> removed =
            !package.IsInstallRoot && RootOf(repository: repository, package: package) is { } root ? [root.Name] : [];

        return new(Targets: [target], NotMeasured: [], RemovedComponents: removed);
    }

    // A shared directory alone: its install root's script limited to it, counting only its own lines
    private static CoveragePlan OneShared(NodeRepository repository, string choice)
    {
        SharedTarget? shared = MeasurableShared(repository)
            .FirstOrDefault(candidate =>
                StringComparer.Ordinal.Equals(x: candidate.Directory.RelativeDirectory, y: choice)
            );

        return shared is null
            ? new(Targets: [], NotMeasured: [], RemovedComponents: [])
            : SharedPlan(repository: repository, shared: shared, choice: choice);
    }

    private static CoveragePlan SharedPlan(NodeRepository repository, SharedTarget shared, string choice)
    {
        string directory = InInstallRoot(installRoot: shared.Root.RelativeDirectory, relative: choice);

        return new(
            Targets:
            [
                new(
                    Component: choice,
                    Run: new(Package: shared.Root, Script: shared.Script)
                    {
                        RunnerArguments = [PASS_WITH_NO_TESTS],
                        PathFilter = directory + "/",
                    },
                    ReportPath: CoverageScripts.ReportPath(repository: repository, package: shared.Root)
                )
                {
                    Directory = directory,
                },
            ],
            NotMeasured: [],
            RemovedComponents: []
        );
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
            || ScopedScript(repository: repository, root: root) is not { } script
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

    // In a run of everything, a report of the install root's script is split by directory rather than limited to
    // its workspace, so the shared directories' lines it reports are counted too
    private static CoverageTarget Routed(NodeRepository repository, NodePackage package, CoverageTarget target)
    {
        return target.Directory is null || RootOf(repository: repository, package: package) is not { } root
            ? target
            : target with
            {
                Directory = null,
                Routes = Routes(repository: repository, root: root),
            };
    }

    // The run of the install root's script for its shared directories' own tests, last, so its report stays where the
    // script wrote it. Only the directories the search stopped at are its path filters: a walked directory holds
    // packages, which their own runs measure
    private static CoverageTarget? SharedRun(NodeRepository repository, NodePackage root)
    {
        string[] filters =
        [
            .. repository
                .SharedDirectories.Where(shared =>
                    !shared.Walked && StringComparer.Ordinal.Equals(x: shared.InstallRoot, y: root.RelativeDirectory)
                )
                .Select(shared =>
                    InInstallRoot(installRoot: root.RelativeDirectory, relative: shared.RelativeDirectory) + "/"
                ),
        ];

        if (filters.Length == 0 || ScopedScript(repository: repository, root: root) is not { } script)
        {
            return null;
        }

        return new(
            Component: root.Name,
            Run: new(Package: root, Script: script) { RunnerArguments = [PASS_WITH_NO_TESTS, .. filters] },
            ReportPath: CoverageScripts.ReportPath(repository: repository, package: root)
        )
        {
            Routes = Routes(repository: repository, root: root),
            StepName = script + " " + root.Name + " shared directories",
        };
    }

    // Each workspace measured by this install root's script is its own row; a workspace measured by its own script,
    // or left out, is dropped, since that run counts it or nothing should. Each shared directory is a row named by its
    // path, and the files directly in a walked directory count under that directory's path
    private static IReadOnlyList<CoverageRoute> Routes(NodeRepository repository, NodePackage root)
    {
        IEnumerable<CoverageRoute> shared = repository
            .SharedDirectories.Where(directory =>
                StringComparer.Ordinal.Equals(x: directory.InstallRoot, y: root.RelativeDirectory)
            )
            .Select(directory => new CoverageRoute(
                Directory: InInstallRoot(installRoot: root.RelativeDirectory, relative: directory.RelativeDirectory),
                Component: directory.RelativeDirectory
            ));

        IEnumerable<CoverageRoute> packages = repository
            .Packages.Where(package =>
                !package.IsInstallRoot && Within(installRoot: root, relative: package.RelativeDirectory)
            )
            .Select(package => new CoverageRoute(
                Directory: InInstallRoot(installRoot: root.RelativeDirectory, relative: package.RelativeDirectory),
                Component: StringComparer.Ordinal.Equals(x: package.InstallRoot, y: root.RelativeDirectory)
                && IsScoped(repository: repository, package: package)
                    ? package.Name
                    : null
            ));

        IEnumerable<CoverageRoute> otherRoots = repository
            .InstallRoots.Where(other =>
                !StringComparer.Ordinal.Equals(x: other.RelativeDirectory, y: root.RelativeDirectory)
                && Within(installRoot: root, relative: other.RelativeDirectory)
            )
            .Select(other => new CoverageRoute(
                Directory: InInstallRoot(installRoot: root.RelativeDirectory, relative: other.RelativeDirectory),
                Component: null
            ));

        return [.. shared, .. packages, .. otherRoots];
    }

    private static bool IsScoped(NodeRepository repository, NodePackage package)
    {
        return !repository.IsCoverageExcluded(package)
            && OwnScript(repository: repository, package: package) is null
            && Scoped(repository: repository, package: package) is not null;
    }

    // The shared directories a single run can measure: not walked ones, in an install root whose script can be limited
    private static IEnumerable<SharedTarget> MeasurableShared(NodeRepository repository)
    {
        foreach (NodeSharedDirectory shared in repository.SharedDirectories.Where(static shared => !shared.Walked))
        {
            NodePackage? root = repository.Packages.FirstOrDefault(candidate =>
                candidate.IsInstallRoot
                && StringComparer.Ordinal.Equals(x: candidate.RelativeDirectory, y: shared.InstallRoot)
            );

            if (root is not null && ScopedScript(repository: repository, root: root) is { } script)
            {
                yield return new(Directory: shared, Root: root, Script: script);
            }
        }
    }

    // The install root's coverage script, when its runner is one known to take a path filter
    private static string? ScopedScript(NodeRepository repository, NodePackage root)
    {
        return root.TestRunner is NodeTestRunner.Vitest or NodeTestRunner.Jest
            ? CoverageScripts.For(package: root, overrideScript: repository.CoverageScript)
            : null;
    }

    private static bool Within(NodePackage installRoot, string relative)
    {
        return StringComparer.Ordinal.Equals(x: installRoot.RelativeDirectory, y: NodePackage.ROOT_DIRECTORY)
            || relative.StartsWith(
                value: installRoot.RelativeDirectory + "/",
                comparisonType: StringComparison.Ordinal
            );
    }

    // A repository-relative directory relative to its install root instead, as a runner's reports and path filters
    // take it; the install root itself is "."
    private static string InInstallRoot(string installRoot, string relative)
    {
        if (StringComparer.Ordinal.Equals(x: relative, y: installRoot))
        {
            return NodePackage.ROOT_DIRECTORY;
        }

        return StringComparer.Ordinal.Equals(x: installRoot, y: NodePackage.ROOT_DIRECTORY)
            ? relative
            : relative[(installRoot.Length + 1)..];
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

    [DebuggerDisplay("Directory={Directory.RelativeDirectory}, Root={Root.Name}, Script={Script}")]
    private sealed record SharedTarget(NodeSharedDirectory Directory, NodePackage Root, string Script);
}
