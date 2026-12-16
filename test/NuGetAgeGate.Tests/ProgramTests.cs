using System.Diagnostics;

namespace NuGetAgeGate.Tests;

/// <summary>Runs the real program. These cases stop before any network call.</summary>
public sealed class ProgramTests : IDisposable
{
    readonly TempFolder folder = new();

    async Task<(int ExitCode, string Output)> RunAsync(params string[] args)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!)
        {
            WorkingDirectory = folder.Root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        if (!Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.FileName = "dotnet";
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "nuget-age-gate.dll"));
        foreach (var arg in args) start.ArgumentList.Add(arg);
        start.Environment.Remove("GITHUB_STEP_SUMMARY");

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, await output + await error);
    }

    [Fact]
    public async Task Exits_with_0_when_every_package_is_allowed()
    {
        folder.Write("App.csproj", "<Project />");
        folder.Write("packages.lock.json", """{ "dependencies": { "net10.0": { "Contoso.Core": { "type": "Direct", "resolved": "1.0.0" } } } }""");
        folder.Write("age-gate.json", """{ "internalPackages": ["Contoso.*"] }""");

        var (exitCode, output) = await RunAsync();

        Assert.True(exitCode == 0, output);
        Assert.Contains("PASSED", output);
    }

    [Fact]
    public async Task Exits_with_1_when_a_project_has_no_lock_file()
    {
        folder.Write("App.csproj", "<Project />");

        var (exitCode, output) = await RunAsync(".");

        Assert.Equal(1, exitCode);
        Assert.Contains("no lock file   App.csproj", output);
    }

    [Theory]
    [InlineData("missing-folder")]
    [InlineData(".")] // an empty folder: nothing was checked, so nothing passed
    [InlineData("--policy", "missing.json")]
    [InlineData("--policy")]
    [InlineData("--as-of", "yesterday")]
    [InlineData("--as-of", "2999-01-01")]
    [InlineData("--minimum", "3")]
    public async Task Exits_with_2_when_the_check_cannot_run(params string[] args)
    {
        var (exitCode, output) = await RunAsync(args);

        Assert.Equal(2, exitCode);
        Assert.Contains("ERROR:", output);
    }

    public void Dispose() => folder.Dispose();
}
