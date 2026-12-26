<#
.SYNOPSIS
Fuzzes the targets of fuzz/SelfFuzz one after the other, with the fuzzer of the working tree (.github/workflows/fuzz.yml).

.DESCRIPTION
The targets are listed by the fuzzer, so a new one is fuzzed without changing the workflow. OutputDirectory contains:
- corpus/<target>: the minimized corpus and the state of the fuzzer. Restore it before the next run, which resumes from it.
- findings/<target>/<kind>-<hash>: the input of each new crash (minimized when possible), and its report (.txt)
- logs/<target>.log: the output of the fuzzer

A crash is a finding, not an error of the script: eng/report-fuzz-findings.ps1 opens the issues. The script fails, after
the last target, when the fuzzer itself failed on a target.
#>
param(
    [string]$Project = "fuzz/SelfFuzz",
    # The targets (Type.Method) to fuzz. Default: all the targets of the project
    [string[]]$Targets,
    # Duration of the fuzzing, shared equally between the targets. The minimization comes on top of it
    [double]$DurationMinutes = 240,
    [string]$OutputDirectory = "artifacts/fuzz"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"
$PSNativeCommandUseErrorActionPreference = $false # The exit code 1 of the fuzzer is a crash

$root = Split-Path $PSScriptRoot -Parent
$Project = [System.IO.Path]::GetFullPath($Project, $root)
$OutputDirectory = [System.IO.Path]::GetFullPath($OutputDirectory, $root)
$framework = "net10.0"
$cliProject = Join-Path $root "src/Meziantou.FuzzTesting.Cli"
$cli = Join-Path $cliProject "bin/Release/$framework/dotnet-fuzz.dll"

foreach ($path in $cliProject, $Project) {
    dotnet build $path --configuration Release --framework $framework
    if ($LASTEXITCODE -ne 0) { throw "The build of $path failed" }
}

$projectArguments = "--project", $Project, "--framework", $framework, "--no-build"
if (-not $Targets) {
    $list = dotnet $cli list @projectArguments
    if ($LASTEXITCODE -ne 0) { throw "Cannot list the targets: $($list -join "`n")" }

    # Namespace.Type.Method(string, int) => Type.Method
    $Targets = @($list | ForEach-Object { if ($_ -match '^(?:[\w+]+\.)*(?<name>[\w+]+\.\w+)\(') { $Matches.name } })
}

if ($Targets.Count -eq 0) { throw "There is no target in $Project" }

$seconds = [Math]::Max(1, [int]($DurationMinutes * 60 / $Targets.Count))
$findingsDirectory = Join-Path $OutputDirectory "findings"
$logsDirectory = Join-Path $OutputDirectory "logs"
New-Item -ItemType Directory -Path $findingsDirectory, $logsDirectory -Force | Out-Null

$errors = @()
foreach ($target in $Targets) {
    Write-Host "::group::$target ($seconds s)"
    $arguments = @("--target", $target) + $projectArguments
    $workDirectory = Join-Path $OutputDirectory "work/$target"
    $savedDirectory = Join-Path $OutputDirectory "corpus/$target"
    $nextDirectory = Join-Path $OutputDirectory "next/$target"
    New-Item -ItemType Directory -Path $workDirectory -Force | Out-Null
    if (Test-Path $savedDirectory) {
        Copy-Item (Join-Path $savedDirectory "*") $workDirectory -Recurse -Force
    }

    # The targets of the hooks compare them with the .NET methods: the fuzzer must not replace these methods with its own hooks
    $runArguments = $arguments
    if ($target -like "*HookTargets.*") { $runArguments += "--no-cmplog" }

    dotnet $cli run @runArguments --output $workDirectory --max-time "${seconds}s" --jobs 0 --keep-going --ignore-known-crashes 2>&1 |
        Tee-Object -FilePath (Join-Path $logsDirectory "$target.log")
    $exitCode = $LASTEXITCODE
    if ($exitCode -notin 0, 1) {
        $errors += "$target (exit code $exitCode)"
    }

    # Replace the saved corpus once the new one is complete: after a failure, the next run resumes from the previous one
    if (Test-Path (Join-Path $workDirectory "corpus/*")) {
        New-Item -ItemType Directory -Path $nextDirectory -Force | Out-Null
        dotnet $cli cmin @arguments (Join-Path $workDirectory "corpus") --output (Join-Path $nextDirectory "corpus")
        if ($LASTEXITCODE -eq 0) {
            $state = Join-Path $workDirectory "fuzzer-state.json"
            if (Test-Path $state) { Copy-Item $state $nextDirectory }
            if (Test-Path $savedDirectory) { Remove-Item $savedDirectory -Recurse }
            New-Item -ItemType Directory -Path (Split-Path $savedDirectory) -Force | Out-Null
            Move-Item $nextDirectory $savedDirectory
        }
        else {
            Write-Host "::warning::The corpus of $target was not minimized: the previous one is kept"
        }
    }

    $crashes = @(Get-ChildItem (Join-Path $workDirectory "crashes") -File -ErrorAction Ignore | Where-Object Extension -ne ".txt")
    foreach ($crash in $crashes) {
        $directory = Join-Path $findingsDirectory $target
        New-Item -ItemType Directory -Path $directory -Force | Out-Null
        $destination = Join-Path $directory $crash.Name
        dotnet $cli minimize @arguments $crash.FullName --output $destination --max-time 1m
        if ($LASTEXITCODE -ne 0 -or -not (Test-Path $destination)) {
            Copy-Item $crash.FullName $destination -Force
        }

        Copy-Item "$($crash.FullName).txt" $directory -ErrorAction Ignore
    }

    Write-Host "::endgroup::"
    $summary = "- ``$target``: $($crashes.Count) new crash(es), exit code $exitCode"
    Write-Host $summary
    if ($env:GITHUB_STEP_SUMMARY) { $summary >> $env:GITHUB_STEP_SUMMARY }
}

if ($errors.Count -gt 0) { throw "The fuzzer failed on $($errors -join ', ')" }

# Not the exit code of the last command: a crash is not an error
exit 0
