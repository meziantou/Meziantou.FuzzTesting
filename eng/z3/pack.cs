#:sdk Meziantou.NET.Sdk
#:package NuGet.Packaging@8.0.1
#:package System.Security.Cryptography.Pkcs@10.0.16
#:property ManagePackageVersionsCentrally=false
#:property TargetFrameworks=
#:property PublishAot=false

// Creates the Meziantou.Z3 package from the binaries of a release of Z3. Run it by hand for each new version of Z3:
//
//   dotnet run eng/z3/pack.cs -- <output folder>
//   dotnet nuget push <output folder>/Meziantou.Z3.<version>.nupkg --source https://api.nuget.org/v3/index.json --api-key <key>
//
// To update: change the versions and the hashes (the "digest" of the assets of the release on GitHub), and the glibc
// versions in README.md.

using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using NuGet.Frameworks;
using NuGet.Packaging;
using NuGet.Packaging.Core;
using NuGet.Packaging.Licenses;
using NuGet.Versioning;

const string Z3Version = "5.5.0";

// A version can't be replaced on nuget.org: add a fourth number to fix the package of the same version of Z3
const string PackageVersion = Z3Version;

const string ReleaseUrl = $"https://github.com/Z3Prover/z3/releases/download/z3-{Z3Version}/";
const string Z3Commit = "a73b5d76aeb833b3e5a7cc4be0d5d4a300994b6c"; // <repository> of the nuspec of Microsoft.Z3

if (args.Length != 1)
{
    Console.Error.WriteLine("Usage: dotnet run eng/z3/pack.cs -- <output folder>");
    return 1;
}

using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
using var nupkg = await DownloadAsync($"Microsoft.Z3.{Z3Version}.nupkg", "363adc26030acc8e7d7ea50beff529aa31610dd19eb4116646dde395e1255619");

// The linux-x64 library of the nupkg needs glibc 2.43 (Ubuntu 24.04 has 2.39), the one of the wheel needs 2.26
using var linuxX64Wheel = await DownloadAsync($"z3_solver-{Z3Version}.0-py3-none-manylinux_2_27_x86_64.whl", "fd14a8733748c4e5a6f8aa458ab592753436c97ee0900a17bcfd6f618bc7d060");

var builder = new PackageBuilder
{
    Id = "Meziantou.Z3",
    Version = NuGetVersion.Parse(PackageVersion),
    Description = "Z3, the SMT solver from Microsoft Research: Microsoft.Z3.dll and libz3 for Windows, macOS and Linux, x64 and arm64. Unofficial package of the binaries of the official releases.",
    Copyright = "© Microsoft Corporation. All rights reserved.",
    ProjectUrl = new Uri("https://github.com/Z3Prover/z3"),
    Repository = new RepositoryMetadata("git", "https://github.com/Z3Prover/z3", branch: "", Z3Commit),
    LicenseMetadata = new LicenseMetadata(LicenseType.Expression, "MIT", NuGetLicenseExpression.Parse("MIT"), warningsAndErrors: null, LicenseMetadata.EmptyVersion),
    Readme = "README.md",
};
builder.Authors.Add("meziantou");
builder.Tags.AddRange(["z3", "smt", "constraint", "solver", "theorem", "prover"]);
builder.DependencyGroups.Add(new PackageDependencyGroup(NuGetFramework.Parse("netstandard2.0"), []));

builder.Files.Add(new PhysicalPackageFile { SourcePath = Path.Combine(GetScriptDirectory(), "README.md"), TargetPath = "README.md" });
builder.Files.Add(new PhysicalPackageFile { SourcePath = Path.Combine(GetScriptDirectory(), "LICENSE.txt"), TargetPath = "LICENSE.txt" }); // of Z3
Add(nupkg, "lib/netstandard2.0/Microsoft.Z3.dll");
Add(nupkg, "lib/netstandard2.0/Microsoft.Z3.xml");
Add(nupkg, "runtimes/win-x64/native/libz3.dll");
Add(nupkg, "runtimes/win-arm64/native/libz3.dll");
Add(nupkg, "runtimes/osx-x64/native/libz3.dylib");
Add(nupkg, "runtimes/osx-arm64/native/libz3.dylib");
Add(nupkg, "runtimes/linux-arm64/native/libz3.so");
Add(linuxX64Wheel, "z3/lib/libz3.so", "runtimes/linux-x64/native/libz3.so");

var output = Path.Combine(Directory.CreateDirectory(args[0]).FullName, $"{builder.Id}.{PackageVersion}.nupkg");
using (var stream = File.Create(output))
    builder.Save(stream);

Console.WriteLine("Created " + output);
return 0;

async Task<ZipArchive> DownloadAsync(string fileName, string sha256)
{
    Console.WriteLine("Downloading " + ReleaseUrl + fileName);
    var bytes = await http.GetByteArrayAsync(ReleaseUrl + fileName);
    var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
    if (hash != sha256)
        throw new InvalidOperationException($"The SHA-256 of {fileName} is {hash}, expected {sha256}");

    return new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
}

void Add(ZipArchive archive, string entryName, string? targetPath = null)
{
    var entry = archive.GetEntry(entryName) ?? throw new InvalidOperationException("The archive does not contain " + entryName);
    var content = new MemoryStream();
    using (var stream = entry.Open())
        stream.CopyTo(content);

    content.Position = 0;
    builder.Files.Add(new PhysicalPackageFile(content) { TargetPath = targetPath ?? entryName });
}

static string GetScriptDirectory([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;
