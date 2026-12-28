param(
    [string]$Configuration = 'Release',
    [switch]$Force
)

$ErrorActionPreference = 'Stop'

$root = $PSScriptRoot
$srcDir = Join-Path $root 'src'
$outDir = Join-Path $root "bin\x64\$Configuration"
$objDir = Join-Path $outDir 'obj'
$dllPath = Join-Path $outDir 'TrustStar.ModuleOptimizer.Native.dll'

$sources = @(
    (Join-Path $srcDir 'module_optimizer_api.cpp'),
    (Join-Path $srcDir 'module_optimizer.cpp'),
    (Join-Path $srcDir 'module_optimizer_opencl.cpp')
)
$headers = @(
    (Join-Path $srcDir 'module_optimizer_api.h'),
    (Join-Path $srcDir 'module_optimizer.h'),
    (Join-Path $srcDir 'simple_thread_pool.h')
)

if (-not $Force -and (Test-Path -LiteralPath $dllPath)) {
    $dllTime = (Get-Item -LiteralPath $dllPath).LastWriteTimeUtc
    $latestSource = ($sources + $headers | ForEach-Object { (Get-Item -LiteralPath $_).LastWriteTimeUtc } | Measure-Object -Maximum).Maximum
    if ($dllTime -ge $latestSource) {
        Write-Host "[native] up to date: $dllPath"
        exit 0
    }
}

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$vsPath = $null
if (Test-Path -LiteralPath $vswhere) {
    $vsPath = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath 2>$null | Select-Object -First 1
}
if ([string]::IsNullOrWhiteSpace($vsPath)) {
    $candidates = @(
        'C:\Program Files\Microsoft Visual Studio\2022\Community',
        'C:\Program Files\Microsoft Visual Studio\2022\Professional',
        'C:\Program Files\Microsoft Visual Studio\2022\Enterprise',
        'C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools'
    )
    $vsPath = $candidates | Where-Object { Test-Path -LiteralPath (Join-Path $_ 'VC\Auxiliary\Build\vcvars64.bat') } | Select-Object -First 1
}
if ([string]::IsNullOrWhiteSpace($vsPath)) {
    throw 'Visual Studio C++ build tools were not found. Install the Desktop development with C++ workload.'
}

$vcvars = Join-Path $vsPath 'VC\Auxiliary\Build\vcvars64.bat'
if (-not (Test-Path -LiteralPath $vcvars)) {
    throw "vcvars64.bat was not found: $vcvars"
}

New-Item -ItemType Directory -Path $objDir -Force | Out-Null

$quote = { param($value) '"' + ($value -replace '"', '\"') + '"' }
$clArgs = @(
    '/nologo',
    '/O2',
    '/std:c++17',
    '/utf-8',
    '/EHsc',
    '/MD',
    '/arch:AVX2',
    '/LD',
    '/DNDEBUG',
    '/DMODULE_OPTIMIZER_NATIVE_EXPORTS',
    ('/I' + (& $quote $srcDir)),
    ('/Fe' + (& $quote $dllPath)),
    ('/Fo' + (& $quote ($objDir + '\\'))),
    ('/Fd' + (& $quote (Join-Path $objDir 'TrustStar.ModuleOptimizer.Native.pdb')))
) + ($sources | ForEach-Object { & $quote $_ }) + @(
    '/link',
    ('/IMPLIB:' + (& $quote (Join-Path $objDir 'TrustStar.ModuleOptimizer.Native.lib')))
)

$commandLine = 'call ' + (& $quote $vcvars) + ' >nul && cl.exe ' + ($clArgs -join ' ')
$output = & cmd.exe /d /s /c $commandLine 2>&1
$exitCode = $LASTEXITCODE
if ($output) { $output | ForEach-Object { Write-Host $_ } }
if ($exitCode -ne 0) {
    throw "Native module optimizer build failed (exit $exitCode)."
}
if (-not (Test-Path -LiteralPath $dllPath)) {
    throw "Native module optimizer build did not produce: $dllPath"
}
Write-Host "[native] built: $dllPath"