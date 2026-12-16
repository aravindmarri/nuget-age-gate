namespace NuGetAgeGate.Tests;

/// <summary>A folder in the temp directory that is deleted after the test.</summary>
sealed class TempFolder : IDisposable
{
    public string Root { get; } = Directory.CreateTempSubdirectory("age-gate-").FullName;

    public string Write(string relativePath, string content)
    {
        var file = Path.GetFullPath(Path.Combine(Root, relativePath));
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content);
        return file;
    }

    public void Dispose() => Directory.Delete(Root, recursive: true);
}
