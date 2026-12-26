# ArQ UI: build the window app ArQ-UI.exe (one exe that runs without .NET installed) and zip it in one folder with the
# sd-server and DLLs of the ArQ zip of the same version. Does not build sd-server (uses bin\ of the zip from package.bat).
# Usage: powershell -NoProfile -ExecutionPolicy Bypass -File scripts\package_ui.ps1 -Version v0.13.0
# Makes: <Root>\dist\windows\<version>\ArQ-UI-<version>-windows-x64.zip (stops if it exists; never overwrites)
#        In it is one folder, ArQ-UI, without the version: an update replaces the files in it and keeps its name
# Needs: <Root>\dist\windows\<version>\ArQ-<version>-windows-x64-sycl.zip (package.bat <version> first), <Root>\ui\ (C# source), .NET SDK 10
param(
  [Parameter(Mandatory = $true)][string]$Version,
  [string]$Root = '',
  [string]$Dotnet = 'dotnet',
  # Only for tests: where to put the zip (default dist\windows\<version>)
  [string]$OutDir = ''
)
$ErrorActionPreference = 'Stop'
$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
if (-not $Root) { $Root = Split-Path -Parent $ScriptDir }
$ProgressPreference = 'SilentlyContinue'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
if ($Version -notmatch '^v(\d+\.\d+\.\d+)$') { throw "write the version like v0.13.0: $Version" }
$Plain = $Matches[1]

$Name = "ArQ-UI-$Version-windows-x64"
# The top folder of the zip. The update of ArQ UI (ui\ArQ.UI.Core\Updates.cs) takes only a zip with this one
$Folder = 'ArQ-UI'
$DistDir = Join-Path $Root "dist\windows\$Version"
if (-not $OutDir) { $OutDir = $DistDir }
New-Item -ItemType Directory -Path $OutDir -Force | Out-Null
$Stage = Join-Path $OutDir $Folder
$Zip = Join-Path $OutDir "$Name.zip"
$EngineName = "ArQ-$Version-windows-x64-sycl"
$EngineZip = Join-Path $DistDir "$EngineName.zip"
$Project = Join-Path $Root 'ui\ArQ.UI\ArQ.UI.csproj'
$Publish = Join-Path $Root "work\arqui-publish\$Version"
$Utf8 = New-Object Text.UTF8Encoding $false
$Utf8Bom = New-Object Text.UTF8Encoding $true

if (Test-Path -LiteralPath $Zip) { throw "already exists (never overwritten): $Zip" }
if (Test-Path -LiteralPath $Stage) { throw "a half-packed folder is left (look inside, then delete it by name): $Stage" }
if (-not (Test-Path -LiteralPath $EngineZip)) { throw "missing: $EngineZip (run scripts\package.bat $Version first)" }
if (-not (Test-Path -LiteralPath $Project)) { throw "missing: $Project" }
if (Test-Path -LiteralPath $Publish) { throw "an earlier publish is left (look inside, then delete it by name): $Publish" }

function Invoke-Native([scriptblock]$Block) {
  $old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
  try { & $Block } finally { $ErrorActionPreference = $old }
}

# --- ArQ-UI.exe (one self-contained exe) ---
# No PDB, so the exe does not get its path, a folder of this machine (v0.15.0)
Invoke-Native { & $Dotnet publish $Project -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:DebugType=none -p:DebugSymbols=false -o $Publish --nologo } | Write-Host
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }
$Exe = Join-Path $Publish 'ArQ-UI.exe'
if (-not (Test-Path -LiteralPath $Exe)) { throw "ArQ-UI.exe was not made: $Publish" }
# A DLL beside the exe would be missing in the zip (packed in the exe it would be unzipped to %TEMP% on the user's PC)
$Beside = @(Get-ChildItem -LiteralPath $Publish -Recurse -File | Where-Object { $_.Name -ne 'ArQ-UI.exe' })
if ($Beside.Count) { throw "publish made more than ArQ-UI.exe: $($Beside.Name -join ', ')" }
$ExeVer = (Get-Item -LiteralPath $Exe).VersionInfo.ProductVersion
if (-not $ExeVer.StartsWith($Plain)) { throw "ArQ-UI.exe is version $ExeVer, not $Version (see Version in ui\ArQ.UI\ArQ.UI.csproj and ui\ArQ.UI.Core\AppVersion.cs)" }

