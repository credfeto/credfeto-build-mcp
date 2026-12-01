using System.Collections.Generic;
using System.Diagnostics;

namespace Credfeto.Build.Dotnet.Server.Quality;

[DebuggerDisplay("FileName={FileName}, LeadingArguments={LeadingArguments.Count}, FromManifest={FromManifest}")]
public sealed record DotnetToolLaunch(string FileName, IReadOnlyList<string> LeadingArguments, bool FromManifest);
