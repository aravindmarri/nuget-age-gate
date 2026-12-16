# nuget-age-gate

A small .NET console app that fails your CI build when a NuGet package version is too new, **before** `dotnet restore` downloads it. It reads `packages.lock.json`, so it checks transitive packages too.

It has no NuGet dependencies of its own.

Blog post: [NuGet Minimum Publish Age: Block Brand-New Packages in CI](https://blogs.aravindmarri.com/net/nuget-package-age-gate/)

## Why

NuGet 8.0 (.NET SDK 11.0.100) added [`minPublishAgeHours`](https://learn.microsoft.com/nuget/consume-packages/minimum-package-publish-age). It filters the version that `dotnet package add` and `dotnet package update` pick for you. It does not check ordinary restore, so a version typed into a project file, or pulled in as a transitive dependency, is not blocked.

A package can also ship MSBuild files that run commands during your build (see `samples/BuildHook`). That is why this check runs first.

## How it works

```mermaid
flowchart LR
  A[packages.lock.json files] --> B[Gate]
  P[age-gate.json] --> B
  N[nuget.org metadata] --> B
  B -- exit 0 --> R[dotnet restore --locked-mode]
  R --> T[build and test]
  B -- exit 1 or 2 --> X[CI stops]
```

| File | Job |
| --- | --- |
| `LockFileReader.cs` | Finds lock files, lists package versions, reports projects that have no lock file |
| `NuGetOrgClient.cs` | Reads publish dates from the NuGet V3 package metadata resource, with retries |
| `GatePolicy.cs` | Loads and validates `age-gate.json` |
| `Gate.cs` | Decides: old enough, too new, unlisted, not found, internal, approved early |
| `Report.cs` | Console output and the GitHub Actions job summary |

## Prerequisites

- .NET SDK 10 or 11
- Access to `api.nuget.org`
- Projects that use [NuGet lock files](https://learn.microsoft.com/nuget/consume-packages/package-references-in-project-files#locking-dependencies)

## Run it

```bash
git clone https://github.com/aravindmarri/nuget-age-gate.git
cd nuget-age-gate

# This repository's own packages: passes
dotnet run --project src/NuGetAgeGate -- src test

# The Shop sample, checked as of 16 December 2026: blocked
dotnet run --project src/NuGetAgeGate -- samples/Shop --policy samples/Shop/age-gate.json --as-of 2026-12-16
```

The second command prints 19 blocked packages (shortened here) and exits with code 1:

```text
Lock files: 1   Packages: 23   As of: 2026-12-16 00:00 UTC
Minimum age: 14 days   Policy: samples/Shop/age-gate.json

BLOCKED  7.1 days     Microsoft.Extensions.Http.Resilience 11.1.0                     direct      allowed from 2026-12-22 20:58 UTC
BLOCKED  7.1 days     Microsoft.Extensions.AmbientMetadata.Application 11.1.0         transitive  allowed from 2026-12-22 20:57 UTC
BLOCKED  7.1 days     Microsoft.Extensions.Compliance.Abstractions 11.1.0             transitive  allowed from 2026-12-22 20:57 UTC
BLOCKED  7.3 days     Microsoft.Extensions.Configuration 11.0.1                       transitive  allowed from 2026-12-22 17:57 UTC
...

FAILED: 19 problem(s) in 23 packages.
```

| Exit code | Meaning |
| --- | --- |
| 0 | Every package passed |
| 1 | A package is blocked, or a project has no lock file |
| 2 | The check could not run (nuget.org unreachable, bad policy, unreadable lock file) |

Code 2 fails the build on purpose. "I don't know" is not a pass.

See for yourself that a package can run a command while you build:

```bash
cd samples/BuildHook
dotnet pack Package --output feed
dotnet restore App
dotnet build App --no-restore
```

The build prints `Demo.BuildHook: this command came from a NuGet package, running in App`.

## Use it on your own repository

1. Turn on lock files, for example in `Directory.Build.props`, then run `dotnet restore` and commit every `packages.lock.json`:

   ```xml
   <Project>
     <PropertyGroup>
       <RestorePackagesWithLockFile>true</RestorePackagesWithLockFile>
     </PropertyGroup>
   </Project>
   ```

2. Add `age-gate.json` to the repository root:

   ```json
   {
     "minimumAgeDays": 7,
     "internalPackages": ["Contoso.*"],
     "earlyApprovals": [
       {
         "package": "Some.Package",
         "version": "1.2.3",
         "reason": "Security fix, release notes reviewed",
         "expires": "2026-12-31"
       }
     ]
   }
   ```

   The gate looks for this file in the current directory and prints which policy it used. `internalPackages` are not looked up on nuget.org, so keep those prefixes narrow. An early approval covers one exact version and stops working after its date.

3. Run the gate before restore. Pin the action to a full commit SHA:

   ```yaml
   - uses: aravindmarri/nuget-age-gate@<full-commit-sha>
   - run: dotnet restore --locked-mode
   - run: dotnet build --no-restore
   ```

Microsoft [advises against committing lock files for shared library projects](https://learn.microsoft.com/nuget/consume-packages/package-references-in-project-files#locking-dependencies), because the app that uses the library decides the final versions. The gate asks for them anyway, since CI restores and builds the library project too. Use `folders` if you only want to check your apps.

`--locked-mode` matters. Without it, restore may resolve versions that the gate never saw.

The action needs .NET SDK 10 or later, so a `global.json` that pins an older SDK stops it from building. It scans the whole workspace by default; use the `folders` input (one per line) to narrow that.

To run it locally, call `dotnet run --project <path-to-clone>/src/NuGetAgeGate` from your repository root.

## Tests

```bash
dotnet test
```

The tests use a fake HTTP server and temporary folders, so they don't call nuget.org.

## Limits

- A waiting period is not a malware scan. It gives other people time to notice a bad release.
- Lock files do not list .NET tools (`dotnet-tools.json`), MSBuild project SDKs, the targeting and runtime packs that the SDK downloads, or `PackageDownload` items. The gate does not check those, and it does not check file-based apps (`#:package`).
- Folders named `bin`, `obj`, `node_modules`, `.git` and `.vs` are skipped, so don't keep projects in them.
- Custom lock file names are not supported. If a project, `.props`, `.targets` or `.rsp` file mentions `NuGetLockFilePath`, the gate stops with exit code 2. It also checks the `Directory.*` files above the scanned folder, up to the repository root. If you use `folders`, build files elsewhere in the repository that your projects import are not checked for it, so scan the whole repository when you can. It cannot see that property when it is set on the command line or in an environment variable.
- It looks for C#, F# and VB projects. Other project types are not checked for a missing lock file.
- Folders that are symbolic links or junctions are not followed.
- Dates come from nuget.org. Other feeds are not supported; list those packages under `internalPackages` and use [Package Source Mapping](https://learn.microsoft.com/nuget/consume-packages/package-source-mapping).
- Anyone who can edit `age-gate.json` can weaken the rule, so put that file and your workflow files under code owner review.

Packaged alternatives: [NuGate](https://github.com/AbelSolutions-io/nugate) and [NuGetCooldown.MSBuild](https://www.nuget.org/packages/NuGetCooldown.MSBuild).

## License

[MIT](LICENSE)
