# MediaOrganizerNAS

Applicazione desktop Windows (WPF / .NET 8) nata dall'evoluzione di `RinominaSpostaFotoVideo.ps1` per organizzare automaticamente foto e video provenienti da più smartphone e trasferirli in sicurezza su NAS (es. `\\TRUENAS`).

[![Buy Me a Coffee](https://img.shields.io/badge/Buy%20Me%20a%20Coffee-PayPal-00457C?style=for-the-badge&logo=paypal&logoColor=white)](https://paypal.me/cannos)

## Funzionalità principali

- **Multi-sorgente ricorsiva**: mantiene `C:\Camera` come predefinita e permette di aggiungere o scegliere qualsiasi cartella sorgente.
- **Destinazioni separate per categoria**: percorsi configurabili indipendentemente per **Foto**, **Video** e **Altri** (locali o share SMB come `\\TRUENAS\Photos` e `\\TRUENAS\Video`), organizzati in `YYYY\MM`.
- **Estrazione data reale**: lettura nativa di EXIF (`DateTimeOriginal` / `DateTimeDigitized`) per foto, atomo QuickTime `mvhd` per video `.mp4`/`.mov`/`.m4v`/`.3gp`, metadati WIC di Windows e fallback su `LastWriteTime`.
- **Deduplicazione SHA-256**: evita di creare duplicati ` (1)` quando la stessa foto/video è già presente su NAS o nella stessa importazione.
- **Trasferimento sicuro su NAS**: copia prima in file temporaneo `.nas_tmp`, verifica dimensione e hash SHA-256, rinomina atomicamente e solo alla fine rimuove il file sorgente (oppure lavora in modalità *Solo copia*).
- **Anteprima (Dry-Run)** prima di spostare qualsiasi file.
- **Automazione in System Tray**: monitoraggio cartelle (`FileSystemWatcher` con *debounce* configurabile), avvio opzionale con Windows e notifiche al termine della sincronizzazione.

## Requisiti e compilazione

- Windows 10 / 11
- .NET 8 SDK (per compilare dai sorgenti) oppure .NET 8 Desktop Runtime per eseguire l'eseguibile compilato

```powershell
dotnet test
dotnet build src\MediaOrganizerNAS\MediaOrganizerNAS.csproj -c Release
```

Per generare un singolo eseguibile portabile:

```powershell
dotnet publish src\MediaOrganizerNAS\MediaOrganizerNAS.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true
```
