#requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidateNotNullOrEmpty()]
    [string]$UnityEditorPath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$editor = Get-Item -LiteralPath $UnityEditorPath
if ($editor.PSIsContainer -or $editor.Name -ine 'Unity.exe') {
    throw 'Pass the full path to the installed Unity.exe with -UnityEditorPath.'
}

$data = Join-Path $editor.DirectoryName 'Data'
$dotnet = Join-Path $data 'NetCoreRuntime\dotnet.exe'
$compiler = Join-Path $data 'DotNetSdkRoslyn\csc.dll'
$mono = Join-Path $data 'MonoBleedingEdge\bin\mono.exe'
$api = Join-Path $data 'MonoBleedingEdge\lib\mono\4.8-api'
$references = foreach ($name in 'mscorlib.dll', 'System.Core.dll', 'System.dll') {
    Join-Path $api $name
}
$package = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$probe = Join-Path $package 'Editor\Apps\Bridge\XYTraceProbe.cs'
$batch = Join-Path $package 'Editor\Apps\Bridge\SemanticBatchCore.cs'
$slot = Join-Path $package 'Agent~\skills\xy-unity-agent\references\lifecycle\PointSessionSlot.cs'

# Each suite has its own entry point. Compile the shipped sources, never a copied implementation.
$suites = @(
    @{ Name = 'Trace';      Sources = @($probe) }
    @{ Name = 'Semantic';   Sources = @($batch) }
    @{ Name = 'Lifecycle';  Sources = @($probe, $slot) }
)
foreach ($file in (@($dotnet, $compiler, $mono, $probe, $batch, $slot) + $references)) {
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) {
        throw "Missing tool or package source: $file"
    }
}

$options = @('-nologo', '-noconfig', '-nostdlib', '-langversion:9', '-target:exe', '-nowarn:0649')
foreach ($reference in $references) { $options += "-reference:$reference" }
$temp = Join-Path ([System.IO.Path]::GetTempPath()) ('XYBridgeChecks-' + [guid]::NewGuid().ToString('N'))
$work = (New-Item -ItemType Directory -Path $temp).FullName
$generated = @()
try {
    Push-Location -LiteralPath $work
    try {
        foreach ($suite in $suites) {
            $name = $suite.Name
            $sources = $suite.Sources + @(Join-Path $PSScriptRoot ($name + 'Acceptance.cs'))
            $output = Join-Path $work ($name + '.exe')
            $generated += $output
            Write-Host "== $name =="
            & $dotnet $compiler @options "-out:$output" @sources
            if ($LASTEXITCODE -ne 0) { throw "$name compilation failed (exit $LASTEXITCODE)." }
            & $mono $output
            if ($LASTEXITCODE -ne 0) { throw "$name acceptance failed (exit $LASTEXITCODE)." }
        }
    }
    finally {
        Pop-Location
    }
}
finally {
    foreach ($output in $generated) {
        if (Test-Path -LiteralPath $output -PathType Leaf) { Remove-Item -LiteralPath $output }
    }
    [System.IO.Directory]::Delete($work, $false)
}
Write-Host 'PASS all 3 XYBridge regression suites'
