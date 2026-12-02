# Builds CafeAudioPlugin.rpl and copies it to Assets/Plugins/WiiU (same steps as SdCardPlugin/build.ps1).
# sndcore2.a = AX (Sound 2, the one Unity's player links: both use the same AX).
$ErrorActionPreference = 'Stop'

# GHS_ROOT: the GHS MULTI install with cxppc.exe. CAFE_ROOT: the Cafe SDK (the folder with system\).
$G = $env:GHS_ROOT
$C = $env:CAFE_ROOT
if (-not $G -or -not $C) { throw 'Set GHS_ROOT to the GHS MULTI install and CAFE_ROOT to the Cafe SDK first.' }
$L = "$C\system\lib\ghs\cafe\NDEBUG"
$Out = 'CafeAudioPlugin'
$Dest = Join-Path $PSScriptRoot '..\..\Assets\Plugins\WiiU'

Push-Location $PSScriptRoot
try {
    New-Item -ItemType Directory -Force build, $Dest | Out-Null

    function Run($exe, [string[]]$argv) {
        & $exe @argv
        if ($LASTEXITCODE -ne 0) { throw "$exe failed ($LASTEXITCODE)" }
    }

    $flags = '-Ogeneral','-c','-cpu=espresso','-c99','--g++','-kanji=shiftjis','-sda=none','-X332','--no_implicit_include','-G','-dbg_source_root','.','--no_commons','-w','--no_exceptions'
    $defs  = '-DNDEV=1','-DCAFE=2','-DPLATFORM=CAFE','-DEPPC','-DNDEBUG'

    Run "$G\cxppc.exe" ($flags + @('-I', "$C\system\include", '-I', '.') + $defs + @('-o', 'build/main.o', 'main.cpp'))
    Run "$C\system\bin\tool\preprpl64.exe" @('-xall', '-log', "build/$Out.log", '-e', '__rpl_crt', '-o', "build/$Out.export.o", 'build/main.o')
    Run "$G\cxppc.exe" @("build/$Out.export.o", 'build/main.o', '-e', '__rpl_crt', '-relprog_cafe', "$C\system\include\cafe\eppc.Cafe.rpl.ld",
                         '-map', '-sda=none', '-nostartfile', "-L$L", "$L\rpl.a", "$L\coredyn.a", "$L\sndcore2.a", '-o', "build/$Out.elf")
    Run "$C\system\bin\tool\makerpl64.exe" @('-t', 'BUILD_TYPE=NDEBUG', '-zx', '-checknosda', '-nolib', '-s', '-dbg_source_root', (Join-Path $PSScriptRoot 'build'), "build/$Out.elf")

    Copy-Item "build\$Out.rpl" $Dest -Force
    Write-Host "Copied $Out.rpl to $((Resolve-Path $Dest).Path)"
}
finally {
    Pop-Location
}
