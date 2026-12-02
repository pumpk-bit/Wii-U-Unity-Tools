# Builds build\SparkCapturePlugin.rpl. Same steps as GpuTimerPlugin/build.ps1, plus vpad.a.
# -InstallTo <Unity project folder> copies the RPL (and a Wii U-only .meta, if none exists) into its Assets\Plugins\WiiU.
param([string]$InstallTo)
$ErrorActionPreference = 'Stop'

# GHS_ROOT: the GHS MULTI install with cxppc.exe. CAFE_ROOT: the Cafe SDK (the folder with system\).
$G = $env:GHS_ROOT
$C = $env:CAFE_ROOT
if (-not $G -or -not $C) { throw 'Set GHS_ROOT to the GHS MULTI install and CAFE_ROOT to the Cafe SDK first.' }
$L = "$C\system\lib\ghs\cafe\NDEBUG"
$Out = 'SparkCapturePlugin'

Push-Location $PSScriptRoot
try {
    New-Item -ItemType Directory -Force build | Out-Null

    function Run($exe, [string[]]$argv) {
        & $exe @argv
        if ($LASTEXITCODE -ne 0) { throw "$exe failed ($LASTEXITCODE)" }
    }

    $flags = '-Ogeneral','-c','-cpu=espresso','-c99','--g++','-kanji=shiftjis','-sda=none','-X332','--no_implicit_include','-G','-dbg_source_root','.','--no_commons','-w','--no_exceptions'
    $defs  = '-DNDEV=1','-DCAFE=2','-DPLATFORM=CAFE','-DEPPC','-DNDEBUG'

    Run "$G\cxppc.exe" ($flags + @('-I', "$C\system\include", '-I', '.') + $defs + @('-o', 'build/main.o', 'main.cpp'))
    Run "$C\system\bin\tool\preprpl64.exe" @('-xall', '-log', "build/$Out.log", '-e', '__rpl_crt', '-o', "build/$Out.export.o", 'build/main.o')
    Run "$G\cxppc.exe" @("build/$Out.export.o", 'build/main.o', '-e', '__rpl_crt', '-relprog_cafe', "$C\system\include\cafe\eppc.Cafe.rpl.ld",
                         '-map', '-sda=none', '-nostartfile', "-L$L", "$L\rpl.a", "$L\coredyn.a", "$L\gx2.a", "$L\vpad.a", '-o', "build/$Out.elf")
    Run "$C\system\bin\tool\makerpl64.exe" @('-t', 'BUILD_TYPE=NDEBUG', '-zx', '-checknosda', '-nolib', '-s', '-dbg_source_root', (Join-Path $PSScriptRoot 'build'), "build/$Out.elf")
    Write-Host "Built $((Resolve-Path "build\$Out.rpl").Path)"

    if ($InstallTo) {
        $dest = Join-Path $InstallTo 'Assets\Plugins\WiiU'
        New-Item -ItemType Directory -Force $dest | Out-Null
        Copy-Item "build\$Out.rpl" $dest -Force
        $meta = Join-Path $dest "$Out.rpl.meta"
        if (-not (Test-Path $meta)) {
            $guid = [guid]::NewGuid().ToString('N')
            $template = Get-Content (Join-Path $PSScriptRoot 'plugin.meta.template') -Raw
            [IO.File]::WriteAllText($meta, $template.Replace('{GUID}', $guid))
        }
        Write-Host "Copied $Out.rpl to $((Resolve-Path $dest).Path)"
    }
}
finally {
    Pop-Location
}
