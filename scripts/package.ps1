# ArQ: pack the sd-server and sd-cli of the two built runtimes (sdcpp for 25xx, sdcpp21 for 2.1),
# the DLLs they need, the patches and a readme into one zip named after the version (two runtimes since v1.0.0).
# Does not build. The oneAPI and VC runtime DLLs go into bin\, so it runs on Windows without oneAPI.
# Usage: powershell -NoProfile -ExecutionPolicy Bypass -File scripts\package.ps1 -Version v0.1.0
# Makes: <Root>\dist\windows\<version>\ArQ-<version>-windows-x64-sycl.zip (stops if it exists; never overwrites)
param(
  [Parameter(Mandatory = $true)][string]$Version,
  [string]$Root = '',
  [string]$OneApi = 'C:\Program Files (x86)\Intel\oneAPI',
  [string]$VsRoot = 'C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools'
)
$ErrorActionPreference = 'Stop'
# In PowerShell 5.1 $PSScriptRoot is empty in param defaults, so it is set here
$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
if (-not $Root) { $Root = Split-Path -Parent $ScriptDir }
$ProgressPreference = 'SilentlyContinue'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
if ($Version -notmatch '^v\d+\.\d+\.\d+$') { throw "write the version like v0.1.0: $Version" }

# Name: ArQ-<version>-<OS>-<CPU>-<backend>. Folder: dist\<OS>\<version>\
$Os = 'windows'; $Cpu = 'x64'; $Backend = 'sycl'
$Name = "ArQ-$Version-$Os-$Cpu-$Backend"
$OutDir = Join-Path $Root "dist\$Os\$Version"
$Stage = Join-Path $OutDir $Name
$Zip = "$Stage.zip"
$Sd = Join-Path $Root 'sdcpp'
$Ggml = Join-Path $Sd 'ggml'
# Tree, patches and build .bat of each runtime, and the exe names in bin\ (the 2.1 ones get -qwen21)
$Runtimes = @(
  [ordered]@{ Key = 'qwen25xx'; Models = @('Qwen-Image-Edit-2509', 'Qwen-Image-Edit-2511', 'Qwen-Image-2512')
    Sd = $Sd; Patches = 'patches'; Build = 'build.bat'; Diff = @('sdcpp-tree.diff', 'ggml-tree.diff')
    Exes = [ordered]@{ 'sd-server.exe' = 'sd-server.exe'; 'sd-cli.exe' = 'sd-cli.exe' } },
  [ordered]@{ Key = 'qwen21'; Models = @('Qwen-Image-2.1', 'Wan-2.2')
    Sd = (Join-Path $Root 'sdcpp21'); Patches = 'patches\qwen21'; Build = 'build21.bat'; Diff = @('sdcpp21-tree.diff', 'ggml21-tree.diff')
    Exes = [ordered]@{ 'sd-server.exe' = 'sd-server-qwen21.exe'; 'sd-cli.exe' = 'sd-cli-qwen21.exe' } }
)
$Utf8 = New-Object Text.UTF8Encoding $false
$Utf8Bom = New-Object Text.UTF8Encoding $true

if (Test-Path -LiteralPath $Zip) { throw "already exists (never overwritten): $Zip" }
if (Test-Path -LiteralPath $Stage) { throw "a half-packed folder is left (look inside, then delete it by name): $Stage" }
foreach ($rt in $Runtimes) {
  foreach ($e in $rt.Exes.Keys) {
    $p = Join-Path $rt.Sd "build\bin\$e"
    if (-not (Test-Path -LiteralPath $p)) { throw "missing: $p (run $($rt.Build) first)" }
  }
}

function Get-LatestVersionDir([string]$Dir) {
  Get-ChildItem -LiteralPath $Dir -Directory | Where-Object { $_.Name -match '^\d+(\.\d+)+$' } |
    Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
}

