using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace Credfeto.Build.Core.Coverage;

[DebuggerDisplay("Packages={Packages.Count}")]
public sealed record CoberturaReport(IReadOnlyList<CoberturaPackage> Packages)
{
    // The whole report as one component: a Node package's report splits its files into a Cobertura package per
    // directory, but COVERAGE.md has one row per npm package. A line hit in any of them counts as hit
    public CoberturaReport AsComponent(string name)
    {
        Dictionary<SourceLine, bool> lines = [];

        foreach ((SourceLine line, bool hit) in this.Packages.SelectMany(static package => package.Lines))
        {
            lines[line] = lines.TryGetValue(key: line, value: out bool existing) && existing || hit;
        }

        return new([new CoberturaPackage(Name: name, Lines: lines)]);
    }

    // Only the lines of files under the directory, given relative to the report's root as Cobertura filenames are.
    // The trailing separator keeps packages/web from also matching packages/web-admin
    public CoberturaReport Within(string directory)
    {
        string prefix = Normalise(directory).TrimEnd('/') + "/";

        return new([
            .. this.Packages.Select(package => new CoberturaPackage(
                Name: package.Name,
                Lines: package
                    .Lines.Where(line =>
                        Normalise(line.Key.File).StartsWith(value: prefix, comparisonType: StringComparison.Ordinal)
                    )
                    .ToDictionary(keySelector: static line => line.Key, elementSelector: static line => line.Value)
            )),
        ]);
    }

    // The report split into one component per route: each file's lines go to the route of the deepest directory
    // that holds it, and a file under no route, or under a route with no component, is left out. A line hit in any
    // Cobertura package of the report counts as hit
    public CoberturaReport Routed(IReadOnlyList<CoverageRoute> routes)
    {
        (string Prefix, string? Component)[] prefixes =
        [
            .. routes
                .Select(static route => (Prefix: Prefix(route.Directory), route.Component))
                .OrderByDescending(static route => route.Prefix.Length),
        ];
        Dictionary<string, string?> componentOfFile = [with(StringComparer.Ordinal)];
        Dictionary<string, Dictionary<SourceLine, bool>> components = [with(StringComparer.Ordinal)];

        foreach ((SourceLine line, bool hit) in this.Packages.SelectMany(static package => package.Lines))
        {
            if (!componentOfFile.TryGetValue(key: line.File, value: out string? component))
            {
                component = ComponentOf(file: Normalise(line.File), prefixes: prefixes);
                componentOfFile.Add(key: line.File, value: component);
            }

            if (component is null)
            {
                continue;
            }

            if (!components.TryGetValue(key: component, value: out Dictionary<SourceLine, bool>? lines))
            {
                lines = [];
                components.Add(key: component, value: lines);
            }

            lines[line] = lines.TryGetValue(key: line, value: out bool existing) && existing || hit;
        }

        return new([.. components.Select(static pair => new CoberturaPackage(Name: pair.Key, Lines: pair.Value))]);
    }

    private static string? ComponentOf(string file, (string Prefix, string? Component)[] prefixes)
    {
        foreach ((string prefix, string? component) in prefixes)
        {
            if (file.StartsWith(value: prefix, comparisonType: StringComparison.Ordinal))
            {
                return component;
            }
        }

        return null;
    }

    // "." is the report's whole root, which every file is under
    private static string Prefix(string directory)
    {
        string trimmed = Normalise(directory).TrimEnd('/');

        return trimmed.Length == 0 || StringComparer.Ordinal.Equals(x: trimmed, y: ".") ? string.Empty : trimmed + "/";
    }

    private static string Normalise(string path)
    {
        return path.Replace(oldChar: '\\', newChar: '/');
    }
}
