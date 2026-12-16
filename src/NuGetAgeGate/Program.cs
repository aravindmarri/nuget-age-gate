using System.Net;
using NuGetAgeGate;

if (args is ["--help"] or ["-h"])
{
    Console.WriteLine(CommandLine.Usage);
    return 0;
}

try
{
    var command = CommandLine.Parse(args, TimeProvider.System);
    var policy = command.PolicyFile is null ? new GatePolicy() : GatePolicy.Load(command.PolicyFile);

    var scan = LockFileReader.Scan(command.Folders);
    if (scan.LockFiles.Count == 0 && scan.ProjectsWithoutLockFile.Count == 0)
        throw new GateException("No projects or lock files found. Is this the right folder?");

    using var handler = new SocketsHttpHandler
    {
        AutomaticDecompression = DecompressionMethods.All,
        AllowAutoRedirect = false,
    };
    using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
    http.DefaultRequestHeaders.UserAgent.ParseAdd("nuget-age-gate/1.0");

    var results = await new Gate(policy, new NuGetOrgClient(http), command.Now).CheckAsync(scan.Packages);
    Console.WriteLine(Report.ToConsole(scan, results, policy, command));

    if (Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY") is { Length: > 0 } summaryFile)
        await File.AppendAllTextAsync(summaryFile, Report.ToMarkdown(scan, results, policy, command));

    return scan.ProjectsWithoutLockFile.Count > 0 || results.Any(r => r.Blocks) ? 1 : 0;
}
catch (Exception e)
{
    // Fail closed: if the check cannot run, the build does not continue.
    // An unexpected exception is a bug or a machine problem, so keep the details.
    Console.Error.WriteLine($"ERROR: {Report.Clean(e is GateException ? e.Message : e.ToString())}");
    return 2;
}
