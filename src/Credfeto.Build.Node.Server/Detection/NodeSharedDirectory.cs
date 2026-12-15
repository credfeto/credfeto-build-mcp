using System.Diagnostics;

namespace Credfeto.Build.Node.Server.Detection;

// A directory of an install root with workspaces that is no package of its own, relative to the repository root.
// Coverage gives it a row of its own when the install root's coverage configuration reports lines in it. Walked is
// set for a directory the search went through because it holds packages (the install root's own directory among
// them): only the files directly in it count as its own, and its own tests are not run separately
[DebuggerDisplay("RelativeDirectory={RelativeDirectory}, InstallRoot={InstallRoot}, Walked={Walked}")]
public sealed record NodeSharedDirectory(string RelativeDirectory, string InstallRoot, bool Walked);