# --- Pack ---
New-Item -ItemType Directory -Path $Stage -Force | Out-Null
Copy-Item -LiteralPath $Exe -Destination $Stage
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$Engine = Join-Path $Stage 'engine'
$Lic = Join-Path $Stage 'licenses'
New-Item -ItemType Directory -Path $Engine, $Lic -Force | Out-Null
$EngineReadme = ''
$In = [IO.Compression.ZipFile]::OpenRead($EngineZip)
try {
  foreach ($e in $In.Entries) {
    if ($e.FullName.EndsWith('/')) { continue }
    $rel = $e.FullName.Substring($EngineName.Length + 1)
    if ($rel -like 'bin/*' -and $e.Name -notlike 'sd-cli*.exe') {
      [IO.Compression.ZipFileExtensions]::ExtractToFile($e, (Join-Path $Engine $e.Name))
    } elseif ($rel -like 'licenses/*') {
      [IO.Compression.ZipFileExtensions]::ExtractToFile($e, (Join-Path $Lic $e.Name))
    } elseif ($rel -eq 'RUNTIMES.json') {
      [IO.Compression.ZipFileExtensions]::ExtractToFile($e, (Join-Path $Engine $e.Name))
    } elseif ($rel -eq 'THIRD_PARTY_NOTICES.txt') {
      [IO.Compression.ZipFileExtensions]::ExtractToFile($e, (Join-Path $Stage $e.Name))
    } elseif ($rel -eq 'README.txt') {
      $r = New-Object IO.StreamReader($e.Open(), [Text.Encoding]::UTF8)
      try { $EngineReadme = $r.ReadToEnd() } finally { $r.Dispose() }
    }
  }
} finally { $In.Dispose() }
# The sd-server of both runtimes and their record (v1.0.0)
foreach ($n in @('sd-server.exe', 'sd-server-qwen21.exe', 'RUNTIMES.json')) {
  if (-not (Test-Path -LiteralPath (Join-Path $Engine $n))) { throw "$n is not in the zip: $EngineZip" }
}
[IO.File]::WriteAllText((Join-Path $Engine 'ArQ-engine-README.txt'), $EngineReadme, $Utf8Bom)
if (-not (Test-Path -LiteralPath (Join-Path $Stage 'THIRD_PARTY_NOTICES.txt'))) { throw "THIRD_PARTY_NOTICES.txt is not in the engine zip (pack it again with package.bat of v0.15.0 or later): $EngineZip" }
# License texts of the .NET runtime inside the exe (from the runtime pack in the NuGet folder; v0.15.0)
$NuGet = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE '.nuget\packages' }
$RtPack = Get-ChildItem -LiteralPath (Join-Path $NuGet 'microsoft.netcore.app.runtime.win-x64') -Directory |
  Where-Object { $_.Name -match '^\d+(\.\d+)+$' -and (Test-Path -LiteralPath (Join-Path $_.FullName 'THIRD-PARTY-NOTICES.TXT')) } |
  Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
if (-not $RtPack) { throw "the .NET runtime pack is missing: $NuGet\microsoft.netcore.app.runtime.win-x64" }
Copy-Item -LiteralPath (Join-Path $RtPack.FullName 'LICENSE.TXT') -Destination (Join-Path $Lic 'dotnet-LICENSE.txt')
Copy-Item -LiteralPath (Join-Path $RtPack.FullName 'THIRD-PARTY-NOTICES.TXT') -Destination (Join-Path $Lic 'dotnet-THIRD-PARTY-NOTICES.txt')
# Every file in licenses\ and engine\ must be listed by name in THIRD_PARTY_NOTICES.txt
$NoticesText = [IO.File]::ReadAllText((Join-Path $Stage 'THIRD_PARTY_NOTICES.txt'), [Text.Encoding]::UTF8)
foreach ($f in @(Get-ChildItem -LiteralPath $Lic -File) + @(Get-ChildItem -LiteralPath $Engine -File)) {
  if ($f.Name -eq 'ArQ-engine-README.txt') { continue }
  if ($NoticesText.IndexOf($f.Name, [StringComparison]::OrdinalIgnoreCase) -lt 0) { throw "not listed in THIRD_PARTY_NOTICES.txt: $($f.Name)" }
}

