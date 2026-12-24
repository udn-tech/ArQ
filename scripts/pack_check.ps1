# ArQ: dot-sourced by package.ps1 and package_ui.ps1. Checks what goes into the zips
# Assert-NoUserPath FILE [-Utf16]
#   Stops if the file has the user folder of this machine (C:\Users\<name>) or a path with the user name.
#   These tend to stay in __FILE__ of an exe, PDB paths and readme text. -Utf16 is for a .NET exe (its strings are UTF-16)
function Get-UserPathNeedles {
  $n = New-Object System.Collections.Generic.List[string]
  if ($env:USERPROFILE) { $n.Add($env:USERPROFILE); $n.Add(($env:USERPROFILE -replace '\\', '/')) }
  if ($env:USERNAME) { $n.Add("\Users\$($env:USERNAME)\"); $n.Add("/Users/$($env:USERNAME)/") }
  $n | Select-Object -Unique
}

function Assert-NoUserPath([string]$File, [switch]$Utf16) {
  $bytes = [IO.File]::ReadAllBytes($File)
  $needles = @(Get-UserPathNeedles)
  # Map each byte to one character, so ASCII text is found as it is
  $texts = @([Text.Encoding]::GetEncoding(28591).GetString($bytes))
  if ($Utf16 -and $bytes.Length -gt 1) {
    $texts += [Text.Encoding]::Unicode.GetString($bytes)
    $texts += [Text.Encoding]::Unicode.GetString($bytes, 1, $bytes.Length - 1)
  }
  foreach ($t in $texts) {
    foreach ($s in $needles) {
      if ($t.IndexOf($s, [StringComparison]::OrdinalIgnoreCase) -ge 0) {
        throw "has a path in a user folder (cannot be distributed): $File"
      }
    }
  }
}
