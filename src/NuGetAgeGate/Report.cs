using System.Text;

namespace NuGetAgeGate;

/// <summary>Turns results into console text and a GitHub Actions job summary.</summary>
public static class Report
{
    public static string ToConsole(ScanResult scan, IReadOnlyList<PackageResult> results, GatePolicy policy, CommandLine command)
    {
        var now = command.Now;
        var text = new StringBuilder();
        text.AppendLine($"Lock files: {scan.LockFiles.Count}   Packages: {results.Count}   As of: {now.UtcDateTime:yyyy-MM-dd HH:mm} UTC");
        text.AppendLine($"Minimum age: {policy.MinimumAgeDays} days   Policy: {Clean(command.PolicyFile ?? "none, using defaults")}");
        text.AppendLine();

        foreach (var project in scan.ProjectsWithoutLockFile)
            text.AppendLine($"BLOCKED  no lock file   {Relative(project)}");

        var shown = results.Where(r => r.Verdict != Verdict.OldEnough)
            .OrderByDescending(r => r.Blocks).ThenByDescending(r => r.Package.IsDirect).ToList();
        var width = shown.Select(r => Name(r).Length).DefaultIfEmpty(0).Max();

        foreach (var r in shown)
            text.AppendLine($"{(r.Blocks ? "BLOCKED" : "ok"),-8} {Age(r, now),-12} {Name(r).PadRight(width)}  {Kind(r),-10}  {Clean(r.Detail)}".TrimEnd());

        if (shown.Count + scan.ProjectsWithoutLockFile.Count > 0) text.AppendLine();
        text.Append(Summary(scan, results));
        return text.ToString();
    }

    public static string ToMarkdown(ScanResult scan, IReadOnlyList<PackageResult> results, GatePolicy policy, CommandLine command)
    {
        var text = new StringBuilder();
        text.AppendLine("## NuGet age gate").AppendLine();
        text.AppendLine($"{Summary(scan, results)} Minimum age: {policy.MinimumAgeDays} days.").AppendLine();

        foreach (var project in scan.ProjectsWithoutLockFile)
            text.AppendLine($"- No lock file: {Markdown(Relative(project))}");

        var blocked = results.Where(r => r.Blocks).ToList();
        if (blocked.Count > 0)
        {
            text.AppendLine().AppendLine("| Package | Kind | Age | Detail |").AppendLine("| --- | --- | --- | --- |");
            foreach (var r in blocked)
                text.AppendLine($"| `{Name(r)}` | {Kind(r)} | {Age(r, command.Now)} | {Markdown(r.Detail)} |");
        }

        return text.ToString();
    }

    static string Summary(ScanResult scan, IReadOnlyList<PackageResult> results)
    {
        var blocked = results.Count(r => r.Blocks) + scan.ProjectsWithoutLockFile.Count;
        return blocked == 0
            ? $"PASSED: {results.Count} packages checked."
            : $"FAILED: {blocked} problem(s) in {results.Count} packages.";
    }

    static string Name(PackageResult r) => $"{r.Package.Id} {r.Package.Version}";
    static string Kind(PackageResult r) => r.Package.IsDirect ? "direct" : "transitive";
    static string Age(PackageResult r, DateTimeOffset now) =>
        r.Published is { } published ? $"{(now - published).TotalDays:0.0} days" : "unknown age";
    static string Relative(string path) => Clean(Path.GetRelativePath(Directory.GetCurrentDirectory(), path));

    /// <summary>Keeps text on one line. A line that starts with "::" is a command to GitHub Actions.</summary>
    public static string Clean(string text) => string.Concat(text.Select(c => char.IsControl(c) ? ' ' : c));

    static string Markdown(string text) =>
        string.Concat(Clean(text).Select(c => "\\`*_[]<>|&".Contains(c) ? $"\\{c}" : c.ToString()));
}