$Packed = (Get-Date).ToString('yyyy-MM-dd HH:mm')
$EngineHash = (Get-FileHash -LiteralPath $EngineZip -Algorithm SHA256).Hash.ToLower()
$Readme = @"
ArQ UI $Version (Windows x64, Intel Arc GPU)
$('=' * 44)

[English]
1. Unzip this folder anywhere and double-click ArQ-UI.exe. No Python or .NET is needed.
   The window "ArQ UI" opens and starts the bundled sd-server (engine\, 127.0.0.1 only).
2. Choose the model folder: the StabilityMatrix "Data\Models" folder or the ComfyUI "models" folder.
   ArQ UI finds the Qwen-Image models by name. Missing ones are listed with the file name and folder:
   download them with StabilityMatrix.
     Qwen-Image-2512 (text to image): DiffusionModels\qwen_image_2512_*.safetensors
     Qwen-Image-Edit: DiffusionModels\qwen_image_edit_*.safetensors or StableDiffusion\Qwen-Rapid-AIO-*.safetensors
     Text encoder: TextEncoders\qwen_2.5_vl_7b_*.safetensors   VAE: VAE\qwen_image_vae.safetensors
     Qwen-Image 2.1 (text to image and edit) and models derived from it, told apart by the file itself:
       DiffusionModels\qwen_image_2.1*.safetensors (or .gguf)
       TextEncoders\qwen3vl_8b_*.safetensors   VAE\qwen_image_2.1_vae*.safetensors
     Wan 2.2 (videos): the files of ComfyUI's Wan 2.2 workflows. The Video tab lists the ones that are missing.
   ArQ UI starts the engine that fits the chosen model and restarts it when the generation changes.
3. Write a prompt, pick LoRAs, steps, images and size, and press Generate.
   On the Video tab, a prompt or an image to start from is enough. It says about how many minutes the video takes.
- Needs: Windows 11 x64, an Intel Arc GPU with its driver (Level Zero), 64 GB of RAM is comfortable.
- The API and MCP (for agent apps) work only while ArQ UI is open. See README.md of ArQ for details.
- "Check for updates" looks for a newer release on GitHub, and "Update" replaces the files of this folder with it.
  ArQ UI contacts GitHub only when you click them.
- Settings, logs and caches are in the folder "data" next to ArQ-UI.exe. To uninstall, close ArQ UI and delete this folder;
  only the images you made are elsewhere (the output folder). data\settings.json has your API key: do not share it.

[日本語]
1. このフォルダをどこかに広げて、ArQ-UI.exe をダブルクリックする。Python も .NET も要らない。
   「ArQ UI」の窓が開き、いっしょに入っている sd-server（engine\、127.0.0.1 だけで待つ）が立ち上がる。
2. モデルの置き場を選ぶ。StabilityMatrix の「Data\Models」か、ComfyUI の「models」のフォルダ。
   Qwen-Image のモデルを名前で見つけて自動で入れる。ないものは、ファイルの名前と置かれるフォルダが出るので、
   StabilityMatrix でダウンロードしてきてね。
   Qwen-Image 2.1 とその派生は、ファイルの中を見て見分ける。選んだモデルに合うエンジンを自動で立て、
   25xx と 2.1 を替えたときは立て直す（少し待つ）。
   動画（Wan 2.2）は、ComfyUI の Wan 2.2 のワークフローと同じファイルを使う。足りないものは「動画」のタブに出る。
3. プロンプト・LoRA・ステップ数・枚数・大きさを選んで「生成」を押す。
   「動画」のタブでは、プロンプトか、はじめの絵だけで作れる。かかる時間の目安も出る。