# Run an external command without stopping on its stderr output
function Invoke-Native([scriptblock]$Block) {
  $old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
  try { & $Block } finally { $ErrorActionPreference = $old }
}

$MsvcVer = (Get-LatestVersionDir (Join-Path $VsRoot 'VC\Tools\MSVC')).Name
$DumpBin = Join-Path $VsRoot "VC\Tools\MSVC\$MsvcVer\bin\Hostx64\x64\dumpbin.exe"
$RedistVer = (Get-LatestVersionDir (Join-Path $VsRoot 'VC\Redist\MSVC')).Name
$CrtDir = Join-Path $VsRoot "VC\Redist\MSVC\$RedistVer\x64\Microsoft.VC143.CRT"
if (-not (Test-Path -LiteralPath $DumpBin)) { throw "dumpbin is missing: $DumpBin" }
if (-not (Test-Path -LiteralPath $CrtDir)) { throw "the VC runtime is missing: $CrtDir" }

# Where to look for DLLs, in this order. What is only in System32 (Windows, ze_loader of the GPU driver) is not packed
$Search = @()
foreach ($c in @('compiler', 'dnnl', 'mkl', 'tbb', 'umf', 'tcm')) {
  $d = Join-Path $OneApi "$c\latest\bin"
  if (Test-Path -LiteralPath $d) { $Search += $d }
}
$Search += $CrtDir

function Find-Dll([string]$Dll) {
  foreach ($d in $Search) {
    $p = Join-Path $d $Dll
    if (Test-Path -LiteralPath $p) {
      $it = Get-Item -LiteralPath $p
      if ($it.LinkType -eq 'SymbolicLink') {
        # compiler\bin\umf.dll of oneAPI and some others are links to other folders
        $t = @($it.Target)[0]
        if (-not [IO.Path]::IsPathRooted($t)) { $t = Join-Path $d $t }
        return $t
      }
      return $p
    }
  }
  return $null
}

function Get-Deps([string]$File) {
  Invoke-Native { & $DumpBin /nologo /dependents $File } |
    ForEach-Object { "$_".Trim() } | Where-Object { $_ -match '^[\w.\-]+\.dll$' }
}

# DLLs loaded at run time (dumpbin does not show them): SYCL's Unified Runtime and adapters, UMF, TBB helpers
$Dynamic = @('ur_loader.dll', 'ur_adapter_level_zero.dll', 'ur_adapter_level_zero_v2.dll',
  'umf.dll', 'tcm.dll', 'libhwloc-15.dll', 'tbbmalloc.dll')

$Picked = [ordered]@{}   # lower-case name -> source path
$System = New-Object System.Collections.Generic.List[string]
$Seen = @{}
$Queue = New-Object System.Collections.Queue
foreach ($rt in $Runtimes) { foreach ($e in $rt.Exes.Keys) { $Queue.Enqueue((Join-Path $rt.Sd "build\bin\$e")) } }
foreach ($d in $Dynamic) {
  $p = Find-Dll $d
  if (-not $p) { throw "not found: $d" }
  $Picked[$d.ToLower()] = $p; $Seen[$d.ToLower()] = $true; $Queue.Enqueue($p)
}
while ($Queue.Count -gt 0) {
  $f = $Queue.Dequeue()
  foreach ($dll in (Get-Deps $f)) {
    $k = $dll.ToLower()
    if ($Seen.ContainsKey($k)) { continue }
    $Seen[$k] = $true
    $p = Find-Dll $dll
    if ($p) { $Picked[$k] = $p; $Queue.Enqueue($p); continue }
    if ($k -like 'api-ms-win-*' -or $k -like 'ext-ms-*' -or (Test-Path -LiteralPath (Join-Path $env:WINDIR "System32\$dll"))) {
      $System.Add($dll); continue
    }
    throw "DLL not found: $dll (used by $f)"
  }
}

