#Requires -Version 7.0
<#
    pwsh -NoProfile -File ./build.ps1
    pwsh -NoProfile -File ./build.ps1 -Publish
    Build and test the Windows x64 solution. No printer or Office installation required.
#>
[CmdletBinding()]
param([switch]$Publish)

$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'PrintPile requires Windows and the .NET 8 SDK (x64).' }
$dotnet = if ($env:DOTNET_ROOT -and (Test-Path -LiteralPath "$env:DOTNET_ROOT\dotnet.exe")) {
    Join-Path $env:DOTNET_ROOT 'dotnet.exe'
} else {
    (Get-Command dotnet.exe -CommandType Application -ErrorAction Stop).Source
}

function Invoke-PrintPileDotNet {
    & $dotnet @args
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($args[0]) failed with exit code $LASTEXITCODE." }
}

Push-Location -LiteralPath $PSScriptRoot
try {
    Invoke-PrintPileDotNet build BatchPrintCN.sln -c Release
    $app = 'BatchPrintCN-WPF\bin\Release\net8.0-windows'
    foreach ($file in 'PrintPile.exe','pdfium.dll','bin\PrintPileWorker.exe','bin\MiniPdf.dll') {
        if (-not (Test-Path -LiteralPath "$app\$file" -PathType Leaf)) { throw "Build is missing $file" }
    }

    # An empty test run can exit successfully, so also check the fresh TRX counters.
    $results = Join-Path $PSScriptRoot 'artifacts\TestResults'
    $trx = "tests-$([guid]::NewGuid().ToString('N')).trx"
    Invoke-PrintPileDotNet test BatchPrintCN.sln -c Release --no-build --results-directory $results --logger "trx;LogFileName=$trx"
    [xml]$report = Get-Content -LiteralPath "$results\$trx" -Raw
    if ([int]$report.TestRun.ResultSummary.Counters.executed -lt 1) { throw 'No tests were executed.' }

    if ($Publish) {
        # Never reuse a directory that may contain the user's portable data.
        $output = Join-Path $PSScriptRoot ('artifacts\win-x64-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
        $publishArgs = @('-c','Release','-r','win-x64','--self-contained','true',
            '-p:PublishSingleFile=true','-p:IncludeNativeLibrariesForSelfExtract=true',
            '-p:EnableCompressionInSingleFile=true','-p:DebugType=None','-p:DebugSymbols=false')
        Invoke-PrintPileDotNet publish BatchPrintCN-WPF\BatchPrintCN-WPF.csproj @publishArgs -o $output
        Invoke-PrintPileDotNet publish BatchPrintCN-Worker\BatchPrintCN-Worker.csproj @publishArgs -o "$output\bin"
        foreach ($file in 'PrintPile.exe','pdfium.dll','NOTICE','LICENSE','bin\PrintPileWorker.exe') {
            if (-not (Test-Path -LiteralPath "$output\$file" -PathType Leaf)) { throw "Publish is missing $file" }
        }
        Write-Host "Portable build: $output"
    }
} finally {
    Pop-Location
}
