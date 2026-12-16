<#
  Crea la versione portatile di MediaHippo per Windows (Native AOT, un unico .exe)
  nella cartella publish/MediaHippo, pronta da copiare sulla scheda SD.
  Richiede .NET 10 SDK e "Sviluppo di applicazioni desktop con C++" di Visual Studio Build Tools.
#>
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root "publish/MediaHippo"

dotnet publish (Join-Path $root "src/MediaHippo.App/MediaHippo.App.csproj") -c Release -r win-x64 -o $out
& (Join-Path $PSScriptRoot "get-bass.ps1") -Destination $out

# File di debug non necessari sulla SD.
Get-ChildItem $out -Include *.pdb -Recurse | Remove-Item -Force

Write-Host ""
Write-Host "MediaHippo portatile pronto in: $out"
Write-Host "Copia l'intera cartella sulla scheda SD e avvia MediaHippo.exe."