# --- Pack ---
$StageBin = Join-Path $Stage 'bin'
New-Item -ItemType Directory -Path $StageBin -Force | Out-Null
foreach ($rt in $Runtimes) {
  foreach ($e in $rt.Exes.Keys) { Copy-Item -LiteralPath (Join-Path $rt.Sd "build\bin\$e") -Destination (Join-Path $StageBin $rt.Exes[$e]) }
}
foreach ($k in $Picked.Keys) {
  $src = $Picked[$k]
  Copy-Item -LiteralPath $src -Destination (Join-Path $StageBin (Split-Path -Leaf $src))
}
foreach ($bat in Get-ChildItem -LiteralPath (Join-Path $ScriptDir 'pack') -Filter '*.bat') {
  Copy-Item -LiteralPath $bat.FullName -Destination $Stage
}
# Patches (patches\ for 25xx, patches\qwen21\ for 2.1, laid out as in the source)
foreach ($rt in $Runtimes) {
  $to = Join-Path $Stage $rt.Patches
  New-Item -ItemType Directory -Path $to -Force | Out-Null
  $rt.PatchFiles = @(Get-ChildItem -LiteralPath (Join-Path $Root $rt.Patches) -Filter '*.patch' | Sort-Object Name)
  if ($rt.PatchFiles.Count -eq 0) { throw "no patches: $(Join-Path $Root $rt.Patches)" }
  foreach ($p in $rt.PatchFiles) { Copy-Item -LiteralPath $p.FullName -Destination $to }
}

# The diff of the built trees themselves (a record for building the same thing again)
function Get-TreeDiff([string]$Dir) {
  $lines = @(Invoke-Native { git -C $Dir diff --ignore-submodules=all })
  foreach ($u in @(Invoke-Native { git -C $Dir ls-files --others --exclude-standard })) {
    $lines += @(Invoke-Native { git -C $Dir diff --no-index -- NUL $u })
  }
  ($lines -join "`n") + "`n"
}
$StageSource = Join-Path $Stage 'source'
New-Item -ItemType Directory -Path $StageSource -Force | Out-Null
foreach ($rt in $Runtimes) {
  [IO.File]::WriteAllText((Join-Path $StageSource $rt.Diff[0]), (Get-TreeDiff $rt.Sd), $Utf8)
  [IO.File]::WriteAllText((Join-Path $StageSource $rt.Diff[1]), (Get-TreeDiff (Join-Path $rt.Sd 'ggml')), $Utf8)
}

