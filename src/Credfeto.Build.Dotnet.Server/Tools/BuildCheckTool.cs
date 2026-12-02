using System;
using System.Threading;
using System.Threading.Tasks;
using Credfeto.Build.Dotnet.Server.Commands;
using Credfeto.Build.Dotnet.Server.Detection;
using Credfeto.Build.Dotnet.Server.Quality;
using Credfeto.Build.Server.Tools;

namespace Credfeto.Build.Dotnet.Server.Tools;

public sealed class BuildCheckTool : BuildTool
{
    public const string MODE_PRE_RELEASE = "pre_release";
    public const string MODE_RELEASE = "release";

    private readonly ToolContext _context;
    private readonly SchemaProperty _mode;

    public BuildCheckTool(ToolContext context)
        : this(context: context, mode: ModeProperty()) { }

    private BuildCheckTool(ToolContext context, SchemaProperty mode)
        : base(
            name: ToolNames.BUILDCHECK,
            title: "Check project settings",
            description: "Starts a job that runs buildcheck (FunFair.BuildCheck) on the solution with warnings as errors, for a pre-release or a release build. With a .NET tool manifest in the repository root or a parent directory it runs dotnet tool restore, then dotnet buildcheck; otherwise it runs the globally installed buildcheck, and refuses if there is none. Returns the job id at once; call job_result to wait for its outcome. "
                + JobToolText.ONE_JOB_AT_A_TIME,
            schema: [mode],
            readOnly: false
        )
    {
        this._context = context;
        this._mode = mode;
    }

    protected override async ValueTask<string> ExecuteAsync(
        ToolArguments arguments,
        IToolProgress progress,
        CancellationToken cancellationToken
    )
    {
        string mode = arguments.GetChoice(this._mode) ?? MODE_PRE_RELEASE;
        DotnetRepository repository = await this._context.CurrentRepositoryAsync(cancellationToken);
        DotnetToolLaunch launch = this._context.DotnetTools.Require(
            repository: repository,
            tool: DotnetTool.BuildCheck
        );

        return await JobStarter.StartAsync(
            runner: this._context.Runner,
            repositoryRoot: repository.RepositoryRoot,
            timeout: repository.Timeout,
            kind: ToolNames.BUILDCHECK,
            steps:
            [
                .. DotnetCommands.ToolSetup(repository: repository, launch: launch),
                DotnetCommands.BuildCheck(
                    repository: repository,
                    launch: launch,
                    preRelease: StringComparer.Ordinal.Equals(x: mode, y: MODE_PRE_RELEASE)
                ),
            ],
            testParser: null,
            coverageFiles: [],
            changedFiles: null,
            cancellationToken: cancellationToken
        );
    }

    private static SchemaProperty ModeProperty()
    {
        return new(
            Name: "mode",
            Description: "pre_release checks as for a pre-release build (-PreReleaseBuild true); release as for a release build",
            Values: [MODE_PRE_RELEASE, MODE_RELEASE],
            Pattern: null,
            DefaultValue: MODE_PRE_RELEASE,
            Required: false
        );
    }
}
