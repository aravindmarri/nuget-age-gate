using System.Text.Json;
using System.Text.RegularExpressions;

namespace NuGetAgeGate;

/// <summary>One package version that restore would put in the build.</summary>
public sealed record LockedPackage(string Id, string Version, bool IsDirect);

public sealed record ScanResult(
    IReadOnlyList<string> LockFiles,
    IReadOnlyList<string> ProjectsWithoutLockFile,
    IReadOnlyList<LockedPackage> Packages);

public static partial class LockFileReader
{
    static readonly HashSet<string> SkippedFolders =
        new(["bin", "obj", "node_modules", ".git", ".vs"], StringComparer.OrdinalIgnoreCase);

    static readonly string[] ProjectExtensions = [".csproj", ".fsproj", ".vbproj"];

    /// <summary>Finds every lock file under the given folders, and every project that has none.</summary>
    public static ScanResult Scan(IEnumerable<string> roots)
    {
        var lockFiles = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var unlocked = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var packages = new Dictionary<string, LockedPackage>(StringComparer.OrdinalIgnoreCase);

        foreach (var folder in roots.SelectMany(root => Folders(Path.GetFullPath(root))))
        {
            var files = Directory.GetFiles(folder);
            var locks = files.Where(f => IsLockFile(Path.GetFileName(f))).ToList();
            lockFiles.UnionWith(locks);

            foreach (var file in files.Where(SetsCustomLockFilePath))
                throw new GateException($"{file}: sets NuGetLockFilePath. The gate only understands the default lock file names, so it could check the wrong file.");

            foreach (var project in files.Where(f => ProjectExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase)))
                if (!HasLockFile(project, locks))
                    unlocked.Add(project);
        }

        foreach (var package in lockFiles.SelectMany(Read))
        {
            // The same version can be direct in one project and transitive in another. Keep "direct".
            var key = $"{package.Id}/{package.Version}";
            if (!packages.TryGetValue(key, out var known) || (package.IsDirect && !known.IsDirect))
                packages[key] = package;
        }

        return new ScanResult([.. lockFiles], [.. unlocked],
            [.. packages.Values.OrderBy(p => p.Id, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Version, StringComparer.Ordinal)]);
    }

    public static IReadOnlyList<LockedPackage> Read(string lockFile)
    {
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(lockFile));
            var packages = new List<LockedPackage>();

            // dependencies -> target framework -> package id -> { type, resolved, ... }
            foreach (var framework in json.RootElement.GetProperty("dependencies").EnumerateObject())
            {
                foreach (var entry in framework.Value.EnumerateObject())
                {
                    var type = entry.Value.GetProperty("type").GetString();
                    if (type == "Project") continue; // a project reference, not a package

                    var version = entry.Value.GetProperty("resolved").GetString() ?? "";

                    // These values end up in a URL and in the CI log, and a pull request can change them.
                    if (!PackageId().IsMatch(entry.Name) || !PackageVersion().IsMatch(version))
                        throw new GateException($"{lockFile}: found an invalid package id or version.");

                    packages.Add(new LockedPackage(entry.Name, version, type == "Direct"));
                }
            }

            return packages;
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            throw new GateException($"{lockFile}: not a readable NuGet lock file ({e.Message})", e);
        }
    }

    static IEnumerable<string> Folders(string root)
    {
        var pending = new Stack<string>([root]);
        while (pending.TryPop(out var folder))
        {
            yield return folder;
            foreach (var child in new DirectoryInfo(folder).EnumerateDirectories())
                if (!SkippedFolders.Contains(child.Name) && child.LinkTarget is null)
                    pending.Push(child.FullName);
        }
    }

    // With NuGetLockFilePath, restore can use a lock file that the gate doesn't recognise, while a leftover
    // packages.lock.json makes everything look fine.
    static bool SetsCustomLockFilePath(string file) =>
        (file.EndsWith("proj", StringComparison.OrdinalIgnoreCase) ||
         file.EndsWith(".props", StringComparison.OrdinalIgnoreCase) ||
         file.EndsWith(".targets", StringComparison.OrdinalIgnoreCase)) &&
        File.ReadAllText(file).Contains("NuGetLockFilePath", StringComparison.OrdinalIgnoreCase);

    static bool IsLockFile(string name) =>
        name.StartsWith("packages.", StringComparison.OrdinalIgnoreCase) &&
        name.EndsWith(".lock.json", StringComparison.OrdinalIgnoreCase);

    // NuGet writes packages.lock.json, or packages.<project>.lock.json when one folder holds several projects.
    static bool HasLockFile(string project, List<string> locks)
    {
        var name = Path.GetFileNameWithoutExtension(project).Replace(' ', '_');
        return locks.Any(l => Path.GetFileName(l) is var file &&
            (file.Equals("packages.lock.json", StringComparison.OrdinalIgnoreCase) ||
             file.Equals($"packages.{name}.lock.json", StringComparison.OrdinalIgnoreCase)));
    }

    [GeneratedRegex(@"\A[A-Za-z0-9_]+([.-][A-Za-z0-9_]+)*\z")]
    private static partial Regex PackageId();

    [GeneratedRegex(@"\A[0-9]+(\.[0-9]+){1,3}(-[0-9A-Za-z.-]+)?(\+[0-9A-Za-z.-]+)?\z")]
    private static partial Regex PackageVersion();
}
