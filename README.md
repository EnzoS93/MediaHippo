<p align="center"><img src="assets/mediahippo-logo.png" width="128" alt="Logo di MediaHippo"></p>

# MediaHippo

Lettore musicale personale e **portatile** per Windows: gira da scheda SD (o SSD) senza installazione
ed è pensato per librerie grandi (1 TB, 100–200 mila brani) dove conta soprattutto la velocità.

## Cosa fa la versione 0.1

- **Libreria da più cartelle**, configurabili dalle Impostazioni.
- **Scansione veloce e incrementale**: la prima volta legge i tag di tutti i file, poi solo quelli nuovi o modificati.
  Pochi thread e ordine per cartella, perché le SD rendono male con letture sparse.
- **Ricerca istantanea** su titolo, artista, album, genere e percorso (indice full-text, ignora gli accenti).
- Viste **Brani, Album, Artisti, Generi, Anni, Cartelle** e **Coda**.
- **Riproduzione** con BASS: MP3, FLAC, AAC/M4A, OGG, Opus, WAV, WavPack, ALAC, APE.
  **Gapless**, coda, casuale, ripeti tutto/un brano.
- **Playlist** manuali, import ed export **M3U/M3U8**.
- **Valutazioni** a stelle (anche con Ctrl+0…5), conteggio ascolti.
- Copertine incorporate o `cover.jpg`/`folder.jpg` nella cartella.
- Stile grafico "Vetro scuro".

Scorciatoie: **Spazio** riproduci/pausa, **Ctrl+F** cerca, **Invio** riproduci la selezione, tasti multimediali della tastiera quando la finestra è attiva.

## Portabilità

Tutto sta in un'unica cartella accanto a `MediaHippo.exe`:

```
MediaHippo/
  MediaHippo.exe        eseguibile unico (Native AOT)
  bass*.dll             librerie audio
  Data/
    library.db          libreria (SQLite)
    settings.json       impostazioni
```

Le cartelle musicali sulla **stessa unità** del programma vengono salvate senza lettera di unità,
quindi la libreria funziona anche se Windows assegna alla scheda una lettera diversa, e per passare
dalla SD a un SSD basta copiare la cartella (insieme alla musica, mantenendo la stessa struttura).

## Come ottenere l'eseguibile

**Dalla build automatica (consigliato):** ogni push su `main` crea su GitHub Actions l'artefatto
`MediaHippo-portatile-win-x64`, già con le DLL audio. Scaricalo da *Actions → Build → ultima esecuzione*,
estrailo sulla SD e avvia `MediaHippo.exe`.

**In locale su Windows** (serve .NET 10 SDK e i "C++ build tools" di Visual Studio per Native AOT):

```powershell
./tools/publish-windows.ps1
```

Il risultato è in `publish/MediaHippo`.

## Sviluppo

```
src/MediaHippo.Core     libreria, database, scansione, coda, motore audio (nessuna UI)
src/MediaHippo.App      interfaccia Avalonia
tests/                  test della parte Core
tools/                  script di build e download di BASS
```

```bash
dotnet test
dotnet run --project src/MediaHippo.App
```

Per sentire l'audio in sviluppo copia le DLL di BASS (`./tools/get-bass.ps1 -Destination src/MediaHippo.App/bin/Debug/net10.0`).

## Licenze

- [BASS](https://www.un4seen.com) è gratuito per uso non commerciale; le DLL non sono incluse nella repo, le scarica lo script.
- [Avalonia](https://avaloniaui.net) (MIT), [TagLib#](https://github.com/mono/taglib-sharp) (LGPL), SQLite (pubblico dominio).
