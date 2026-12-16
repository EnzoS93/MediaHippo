<#
  Scarica le librerie audio BASS (https://www.un4seen.com) e le copia nella cartella indicata.
  BASS è gratuito per uso non commerciale: MediaHippo è per uso personale, quindi va bene.
  Uso:  ./tools/get-bass.ps1 -Destination publish/MediaHippo
#>
param(
    [string]$Destination = "publish/MediaHippo"
)

$ErrorActionPreference = "Stop"
$packages = @(
    "bass24.zip",        # motore principale (MP3, OGG, WAV, AIFF; AAC/M4A/WMA tramite Windows)
    "bassmix24.zip",     # mixer per il gapless
    "bassflac24.zip",    # FLAC
    "bassopus24.zip",    # Opus
    "basswv24.zip",      # WavPack
    "bassalac24.zip",    # Apple Lossless
    "bass_ape24.zip"     # Monkey's Audio (APE)
)

New-Item -ItemType Directory -Force -Path $Destination | Out-Null
$temp = Join-Path ([System.IO.Path]::GetTempPath()) ("mediahippo-bass-" + [guid]::NewGuid())
New-Item -ItemType Directory -Force -Path $temp | Out-Null

try {
    foreach ($package in $packages) {
        $zip = Join-Path $temp $package
        $url = "https://www.un4seen.com/files/$package"
        try {
            Write-Host "Scarico $url"
            Invoke-WebRequest -Uri $url -OutFile $zip -UseBasicParsing
        }
        catch {
            Write-Warning "Non riesco a scaricare $package : $($_.Exception.Message)"
            continue
        }
        $folder = Join-Path $temp ([System.IO.Path]::GetFileNameWithoutExtension($package))
        Expand-Archive -Path $zip -DestinationPath $folder -Force
        # Le DLL a 64 bit stanno nella sottocartella x64.
        $dlls = Get-ChildItem -Path (Join-Path $folder "x64") -Filter "*.dll" -ErrorAction SilentlyContinue
        if (-not $dlls) { $dlls = Get-ChildItem -Path $folder -Filter "*.dll" -Recurse | Where-Object { $_.Directory.Name -ne "x86" -and $_.Directory.Name -ne "arm64" } }
        foreach ($dll in $dlls) {
            Copy-Item $dll.FullName -Destination $Destination -Force
            Write-Host "  -> $($dll.Name)"
        }
    }
}
finally {
    Remove-Item -Recurse -Force $temp -ErrorAction SilentlyContinue
}

Write-Host "Fatto. Le DLL sono in $Destination"
