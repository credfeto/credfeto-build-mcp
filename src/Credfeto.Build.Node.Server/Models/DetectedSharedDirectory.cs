using System.Diagnostics;

namespace Credfeto.Build.Node.Server.Models;

[DebuggerDisplay("Directory={Directory}, InstallRoot={InstallRoot}, Walked={Walked}")]
public sealed record DetectedSharedDirectory(string Directory, string InstallRoot, bool Walked);