# RUNTIMES.json: which exe was built from which sd.cpp / ggml commit with which patches
function Get-CommitInfo([string]$Dir) {
  $h = "$(Invoke-Native { git -C $Dir rev-parse HEAD })".Trim()
  if ($h -notmatch '^[0-9a-f]{40}$') { throw "cannot read the commit: $Dir" }
  [ordered]@{ commit = $h; date = "$(Invoke-Native { git -C $Dir log -1 --format=%cs })".Trim() }
}
$Record = [ordered]@{ version = $Version; runtimes = @() }
foreach ($rt in $Runtimes) {
  $patches = @($rt.PatchFiles | ForEach-Object {
    [ordered]@{ file = ($rt.Patches.Replace('\', '/') + '/' + $_.Name)
      sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLower() }
  })
  $rt.SdInfo = Get-CommitInfo $rt.Sd
  $rt.GgmlInfo = Get-CommitInfo (Join-Path $rt.Sd 'ggml')
  $Record.runtimes += [ordered]@{
    runtime = $rt.Key; models = $rt.Models; server = $rt.Exes['sd-server.exe']; cli = $rt.Exes['sd-cli.exe']
    'stable-diffusion.cpp' = $rt.SdInfo; ggml = $rt.GgmlInfo; patches = $patches
  }
}
[IO.File]::WriteAllText((Join-Path $Stage 'RUNTIMES.json'), (($Record | ConvertTo-Json -Depth 8) + "`n"), $Utf8)

$StageLic = Join-Path $Stage 'licenses'
New-Item -ItemType Directory -Path $StageLic -Force | Out-Null
$ArqLicense = Join-Path $Root 'LICENSE'
if (-not (Test-Path -LiteralPath $ArqLicense)) { throw "missing: $ArqLicense" }
Copy-Item -LiteralPath $ArqLicense -Destination (Join-Path $StageLic 'ArQ-LICENSE.txt')
Copy-Item -LiteralPath (Join-Path $Sd 'LICENSE') -Destination (Join-Path $StageLic 'stable-diffusion.cpp-LICENSE.txt')
Copy-Item -LiteralPath (Join-Path $Ggml 'LICENSE') -Destination (Join-Path $StageLic 'ggml-LICENSE.txt')
$OneApiLicense = Get-ChildItem -LiteralPath (Join-Path $OneApi 'licensing') -Recurse -Filter 'license.htm' | Select-Object -First 1
if (-not $OneApiLicense) { throw "license.htm of oneAPI is missing: $OneApi\licensing" }
Copy-Item -LiteralPath $OneApiLicense.FullName -Destination (Join-Path $StageLic 'intel-oneapi-license.htm')

# License text of each thing packed (v0.15.0, for distribution). Stops if any is missing.
# scripts\pack\THIRD_PARTY_NOTICES.txt says which file has which license; it goes to the top of the zip
$LicenseFiles = [ordered]@{
  # Built into sd.cpp (thirdparty\)
  'darts-clone-LICENSE.txt'                  = Join-Path $Sd 'thirdparty\LICENSE.darts_clone.txt'
  'oniguruma-COPYING.txt'                    = Join-Path $Sd 'thirdparty\oniguruma\COPYING'
  'utf8proc-LICENSE.md'                      = Join-Path $Sd 'thirdparty\utf8proc\LICENSE.md'
  'libwebp-COPYING.txt'                      = Join-Path $Sd 'thirdparty\libwebp\COPYING'
  'libwebp-PATENTS.txt'                      = Join-Path $Sd 'thirdparty\libwebp\PATENTS'
  # oneAPI DLLs (bin\)
  'intel-compiler-redist.txt'                = Join-Path $OneApi 'compiler\latest\share\doc\compiler\credist.txt'
  'intel-compiler-third-party-programs.txt'  = Join-Path $OneApi 'compiler\latest\share\doc\compiler\licensing\c\third-party-programs.txt'
  'intel-umf-LICENSE.txt'                    = Join-Path $OneApi 'umf\latest\share\doc\umf\LICENSE.TXT'
  'intel-umf-third-party-programs.txt'       = Join-Path $OneApi 'umf\latest\share\doc\umf\licensing\third-party-programs.txt'
  'intel-tbb-license.txt'                    = Join-Path $OneApi 'tbb\latest\share\doc\tbb\licensing\license.txt'
  'intel-tbb-third-party-programs.txt'       = Join-Path $OneApi 'tbb\latest\share\doc\tbb\licensing\third-party-programs.txt'
  'intel-tcm-license.txt'                    = Join-Path $OneApi 'tcm\latest\share\doc\tcm\licensing\license.txt'
  'intel-tcm-third-party-programs.txt'       = Join-Path $OneApi 'tcm\latest\share\doc\tcm\licensing\third-party-programs.txt'
  'intel-dnnl-LICENSE.txt'                   = Join-Path $OneApi 'dnnl\latest\share\doc\dnnl\LICENSE'
  'intel-dnnl-third-party-programs.txt'      = Join-Path $OneApi 'dnnl\latest\share\doc\dnnl\THIRD-PARTY-PROGRAMS'
  'intel-mkl-license.rtf'                    = Join-Path $OneApi 'mkl\latest\share\doc\mkl\licensing\license.rtf'
  'intel-mkl-third-party-programs.txt'       = Join-Path $OneApi 'mkl\latest\share\doc\mkl\licensing\third-party-programs.txt'
}
# The license texts in the 2.1 tree must match the 25xx tree (if not, pack them under other names and list them in the notices)
foreach ($rt in $Runtimes) {
  $trees = @{ 'stable-diffusion.cpp-LICENSE.txt' = (Join-Path $Sd 'LICENSE'); 'ggml-LICENSE.txt' = (Join-Path $Ggml 'LICENSE') }
  foreach ($k in $LicenseFiles.Keys) { if ($LicenseFiles[$k].StartsWith("$Sd\")) { $trees[$k] = $LicenseFiles[$k] } }
  foreach ($k in $trees.Keys) {
    $other = Join-Path $rt.Sd $trees[$k].Substring($Sd.Length + 1)
    $a = [IO.File]::ReadAllText($trees[$k]) -replace "`r", ''
    if (-not (Test-Path -LiteralPath $other) -or ([IO.File]::ReadAllText($other) -replace "`r", '') -cne $a) {
      throw "license text differs from the 25xx tree: $other"
    }
  }
}
foreach ($k in $LicenseFiles.Keys) {
  $src = $LicenseFiles[$k]
  if (-not (Test-Path -LiteralPath $src)) { throw "license text is missing: $src ($k)" }
  Copy-Item -LiteralPath $src -Destination (Join-Path $StageLic $k)
}
$Notices = Join-Path $ScriptDir 'pack\THIRD_PARTY_NOTICES.txt'
if (-not (Test-Path -LiteralPath $Notices)) { throw "missing: $Notices" }
$NoticesText = [IO.File]::ReadAllText($Notices, [Text.Encoding]::UTF8)
[IO.File]::WriteAllText((Join-Path $Stage 'THIRD_PARTY_NOTICES.txt'), ($NoticesText -replace "(?<!`r)`n", "`r`n"), $Utf8)
# Every file in bin\ and licenses\ must be listed by name in THIRD_PARTY_NOTICES.txt
foreach ($f in @(Get-ChildItem -LiteralPath $StageBin -File) + @(Get-ChildItem -LiteralPath $StageLic -File)) {
  if ($NoticesText.IndexOf($f.Name, [StringComparison]::OrdinalIgnoreCase) -lt 0) {
    throw "not listed in THIRD_PARTY_NOTICES.txt: $($f.Name) (write its license there, then pack again)"
  }
}

# --- Readme ---
$Icx = Join-Path $OneApi 'compiler\latest\bin\icx.exe'
$IcxVer = @(Invoke-Native { & $Icx --version 2>&1 } | ForEach-Object { "$_" } | Where-Object { $_ -match 'Version' }) | Select-Object -First 1
$RuntimeLines = @(foreach ($rt in $Runtimes) {
  "[$($rt.Key)] $($rt.Models -join ' / ')"
  "- exe:     bin\$($rt.Exes['sd-server.exe']), bin\$($rt.Exes['sd-cli.exe'])"
  "- Built:   $((Get-Item -LiteralPath (Join-Path $rt.Sd 'build\bin\sd-server.exe')).LastWriteTime.ToString('yyyy-MM-dd HH:mm'))"
  "- sd.cpp:  $($rt.SdInfo.commit) ($($rt.SdInfo.date))"
  "- ggml:    $($rt.GgmlInfo.commit) ($($rt.GgmlInfo.date), the submodule of sd.cpp)"
  "- Patches (0001 on sd.cpp, 0002 on ggml):"
  foreach ($p in $rt.PatchFiles) { '  {0}\{1}  sha256 {2}' -f $rt.Patches, $p.Name, (Get-FileHash -LiteralPath $p.FullName -Algorithm SHA256).Hash.ToLower() }
  "- CMake:"
  Get-Content -LiteralPath (Join-Path $rt.Sd 'build\CMakeCache.txt') |
    Where-Object { $_ -match '^(CMAKE_BUILD_TYPE|SD_SYCL|GGML_SYCL_TARGET|GGML_SYCL_DEVICE_ARCH|GGML_SYCL_F16|GGML_SYCL_DNN|GGML_SYCL_GRAPH):' } |
    ForEach-Object { '  ' + ($_ -replace ':[A-Z]+=', '=') }
  ''
})
$Packed = (Get-Date).ToString('yyyy-MM-dd HH:mm')
$OsInfo = Get-CimInstance Win32_OperatingSystem
$OsVer = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion').DisplayVersion
$Gpus = @(Get-CimInstance Win32_VideoController | Where-Object { $_.Name -match 'Intel' -and $_.Name -match 'Arc' } |
  ForEach-Object { "$($_.Name) (driver $($_.DriverVersion))" })

function Show-From([string]$Path) {
  if ($Path.StartsWith($OneApi, [StringComparison]::OrdinalIgnoreCase)) { return 'oneAPI' + $Path.Substring($OneApi.Length) }
  if ($Path.StartsWith($VsRoot, [StringComparison]::OrdinalIgnoreCase)) { return 'VS2022 BuildTools' + $Path.Substring($VsRoot.Length) }
  return $Path
}
$DllLines = @($Picked.Keys | ForEach-Object { $s = $Picked[$_]; '  {0,-32} {1}' -f (Split-Path -Leaf $s), (Show-From (Split-Path -Parent $s)) })
$SysLines = @($System | Where-Object { $_ -notlike 'api-ms-win-*' } | Sort-Object)

$Readme = @"
ArQ $Version ($Os / $Cpu / $Backend)
$('=' * 40)

A SYCL (Intel GPU) engine for Qwen image editing.
sd-server and sd-cli, built with SYCL from patched stable-diffusion.cpp and ggml.
There are two runtimes, one for each model generation (RUNTIMES.json has their commits):
  sd-server.exe         Qwen-Image-Edit-2509 / 2511, Qwen-Image-2512
  sd-server-qwen21.exe  Qwen-Image 2.1 and models that keep its structure (turbo, fine-tuned, merged, LoRA),
                        and Wan 2.2 videos (5B, and 14B with its two models)
The DLLs they need are in bin\, so oneAPI does not have to be installed.

[Requirements]
- Windows 11 x64 (tested on $($OsInfo.Caption) $OsVer)
- An Intel GPU visible to Level Zero, and its driver
  (the driver puts the Level Zero loader ze_loader.dll in System32; it is not in this zip)
- Tested GPU: $($Gpus -join ' / ')
- oneAPI and Visual Studio are not needed (the VC runtime is in bin\ too)

[Usage] (in this folder)
  list_devices.bat
      List the GPUs (e.g. SYCL0 = Intel Arc Pro B50)
  start_server.bat 7861 --max-ram 36 --max-vram "SYCL0=14"
      Start sd-server on 127.0.0.1:7861. Weights stay in main memory once read
  start_server21.bat 7862 --max-ram 40 --max-vram "SYCL0=13"
      Start the 2.1 runtime on 127.0.0.1:7862
      (on a 16 GB GPU do not run jobs on both at the same time; VRAM runs out)
  run_cli.bat t.dgl image.png  /  run_cli21.bat t.dgl image.png
      Run a DGL script once with sd-cli (for tests; the 21 one uses the 2.1 runtime)
- ARQ_MODEL_DIR is the folder of the weights (default: models in this folder)
- ONEAPI_DEVICE_SELECTOR chooses the GPU (default level_zero:0)
- Images go to work\output\
- sd-server.exe and sd-cli.exe keep small precomputed values in bin\mod-cache\ (at most 512 MB; made on the first job, safe to delete)
- qwen_edit.py of ArQ makes the requests (DGL) and sends them to sd-server (it is not in this zip)
- sd-server has no key, so do not open it to the LAN. From another machine, forward the port with ssh -L

[Build]
- Name:      $Name
- Version:   $Version
- Packed:    $Packed
- Compiler:  $IcxVer
                MSVC $MsvcVer (VS2022 BuildTools), VC runtime $RedistVer
- source\ has the diffs of the built trees (sdcpp21-tree.diff and ggml21-tree.diff are the 2.1 ones)

$($RuntimeLines -join "`r`n")
[Contents]
  bin\              sd-server and sd-cli of both runtimes, and the DLLs they share
  RUNTIMES.json     the sd.cpp / ggml commits and patches of each runtime
  patches\          patches for sd.cpp and ggml (to build again; qwen21\ is for 2.1)
  source\           diffs of the built trees
  licenses\         license texts: ArQ, stable-diffusion.cpp, ggml (MIT), bundled libraries, oneAPI
  THIRD_PARTY_NOTICES.txt  where each file comes from and its license
  SHA256SUMS.txt    sha256 of the files

[DLLs in bin\ and where they came from]
$($DllLines -join "`r`n")

[DLLs not included] (Windows and the GPU driver have them)
  $($SysLines -join ', ')
  and api-ms-win-crt-* (the UCRT of Windows)
"@
[IO.File]::WriteAllText((Join-Path $Stage 'README.txt'), ($Readme -replace "(?<!`r)`n", "`r`n"), $Utf8Bom)

# For distribution, no file may have the user folder (the name) of this machine (v0.15.0).
# Stops if one does (builds keep it out of __FILE__ with strip_paths.cmake, see build.bat)
. (Join-Path $ScriptDir 'pack_check.ps1')
foreach ($f in (Get-ChildItem -LiteralPath $Stage -Recurse -File)) { Assert-NoUserPath $f.FullName }

# sha256 of the files (README.txt too, but not SHA256SUMS.txt itself)
$StageFull = (Get-Item -LiteralPath $Stage).FullName
$Sums = @(Get-ChildItem -LiteralPath $StageFull -Recurse -File | Sort-Object FullName | ForEach-Object {
  '{0}  {1}' -f (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLower(), $_.FullName.Substring($StageFull.Length + 1).Replace('\', '/')
})
[IO.File]::WriteAllText((Join-Path $Stage 'SHA256SUMS.txt'), (($Sums -join "`r`n") + "`r`n"), $Utf8)

# Zip. CreateFromDirectory of PowerShell 5.1 writes \ separators (broken on Mac and Linux), so the entries
# are added one by one with / names. Afterwards the staging folder is deleted by name
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$ZipStream = [IO.File]::Open($Zip, [IO.FileMode]::CreateNew)
$Archive = New-Object IO.Compression.ZipArchive($ZipStream, [IO.Compression.ZipArchiveMode]::Create)
try {
  foreach ($f in (Get-ChildItem -LiteralPath $StageFull -Recurse -File | Sort-Object FullName)) {
    $entry = $Name + '/' + $f.FullName.Substring($StageFull.Length + 1).Replace('\', '/')
    [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($Archive, $f.FullName, $entry, [IO.Compression.CompressionLevel]::Optimal)
  }
} finally { $Archive.Dispose(); $ZipStream.Dispose() }
Remove-Item -LiteralPath $StageFull -Recurse
$ZipItem = Get-Item -LiteralPath $Zip
$ZipHash = (Get-FileHash -LiteralPath $Zip -Algorithm SHA256).Hash.ToLower()
[IO.File]::WriteAllText("$Zip.sha256", "$ZipHash  $Name.zip`n", $Utf8)
Write-Host ("zip: {0} ({1:N1} MB)" -f $ZipItem.FullName, ($ZipItem.Length / 1MB))
Write-Host "sha256: $ZipHash"
Write-Host ("DLLs: {0}  not included: {1}" -f $Picked.Count, ($SysLines -join ', '))
