using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Credfeto.Build.Node.Server.Detection;

// Finds the directories of each install root with workspaces that are not packages: a shared source directory, root
// build scripts, a patched package. The search walks down from the install root through the directories that hold a
// package, or that have a child directory with a package.json of its own, and stops at the first directory that does
// neither: that directory is a shared one. Packages are skipped, as are node_modules, dot directories and the usual
// report and build output directories
internal static class SharedDirectoryScan
{
    private static readonly string[] SkippedNames = ["node_modules", "coverage", "dist"];

    public static IReadOnlyList<NodeSharedDirectory> Find(
        string repositoryRoot,
        IReadOnlyList<NodeInstallRoot> installRoots,
        IReadOnlyList<NodePackage> packages
    )
    {
        HashSet<string> packageDirectories =
        [
            with(StringComparer.Ordinal),
            .. packages.Select(static package => package.RelativeDirectory),
            .. installRoots.Select(static root => root.RelativeDirectory),
        ];
        List<NodeSharedDirectory> found = [];

        foreach (
            string root in installRoots
                .Where(root => HasWorkspaces(root: root, packages: packages))
                .Select(static root => root.RelativeDirectory)
        )
        {
            Walk(
                repositoryRoot: repositoryRoot,
                installRoot: root,
                directory: root,
                packageDirectories: packageDirectories,
                found: found
            );
        }

        return found;
    }

    private static void Walk(
        string repositoryRoot,
        string installRoot,
        string directory,
        HashSet<string> packageDirectories,
        List<NodeSharedDirectory> found
    )
    {
        found.Add(new(RelativeDirectory: directory, InstallRoot: installRoot, Walked: true));

        foreach (string name in ChildDirectories(FullPath(repositoryRoot: repositoryRoot, relative: directory)))
        {
            string child = Join(directory: directory, name: name);

            if (packageDirectories.Contains(child))
            {
                continue;
            }

            if (
                HoldsPackage(directory: child, packageDirectories: packageDirectories)
                || HasPackageChildren(FullPath(repositoryRoot: repositoryRoot, relative: child))
            )
            {
                Walk(
                    repositoryRoot: repositoryRoot,
                    installRoot: installRoot,
                    directory: child,
                    packageDirectories: packageDirectories,
                    found: found
                );

                continue;
            }

            found.Add(new(RelativeDirectory: child, InstallRoot: installRoot, Walked: false));
        }
    }

    private static bool HasWorkspaces(NodeInstallRoot root, IReadOnlyList<NodePackage> packages)
    {
        return packages.Any(package =>
            !package.IsInstallRoot && StringComparer.Ordinal.Equals(x: package.InstallRoot, y: root.RelativeDirectory)
        );
    }

    private static bool HoldsPackage(string directory, HashSet<string> packageDirectories)
    {
        string prefix = directory + "/";

        return packageDirectories.Any(package =>
            package.StartsWith(value: prefix, comparisonType: StringComparison.Ordinal)
        );
    }

    // A directory with no package.json of its own whose child directories have one, such as patches/<package>, is
    // walked, so each of those children gets its own row
    private static bool HasPackageChildren(string fullPath)
    {
        return !File.Exists(Path.Combine(path1: fullPath, path2: PackageManifestReader.FILE_NAME))
            && ChildDirectories(fullPath)
                .Any(name =>
                    File.Exists(Path.Combine(path1: fullPath, path2: name, path3: PackageManifestReader.FILE_NAME))
                );
    }

    private static IEnumerable<string> ChildDirectories(string fullPath)
    {
        return Directory.Exists(fullPath)
            ? Directory
                .EnumerateDirectories(fullPath)
                .Select(Path.GetFileName)
                .OfType<string>()
                .Where(static name => !IsSkipped(name))
                .Order(StringComparer.Ordinal)
            : [];
    }

    private static bool IsSkipped(string name)
    {
        return name[0] == '.' || SkippedNames.Contains(value: name, comparer: StringComparer.Ordinal);
    }

    private static string FullPath(string repositoryRoot, string relative)
    {
        return StringComparer.Ordinal.Equals(x: relative, y: NodePackage.ROOT_DIRECTORY)
            ? repositoryRoot
            : Path.Combine(
                path1: repositoryRoot,
                path2: relative.Replace(oldChar: '/', newChar: Path.DirectorySeparatorChar)
            );
    }

    private static string Join(string directory, string name)
    {
        return StringComparer.Ordinal.Equals(x: directory, y: NodePackage.ROOT_DIRECTORY)
            ? name
            : directory + "/" + name;
    }
}
