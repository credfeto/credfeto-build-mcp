using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Credfeto.Build.Core.Coverage;
using Credfeto.Build.Core.Jobs;
using Credfeto.Build.Node.Server.Commands;
using Credfeto.Build.Node.Server.Detection;
using Credfeto.Build.Node.Server.Testing;
using Credfeto.Build.Server.Tools;
using Credfeto.Build.Server.Tools.Exceptions;

namespace Credfeto.Build.Node.Server.Tools;

// coverage: measures each package as its own row (see CoverageTargets for which run measures which package, and
// CoverageScripts for why only the repository's own coverage scripts are run) and reads the Cobertura report each run
// writes. Offered only when some package can be measured
public sealed class CoverageTool : BuildTool
{
    private readonly ToolContext _context;
    private readonly SchemaProperty _package;

    public CoverageTool(NodeRepository repository, ToolContext context)
        : this(
            context: context,
            package: PackageChoice.Property(
                choices: CoverageTargets.Choices(repository),
                description: "all, or the package whose coverage is measured"
            )
        ) { }

    private CoverageTool(ToolContext context, SchemaProperty package)
        : base(
            name: ToolNames.COVERAGE,
            title: "Measure npm line coverage",
            description: "Starts a job that measures the line coverage of the package chosen in package, each package as its own row, with CI=true, installing first when node_modules is missing or older than the lock file. A package runs its own coverage script (test:coverage, or node.coverageScript in .ai/commands.json); a workspace package without one runs its install root's coverage script from the install root with the workspace's directory after --, when the install root's runner is Vitest or Jest. An install root with workspaces is measured one workspace at a time; workspaces in node.coverageExclude are left out, and job_result names any other workspace that could not be measured. The install root's script also reports the files its configuration covers outside every workspace, so with package all each of its reports is split by directory into a row per workspace and per shared directory (a directory that is not a package, such as shared source, build scripts or a patched package, named by its path; detect lists them), a line hit in any run counting as hit, so Overall (Node) matches one run of the whole repository; one more run of the install root's script with the shared directories after -- and --passWithNoTests runs the tests kept there. A single workspace or shared directory counts only its own lines from its own run. Each run's Cobertura report ("
                + CoverageScripts.DEFAULT_FILE
                + " in the package's directory, or node.coverageFile) is read; the script must enable its runner's cobertura reporter, and nothing is added to it. With package all, a successful run always replaces the Node section and commit line of COVERAGE.md at the repository root, leaving every other section as it is; a single-package run replaces only that package's row (removing its install root's row) and sums Overall (Node) again from every row's line counts, leaving Overall unchanged when a row has no counts. A failing or killed run leaves COVERAGE.md unchanged, and job_result names the packages with no report. Vitest and Jest get --maxWorkers set to as many workers as the memory limit (cgroup, else MemAvailable) holds at 1536 MB each, or node.memoryPerWorkerMb, never more than the processor count; Jest also gets --workerIdleMemoryLimit at that budget. job_result reports the limit and worker count, and says when a step exiting 137 was most likely out of memory. Returns the job id at once; call job_result to wait for its outcome. "
                + JobToolText.ONE_JOB_AT_A_TIME,
            schema: [package],
            readOnly: false
        )
    {
        this._context = context;
        this._package = package;
    }

    public static bool Offered(NodeRepository repository)
    {
        return repository.Packages.Any(package =>
            CoverageTargets.Measure(repository: repository, package: package) is not null
        );
    }