- 動く環境: Windows 11 x64・Intel Arc の GPU とドライバー（Level Zero）。メインメモリは 64GB あると楽。
- API と MCP（エージェントのアプリから）は、ArQ UI を開いている間だけ使える。くわしくは ArQ の README.md。
- 「更新を確認」で GitHub の新しい版を確かめ、「更新する」でこのフォルダの中身を入れ替える。押したときだけ通信する。
- 設定・記録・キャッシュは、ArQ-UI.exe のとなりの「data」フォルダに入る。やめるときは、ArQ UI を閉じてこのフォルダを捨てるだけ。
  作った絵だけは別の場所（出力先）に残る。data\settings.json には API のキーが入っているので、人に渡さない。

[Build]
- Name:        $Name
- Packed:      $Packed
- ArQ UI:      ArQ-UI.exe $ExeVer (.NET self-contained, single file)
- Engine:      $EngineName.zip (sha256 $EngineHash), bin\ without sd-cli -> engine\
               (engine\ArQ-engine-README.txt is its README: sd.cpp / ggml commits, DLLs)

[Contents]
  ArQ-UI.exe        the window
  engine\           sd-server.exe (Qwen-Image-Edit-2509/2511, Qwen-Image-2512), sd-server-qwen21.exe
                    (Qwen-Image 2.1, Wan 2.2 videos) and the DLLs they need (oneAPI / SYCL / VC runtime).
                    RUNTIMES.json: the sd.cpp / ggml commits and patches of each
  licenses\         license texts: ArQ, stable-diffusion.cpp, ggml, bundled libraries, Intel oneAPI, .NET
  THIRD_PARTY_NOTICES.txt  where each file comes from and its license
  SHA256SUMS.txt    sha256 of the files
  data\             (made by ArQ UI, not in the zip) settings, logs and caches
"@
[IO.File]::WriteAllText((Join-Path $Stage 'README.txt'), ($Readme -replace "(?<!`r)`n", "`r`n"), $Utf8Bom)

# For distribution, no file may have the user folder (the name) of this machine (v0.15.0; UTF-16 too in the exe)
. (Join-Path $ScriptDir 'pack_check.ps1')
foreach ($f in (Get-ChildItem -LiteralPath $Stage -Recurse -File)) { Assert-NoUserPath $f.FullName -Utf16:($f.Name -eq 'ArQ-UI.exe') }

$StageFull = (Get-Item -LiteralPath $Stage).FullName
$Sums = @(Get-ChildItem -LiteralPath $StageFull -Recurse -File | Sort-Object FullName | ForEach-Object {
  '{0}  {1}' -f (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLower(), $_.FullName.Substring($StageFull.Length + 1).Replace('\', '/')
})
[IO.File]::WriteAllText((Join-Path $Stage 'SHA256SUMS.txt'), (($Sums -join "`r`n") + "`r`n"), $Utf8)

# Zip (with / separators). Afterwards the staging folder and the publish folder are deleted by name
$ZipStream = [IO.File]::Open($Zip, [IO.FileMode]::CreateNew)
$Archive = New-Object IO.Compression.ZipArchive($ZipStream, [IO.Compression.ZipArchiveMode]::Create)
try {
  foreach ($f in (Get-ChildItem -LiteralPath $StageFull -Recurse -File | Sort-Object FullName)) {
    $entry = $Folder + '/' + $f.FullName.Substring($StageFull.Length + 1).Replace('\', '/')
    [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($Archive, $f.FullName, $entry, [IO.Compression.CompressionLevel]::Optimal)
  }
} finally { $Archive.Dispose(); $ZipStream.Dispose() }
Remove-Item -LiteralPath $StageFull -Recurse
Remove-Item -LiteralPath $Publish -Recurse
$ZipItem = Get-Item -LiteralPath $Zip
$ZipHash = (Get-FileHash -LiteralPath $Zip -Algorithm SHA256).Hash.ToLower()
[IO.File]::WriteAllText("$Zip.sha256", "$ZipHash  $Name.zip`n", $Utf8)
Write-Host ("zip: {0} ({1:N1} MB)" -f $ZipItem.FullName, ($ZipItem.Length / 1MB))
Write-Host "sha256: $ZipHash"
Write-Host "ArQ-UI.exe: $ExeVer"
