[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$FfmpegExecutable,
    [string]$SdeExecutable,
    [string]$QemuExecutable,
    [string]$QemuLoader,
    [string]$QemuLibraryPath,
    [switch]$NativeBaseline
)

$ErrorActionPreference = 'Stop'
$ffmpeg = (Get-Item -LiteralPath $FfmpegExecutable -ErrorAction Stop).FullName
if (@(@($SdeExecutable, $QemuExecutable, $NativeBaseline) | Where-Object { $_ }).Count -gt 1) {
    throw 'Choose SDE, QEMU or native restricted CPU, not more than one.'
}
if (($QemuLoader -or $QemuLibraryPath) -and (-not $QemuExecutable -or -not $QemuLoader -or -not $QemuLibraryPath)) {
    throw 'QEMU loader and library path must be specified together with QEMU.'
}
if ($SdeExecutable) { $sde = (Get-Item -LiteralPath $SdeExecutable -ErrorAction Stop).FullName }
if ($QemuExecutable) {
    if (-not $IsLinux) { throw 'QEMU user-mode AVS2 verification requires Linux.' }
    $qemu = (Get-Item -LiteralPath $QemuExecutable -ErrorAction Stop).FullName
    if ($QemuLoader) {
        $loader = (Get-Item -LiteralPath $QemuLoader -ErrorAction Stop).FullName
        $libraries = (Get-Item -LiteralPath $QemuLibraryPath -ErrorAction Stop).FullName
    }
}
if ($NativeBaseline) {
    if ([System.Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture -ne 'X64' -or
        -not [System.Runtime.Intrinsics.X86.X86Base]::IsSupported) {
        throw 'Native baseline requires an x64 CPU with CPUID available (do not disable managed intrinsics).'
    }
    # CPUID reports physical/virtual CPU support even when the OS has not
    # enabled AVX state. .NET Avx.IsSupported alone can be disabled by an env var.
    $leaf1 = [System.Runtime.Intrinsics.X86.X86Base]::CpuId(1, 0)
    if (($leaf1.Item3 -band 0x10000000) -ne 0) { throw 'Native baseline requires a CPU without AVX.' }
}
$work = Join-Path ([IO.Path]::GetTempPath()) ('organessonium-avs2-' + [Guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $work
function Invoke-Ffmpeg([string]$Cpu, [string[]]$Arguments) {
    if ($Cpu -eq 'native') { & $ffmpeg @Arguments | Out-Host }
    elseif ($QemuExecutable) {
        $argsForQemu = @('-cpu', $Cpu)
        if ($QemuLoader) { $argsForQemu += @($loader, '--library-path', $libraries) }
        & $qemu @argsForQemu $ffmpeg @Arguments | Out-Host
    }
    else {
        # Keep chip checking fatal, even if an SDE version changes its defaults.
        # Do not disable checks for AVX/AVX2 to accommodate host libraries.
        & $sde "-$Cpu" '-chip_check_die' '1' '-xsave_by_host' '1' '--' $ffmpeg @Arguments | Out-Host
    }
    if ($LASTEXITCODE -ne 0) { throw "AVS2 regression failed ($Cpu, exit $LASTEXITCODE)." }
}
function Encode-Avs2([string]$Cpu, [string]$Output) {
    Invoke-Ffmpeg $Cpu @('-nostdin','-v','error','-y','-f','lavfi','-i','testsrc2=size=256x256:rate=25',
        '-frames:v','12','-an','-c:v','libxavs2','-threads','1','-pix_fmt','yuv420p','-speed_level','9','-f','avs2',$Output)
    if ((Get-Item -LiteralPath $Output).Length -le 0) { throw 'AVS2 encoder produced an empty stream.' }
}
function Decode-Avs2([string]$Cpu, [string]$InputFile, [string]$Output) {
    Invoke-Ffmpeg $Cpu @('-nostdin','-v','error','-y','-threads','1','-f','avs2','-c:v','libdavs2','-i',$InputFile,
        '-map','0:v:0','-f','framemd5',$Output)
    $frames = @(Get-Content -LiteralPath $Output | Where-Object { $_ -match '^\s*\d+,' })
    if ($frames.Count -ne 12) { throw "AVS2 decoder returned $($frames.Count)/12 frames ($Cpu)." }
    return @($frames | ForEach-Object { ($_ -split ',')[-1].Trim() })
}
try {
    $stream = Join-Path $work 'reference.avs2'
    Encode-Avs2 'native' $stream
    $reference = @(Decode-Avs2 'native' $stream (Join-Path $work 'native.md5'))
    if ($SdeExecutable -or $QemuExecutable) {
        # Nehalem (no AVX) and Sandy Bridge (AVX but no AVX2). Encoding and
        # decoding must both work, not merely print the FFmpeg version.
        $profiles = if ($QemuExecutable) { @('Nehalem', 'SandyBridge') } else { @('nhm', 'snb') }
        foreach ($cpu in $profiles) {
            $decoded = @(Decode-Avs2 $cpu $stream (Join-Path $work "$cpu-reference.md5"))
            if (($reference -join ',') -ne ($decoded -join ',')) { throw "AVS2 decoded frame hashes differ ($cpu)." }
            $encoded = Join-Path $work "$cpu.avs2"
            Encode-Avs2 $cpu $encoded
            $native = @(Decode-Avs2 'native' $encoded (Join-Path $work "$cpu-native.md5"))
            $restricted = @(Decode-Avs2 $cpu $encoded (Join-Path $work "$cpu-restricted.md5"))
            if (($native -join ',') -ne ($restricted -join ',')) { throw "AVS2 encoded stream hashes differ ($cpu)." }
        }
        $emulator = if ($QemuExecutable) { 'QEMU' } else { 'SDE' }
        Write-Output "PASS: AVS2 encoder/decoder on native, Nehalem and Sandy Bridge $emulator profiles."
    }
    elseif ($NativeBaseline) { Write-Output 'PASS: AVS2 encoder/decoder on native x64 without AVX.' }
    else { Write-Output 'PASS: AVS2 native round trip; restricted-CPU compatibility NOT verified.' }
}
finally { Remove-Item -LiteralPath $work -Recurse -Force }
