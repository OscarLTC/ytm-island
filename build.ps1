# Builds with the C# compiler that ships with Windows, then installs into a folder on your PATH.
# ytm.exe is the command; ytmw.exe is the same program without a console, used to start with Windows.
param([string]$Destination = "$env:USERPROFILE\.local\bin", [switch]$NoPath)
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) { Write-Error "The .NET Framework 4 compiler was not found at $csc"; exit 1 }
if (-not (Test-Path $Destination)) { New-Item -ItemType Directory -Path $Destination | Out-Null }
$Destination = (Resolve-Path $Destination).Path
$src = Join-Path $PSScriptRoot 'src'
$targets = [ordered]@{ ytm = 'exe'; ytmw = 'winexe' }
foreach ($n in $targets.Keys) {
    & $csc /nologo /optimize+ /codepage:65001 "/target:$($targets[$n])" "/out:$Destination\$n.new.exe" "/resource:$src\providers\youtube-music.js,youtube-music.js" /r:System.Web.Extensions.dll "$src\Lang.cs" "$src\Provider.cs" "$src\Browsers.cs" "$src\Engine.cs" "$src\Firefox.cs" "$src\Program.cs" "$src\Platform.Windows.cs" "$src\Mini.cs"
    if ($LASTEXITCODE -ne 0) { exit 1 } # the previous version is left untouched
}
foreach ($n in $targets.Keys) {
    # A running exe cannot be overwritten, but it can be renamed.
    if (Test-Path "$Destination\$n.exe") { Move-Item "$Destination\$n.exe" "$Destination\$n.old$(Get-Random).exe" }
    Move-Item "$Destination\$n.new.exe" "$Destination\$n.exe"
    Remove-Item "$Destination\$n.old*.exe" -ErrorAction SilentlyContinue
}
"Installed: $Destination\ytm.exe"
$user = [Environment]::GetEnvironmentVariable('Path', 'User')
if (-not $NoPath -and (($env:Path + ';' + $user) -split ';' | ForEach-Object { $_.TrimEnd('\') }) -notcontains $Destination.TrimEnd('\')) {
    [Environment]::SetEnvironmentVariable('Path', (($user, $Destination | Where-Object { $_ }) -join ';'), 'User')
    "Added to your PATH. Open a new terminal, then run: ytm"
}
exit 0