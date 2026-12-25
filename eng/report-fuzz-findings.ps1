<#
.SYNOPSIS
Opens a GitHub issue for each new crash found by eng/run-fuzz.ps1.

.DESCRIPTION
The issues have the label "fuzzing" and a hidden signature (the target, the kind and the hash of the crash), so a crash is
reported once:
- an open issue, or an issue closed as not planned or duplicate: the crash is known, nothing is done
- an issue closed as completed: the crash is back, a new issue references the previous one
When the fuzzing job failed (the build, or the fuzzer itself), an issue points to the run, unless one is already open.
#>
param(
    [string]$FindingsDirectory = "artifacts/fuzz/findings",
    [string]$Repository = $env:GITHUB_REPOSITORY,
    [string]$CommitSha = $env:GITHUB_SHA,
    [string]$RunUrl = $env:RUN_URL,
    # The result of the fuzzing job: success, failure...
    [string]$JobResult = $env:FUZZ_JOB_RESULT,
    [int]$MaxIssues = 20,
    # Print the issues instead of opening them
    [switch]$DryRun
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"
$PSNativeCommandUseErrorActionPreference = $true

$label = "fuzzing"

# The body of an issue is limited to 65536 characters
$maxReportLength = 30000
$maxInputLength = 20000

function Format-CodeBlock([string]$text, [string]$language) {
    # A fence longer than any sequence of backticks of the text, which comes from random inputs and must not close it
    $longest = 2
    foreach ($match in [regex]::Matches($text, '`+')) { $longest = [Math]::Max($longest, $match.Length) }
    $fence = '`' * ($longest + 1)
    return "$fence$language`n$($text.TrimEnd())`n$fence"
}

function Get-Field([string]$report, [string]$name) {
    $match = [regex]::Match($report, "(?m)^${name}: (?<value>.*?)\r?$")
    return $match.Success ? $match.Groups["value"].Value : ""
}

function New-Issue([string]$title, [string]$body, [string[]]$labels) {
    if ($DryRun) {
        Write-Host "===== $title [$($labels -join ', ')]`n$body`n"
        return
    }

    $bodyFile = New-TemporaryFile
    try {
        [System.IO.File]::WriteAllText($bodyFile.FullName, $body)
        $labelArguments = $labels | ForEach-Object { "--label", $_ }
        gh issue create --repo $Repository --title $title --body-file $bodyFile.FullName @labelArguments
    }
    finally {
        Remove-Item $bodyFile
    }
}

function Get-FindingBody([string]$target, [System.IO.FileInfo]$crash, [string]$report, [string]$signature, $regressionOf) {
    $lines = @()
    if ($regressionOf) { $lines += "This crash was fixed in #$regressionOf, but it is back.", "" }
    $lines += "The [weekly fuzzing]($RunUrl) of the fuzzer (see [fuzz/README.md](https://github.com/$Repository/blob/main/fuzz/README.md)) found a crash.", ""
    $lines += "- Target: ``$target``", "- Crash: ``$($crash.Name)``", "- Commit: $CommitSha", ""

    if ($report.Length -gt $maxReportLength) { $report = $report.Substring(0, $maxReportLength) + "`n... (truncated, see the fuzz-findings artifact of the run)" }
    $lines += "## Report", "", (Format-CodeBlock $report "text"), "", "## Reproduce", ""

    $path = "crashes/$($crash.Name)"
    $base64 = [Convert]::ToBase64String([System.IO.File]::ReadAllBytes($crash.FullName))
    $commands = @()
    if ($base64.Length -le $maxInputLength) {
        $commands += "mkdir -p crashes", "echo '$base64' | base64 -d > $path"
    }
    else {
        $lines += "Download the input from the ``fuzz-findings`` artifact of the run into ``crashes/``, then:", ""
    }

    $cli = "dotnet run --project src/Meziantou.FuzzTesting.Cli -c Release -f net10.0 --"
    $commands += "$cli repro --project fuzz/SelfFuzz -t $target $path"
    $lines += (Format-CodeBlock ($commands -join "`n") "shell"), ""
    $lines += "Once fixed, keep the input as a regression test:", ""
    $lines += (Format-CodeBlock "$cli promote --project fuzz/SelfFuzz -t $target $path" "shell"), ""
    $lines += $signature
    return $lines -join "`n"
}

$crashes = @(Get-ChildItem $FindingsDirectory -Recurse -File -ErrorAction Ignore | Where-Object Extension -ne ".txt" | Sort-Object FullName)
Write-Host "$($crashes.Count) crash(es), result of the fuzzing job: $JobResult"
# "cancelled" is a timeout of the job: the workflow doesn't run this script when the run is canceled by someone
$jobFailed = $JobResult -in "failure", "cancelled"
if ($crashes.Count -eq 0 -and -not $jobFailed) { exit 0 }

$issues = @()
if ($Repository) {
    $issues = @(gh issue list --repo $Repository --label $label --state all --limit 1000 --json "number,title,body,state,stateReason" | ConvertFrom-Json)
}

if (-not $DryRun) {
    gh label create $label --repo $Repository --color "D93F0B" --description "Found by the weekly fuzzing" --force
}

$created = 0
foreach ($crash in $crashes) {
    $target = $crash.Directory.Name
    $signature = "<!-- fuzz-signature: $target/$($crash.Name) -->"
    $existing = @($issues | Where-Object { ([string]$_.body).Contains($signature) } | Sort-Object number -Descending)
    $known = $existing | Where-Object { $_.state -eq "OPEN" -or $_.stateReason -ne "COMPLETED" } | Select-Object -First 1
    if ($known) {
        Write-Host "Known in #$($known.number): $target/$($crash.Name)"
        continue
    }

    if ($created -ge $MaxIssues) {
        Write-Host "::warning::Not reported, $MaxIssues issues were already opened: $target/$($crash.Name)"
        continue
    }

    $reportPath = "$($crash.FullName).txt"
    $report = (Test-Path $reportPath) ? [System.IO.File]::ReadAllText($reportPath) : "No report"
    $exception = Get-Field $report "Exception"
    $kind = $exception ? $exception : (Get-Field $report "Kind")
    $regressionOf = $existing.Count -gt 0 ? $existing[0].number : $null
    New-Issue "Fuzzing: $kind in $target" (Get-FindingBody $target $crash $report $signature $regressionOf) @($label, "bug")
    $created++
}

if ($jobFailed) {
    $title = "Fuzzing: the weekly run failed"
    $known = $issues | Where-Object { $_.state -eq "OPEN" -and $_.title -ceq $title } | Select-Object -First 1
    if ($known) {
        Write-Host "Known in #$($known.number): $title"
    }
    else {
        New-Issue $title "The [weekly fuzzing]($RunUrl) of the commit $CommitSha failed: a build error, a timeout of the job, or an error of the fuzzer itself. See the log of the run and its ``fuzz-findings`` artifact." @($label, "bug")
        $created++
    }
}

Write-Host "$created issue(s) opened"
exit 0