    protected override async ValueTask<string> ExecuteAsync(
        ToolArguments arguments,
        IToolProgress progress,
        CancellationToken cancellationToken
    )
    {
        NodeRepository repository = await this._context.CurrentRepositoryAsync(cancellationToken);
        string npm = this._context.Npm.Require();
        string choice = arguments.GetChoice(property: this._package, allowed: CoverageTargets.Choices(repository))
            ?? ScriptTargets.ALL;
        CoveragePlan plan = CoverageTargets.Plan(repository: repository, choice: choice);

        if (plan.Targets.Count == 0)
        {
            throw new ToolUnavailableException(PackageChoice.NO_SCRIPT);
        }

        DeleteStaleReports(plan.Targets);

        // A run of every package always records its figures in COVERAGE.md (the repository owner's rule: there is no
        // option not to). A single-package run replaces only its package's row and sums Overall again from the rows'
        // line counts
        bool all = StringComparer.Ordinal.Equals(x: choice, y: ScriptTargets.ALL);
        ResourceNote resources = this._context.Resources.Plan(
            WorkerLimits.MemoryPerWorkerMb(repository: repository, coverage: true)
        );
        IReadOnlyList<CoverageTarget> targets =
        [
            .. plan.Targets.Select(target =>
                target with
                {
                    Run = WorkerLimits.Apply(run: target.Run, resources: resources),
                }
            ),
        ];

        return await JobStarter.StartAsync(
            runner: this._context.Runner,
            repositoryRoot: repository.RepositoryRoot,
            timeout: repository.Timeout,
            kind: ToolNames.COVERAGE,
            steps: JobSteps.ForCoverage(repository: repository, targets: targets, npm: npm),
            testParser: CompositeTestOutputParser.For(targets.Select(static target => target.Run.Package.TestRunner)),
            coverage: new(
                Files: [.. targets.Select(static target => target.ReportPath)],
                ReportPath: Path.Combine(path1: repository.RepositoryRoot, path2: CoverageFile.FILE_NAME),
                Language: CoverageLanguage.Node,
                Components: targets.ToDictionary(
                    keySelector: static target => target.ReportPath,
                    elementSelector: static target => target.Component,
                    comparer: StringComparer.Ordinal
                )
            )
            {
                ReportComponent = all ? null : targets[0].Component,
                ComponentDirectories = Directories(targets),
                ComponentRoutes = Routes(targets),
                RemovedComponents = plan.RemovedComponents,
            },
            changedFiles: null,
            note: NotMeasuredNote(plan.NotMeasured),
            resources: resources,
            cancellationToken: cancellationToken
        );
    }

    // Only a report an install root's script wrote for one workspace is limited to that workspace's directory: a
    // package's own script reports what the package's own configuration chose
    private static Dictionary<string, string> Directories(IReadOnlyList<CoverageTarget> targets)
    {
        Dictionary<string, string> directories = [with(StringComparer.Ordinal)];

        foreach (CoverageTarget target in targets)
        {
            if (target.Directory is { } directory)
            {
                directories[target.ReportPath] = directory;
            }
        }

        return directories;
    }

    // A report an install root's script wrote in a run of everything is split by directory into a row per workspace
    // and shared directory
    private static Dictionary<string, IReadOnlyList<CoverageRoute>> Routes(IReadOnlyList<CoverageTarget> targets)
    {
        Dictionary<string, IReadOnlyList<CoverageRoute>> routes = [with(StringComparer.Ordinal)];

        foreach (CoverageTarget target in targets)
        {
            if (target.Routes is { } targetRoutes)
            {
                routes[target.ReportPath] = targetRoutes;
            }
        }

        return routes;
    }

    private static string? NotMeasuredNote(IReadOnlyList<string> notMeasured)
    {
        return notMeasured.Count == 0
            ? null
            : "Not measured, because neither the workspace nor its install root has a coverage script that can be limited to it (an install root's script is limited to a workspace only when its runner is Vitest or Jest): "
                + string.Join(separator: ", ", values: notMeasured)
                + ". List them in node.coverageExclude to leave them out on purpose";
    }

    // A stale report from an earlier run must never be read as this run's coverage, nor an install root's report
    // moved in as a workspace's when that workspace's run wrote none
    private static void DeleteStaleReports(IReadOnlyList<CoverageTarget> targets)
    {
        IEnumerable<string> files = targets
            .Select(static target => target.ReportPath)
            .Concat(targets.Select(static target => target.Move?.Source).OfType<string>())
            .Distinct(StringComparer.Ordinal);

        // File.Delete throws when the directory is missing, which it is before a package's first run
        foreach (string file in files.Where(File.Exists))
        {
            File.Delete(file);
        }
    }
}
