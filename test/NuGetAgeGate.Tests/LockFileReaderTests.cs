namespace NuGetAgeGate.Tests;

public sealed class LockFileReaderTests : IDisposable
{
    const string Lock = """
        {
          "version": 1,
          "dependencies": {
            "net10.0": {
              "Contoso.Web": { "type": "Direct", "requested": "[2.0.0, )", "resolved": "2.0.0", "contentHash": "x" },
              "Contoso.Core": { "type": "Transitive", "resolved": "1.4.0-beta.1", "contentHash": "x" },
              "shared": { "type": "Project", "dependencies": { "Contoso.Core": "[1.4.0-beta.1, )" } }
            },
            "net10.0/win-x64": {
              "Contoso.Core": { "type": "Transitive", "resolved": "1.4.0-beta.1", "contentHash": "x" }
            }
          }
        }
        """;

    readonly TempFolder folder = new();

    [Fact]
    public void Reads_direct_and_transitive_packages_once_and_skips_project_references()
    {
        folder.Write("App/App.csproj", "<Project />");
        folder.Write("App/packages.lock.json", Lock);

        var scan = LockFileReader.Scan([folder.Root]);

        Assert.Empty(scan.ProjectsWithoutLockFile);
        Assert.Equal(
            [new LockedPackage("Contoso.Core", "1.4.0-beta.1", false), new LockedPackage("Contoso.Web", "2.0.0", true)],
            scan.Packages);
    }

    [Fact]
    public void A_package_that_is_direct_anywhere_is_reported_as_direct()
    {
        folder.Write("A/packages.lock.json", """{ "dependencies": { "net10.0": { "X": { "type": "Transitive", "resolved": "1.0.0" } } } }""");
        folder.Write("B/packages.lock.json", """{ "dependencies": { "net10.0": { "x": { "type": "Direct", "resolved": "1.0.0" } } } }""");

        Assert.True(Assert.Single(LockFileReader.Scan([folder.Root]).Packages).IsDirect);
    }

    [Fact]
    public void Reads_central_package_management_lock_files()
    {
        var file = folder.Write("packages.lock.json", """
            { "version": 2, "dependencies": { "net10.0": { "X": { "type": "CentralTransitive", "requested": "[1.0.0, )", "resolved": "1.0.0" } } } }
            """);

        Assert.Equal(new LockedPackage("X", "1.0.0", false), Assert.Single(LockFileReader.Read(file)));
    }

    [Theory]
    [InlineData("App/App.csproj")]
    [InlineData("Directory.Build.props")]
    [InlineData("build/Common.targets")]
    [InlineData("Directory.Build.rsp")]
    public void Refuses_a_custom_lock_file_path_even_when_a_default_lock_file_exists(string file)
    {
        folder.Write("App/App.csproj", "<Project />");
        folder.Write("App/packages.lock.json", """{ "dependencies": {} }""");
        folder.Write(file, "<Project><PropertyGroup><NuGetLockFilePath>other.json</NuGetLockFilePath></PropertyGroup></Project>");

        var error = Assert.Throws<GateException>(() => LockFileReader.Scan([folder.Root]));

        Assert.Contains("NuGetLockFilePath", error.Message);
    }

    [Fact]
    public void Refuses_a_custom_lock_file_path_set_above_the_scanned_folder()
    {
        folder.Write("src/App/App.csproj", "<Project />");
        folder.Write("src/App/packages.lock.json", """{ "dependencies": {} }""");
        folder.Write("Directory.Build.props", "<Project><PropertyGroup><NuGetLockFilePath>other.json</NuGetLockFilePath></PropertyGroup></Project>");

        Assert.Throws<GateException>(() => LockFileReader.Scan([Path.Combine(folder.Root, "src")]));
    }

    [Fact]
    public void Does_not_look_above_the_repository_root()
    {
        folder.Write("Directory.Build.props", "<Project><PropertyGroup><NuGetLockFilePath>other.json</NuGetLockFilePath></PropertyGroup></Project>");
        folder.Write("repo/.git/HEAD", "");
        folder.Write("repo/src/App.csproj", "<Project />");
        folder.Write("repo/src/packages.lock.json", """{ "dependencies": {} }""");

        Assert.Single(LockFileReader.Scan([Path.Combine(folder.Root, "repo", "src")]).LockFiles);
    }

    [Fact]
    public void Reports_a_project_without_a_lock_file()
    {
        var project = folder.Write("App/App.csproj", "<Project />");

        Assert.Equal(project, Assert.Single(LockFileReader.Scan([folder.Root]).ProjectsWithoutLockFile));
    }

    [Fact]
    public void Finds_a_lock_file_that_is_named_after_the_project()
    {
        folder.Write("One.csproj", "<Project />");
        folder.Write("Two.csproj", "<Project />");
        folder.Write("packages.One.lock.json", Lock);

        var scan = LockFileReader.Scan([folder.Root]);

        Assert.Single(scan.LockFiles);
        Assert.EndsWith("Two.csproj", Assert.Single(scan.ProjectsWithoutLockFile));
    }

    [Fact]
    public void Ignores_build_output_folders()
    {
        folder.Write("obj/Generated.csproj", "<Project />");
        folder.Write("bin/packages.lock.json", "broken");

        var scan = LockFileReader.Scan([folder.Root]);

        Assert.Empty(scan.LockFiles);
        Assert.Empty(scan.ProjectsWithoutLockFile);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("""{ "dependencies": { "net10.0": { "X": { "type": "Direct" } } } }""")]
    [InlineData("""{ "dependencies": { "net10.0": { "../../evil": { "type": "Direct", "resolved": "1.0.0" } } } }""")]
    [InlineData("""{ "dependencies": { "net10.0": { "X": { "type": "Direct", "resolved": "1.0.0/../2.0.0" } } } }""")]
    [InlineData("""{ "dependencies": { "net10.0": { "X": { "type": "Direct", "resolved": "1.0.0\n::error::hi" } } } }""")]
    public void Refuses_a_lock_file_it_cannot_trust(string content) =>
        Assert.Throws<GateException>(() => LockFileReader.Read(folder.Write("packages.lock.json", content)));

    public void Dispose() => folder.Dispose();
}
