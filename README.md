<p align="center">
  <img src="src/MediaOrganizerNAS/Assets/app-icon.png" alt="MediaOrganizerNAS Icon" width="110" />
</p>

<h1 align="center">MediaOrganizerNAS</h1>

<p align="center">
  Applicazione desktop Windows (WPF / .NET 8) in tema Dark per organizzare automaticamente foto e video provenienti da più smartphone e trasferirli in sicurezza su NAS (es. <code>\\TRUENAS</code>) o percorsi locali.
</p>

<p align="center">
  <a href="https://github.com/cyberMelo/MediaOrganizerNAS/releases/latest">
    <img src="https://img.shields.io/badge/Download-Portable%20EXE-10B981?style=for-the-badge&logo=windows&logoColor=white" alt="Download Portable EXE" />
  </a>
  <img src="https://img.shields.io/badge/.NET-8.0%20Desktop-512BD4?style=for-the-badge&logo=dotnet&logoColor=white" alt=".NET 8" />
  <a href="https://paypal.me/cannos">
    <img src="https://img.shields.io/badge/Buy%20Me%20a%20Coffee-PayPal-00457C?style=for-the-badge&logo=paypal&logoColor=white" alt="Buy Me a Coffee" />
  </a>
</p>

---

## Screenshot

### Schermata principale (Tema Dark + Monitoraggio NAS)
![Schermata principale di MediaOrganizerNAS](docs/screenshots/main-window.png)

### Anteprima Dry-Run con rilevamento metadati e deduplicazione SHA-256
![Anteprima Dry-Run con badge di stato e log attività](docs/screenshots/preview-dryrun.png)

---

## Perché nasce questo progetto

MediaOrganizerNAS sostituisce ed evolve lo script manuale `RinominaSpostaFotoVideo.ps1`, pensato per chi scarica foto e video da uno o più telefoni in una cartella locale (es. `C:\Camera`) prima di archiviarli in modo ordinato su NAS.

Rispetto a uno script manuale offre:
- **Zero duplicati inutili** grazie al confronto reale via **SHA-256** (evita i classici `IMG_1234 (1).jpg` quando si riscarica la stessa foto).
- **Trasferimento anti-corruzione su rete/Wi-Fi**: scrive prima un file temporaneo, verifica dimensione e hash sul NAS, e solo dopo conferma sposta/elimina l'originale.
- **Automazione completa**: resta ridotto nella **System Tray**, osserva le cartelle di arrivo e sincronizza sul NAS appena i file smettono di essere copiati dal telefono.

---

## Funzionalità dettagliate

### 1. Sorgenti flessibili & Drag & Drop
- Cartella predefinita `C:\Camera`, personalizzabile aggiungendo o rimuovendo una o più cartelle sorgenti.
- Supporto **Drag & Drop**: trascina una o più cartelle direttamente da Esplora File nella lista *Cartelle Sorgenti*.
- Scansione **ricorsiva** delle sottocartelle attivabile/disattivabile.
- Ignora automaticamente file di sistema e trasferimenti incompleti (`Thumbs.db`, `desktop.ini`, `.DS_Store`, `.tmp`, `.part`, `.crdownload`, `.nas_tmp`) oltre ai file ancora bloccati in scrittura.

### 2. Destinazioni separate per categoria (`YYYY\MM`)
Ogni file viene classificato per estensione (case-insensitive) e organizzato in sottocartelle **`Anno\Mese`** (`YYYY\MM`) all'interno di tre percorsi configurabili indipendentemente (locali o share SMB come `\\TRUENAS\...`):

| Categoria | Estensioni predefinite | Esempio destinazione |
| :--- | :--- | :--- |
| **Foto** | `.heic`, `.jpg`, `.jpeg`, `.png`, `.webp`, `.dng` | `\\TRUENAS\Photos\2026\11\IMG_4895.jpg` |
| **Video** | `.mp4`, `.mov`, `.avi`, `.mkv`, `.3gp`, `.m4v` | `\\TRUENAS\Video\2026\12\VID_20261201.mp4` |
| **Altri** | Qualsiasi altra estensione (es. `.pdf`, `.zip`) | `\\TRUENAS\Altri\2026\11\Ricevuta_Garanzia.pdf` |

- **Verifica connessione NAS**: il pulsante *Verifica connessione NAS* controlla la raggiungibilità delle share configurate prima di avviare qualsiasi operazione. Se il NAS è spento o irraggiungibile, i file non vengono toccati.

### 3. Estrazione intelligente della data di scatto
Per determinare l'anno e il mese reali (anche quando i file vengono copiati in giorni successivi), `CaptureDateReader` interroga nell'ordine:
1. **EXIF** nativo per file JPEG (`DateTimeOriginal` `0x9003`, `DateTimeDigitized` `0x9004`, `DateTime` `0x0132`).
2. **QuickTime / ISO BMFF `moov/mvhd`** per video `.mp4`, `.mov`, `.m4v`, `.3gp` (conversione da epoca 1904 UTC all'ora locale).
3. **Windows WIC Metadata (`DateTaken`)** per formati supportati dai codec di Windows (incluso HEIC con estensione HEIF installata).
4. **Fallback `LastWriteTime`** del file se nessun metadato è disponibile.

### 4. Deduplicazione e sicurezza del trasferimento su NAS
- **Deduplicazione SHA-256**: confronta la dimensione dei file già presenti nella cartella `YYYY\MM` di destinazione (e nello stesso batch di importazione); se coincide, calcola e confronta lo **SHA-256**:
  - Contenuto **identico**: il file viene marcato come `Duplicato (salta)` (nessun doppione `(1)` creato sul NAS). Opzionalmente è possibile attivare *Rimuovi duplicati sorgente* per ripulire la cartella locale solo a hash verificato.
  - Stesso nome ma contenuto **diverso**: aggiunge automaticamente un suffisso progressivo ` (1)`, ` (2)`, ecc. senza mai sovrascrivere nulla.
- **Pipeline di trasferimento atomica**:
  1. Crea la directory `YYYY\MM` se assente.
  2. Copia in streaming su un file temporaneo nascosto `.nomefile.<guid>.nas_tmp` calcolando lo SHA-256 in lettura.
  3. Verifica l'esatta corrispondenza dei byte scritti su NAS.
  4. Se *Verifica SHA-256* è attiva, rilegge il file temporaneo dal NAS e confronta l'hash.
  5. Ripristina il `LastWriteTime` originale ed esegue la rinomina atomica al nome finale.
  6. Solo dopo il successo completo elimina il file sorgente (in modalità *Sposta dopo verifica integrità*), oppure lo mantiene (in modalità *Solo copia*).
  7. In caso di errore o annullamento, il file `.nas_tmp` viene rimosso automaticamente.

### 5. Anteprima (Dry-Run), filtri e log
- **Anteprima (Dry-Run)** analizza tutti i file senza modificare il disco, mostrando contatori rapidi (*Da trasferire*, *Volume MB*, *Duplicati*, *Errori*) e filtri rapidi per ispezionare facilmente solo i duplicati o gli errori.
- **Prefisso data opzionale**: consente di rinominare i file in `yyyyMMdd_HHmmss_NomeOriginale.ext` evitando duplicazioni del prefisso se già presente.
- **Log dettagliati** salvati automaticamente per ogni esecuzione in `%AppData%\MediaOrganizerNAS\logs\log_yyyyMMdd_HHmmss.txt`.

### 6. Automazione in background (System Tray)
- **Monitoraggio automatico (`FileSystemWatcher`)**: rileva nuovi file nelle cartelle sorgenti e attende un periodo di stabilità configurabile (*debounce*, default `8` secondi) prima di avviare la sincronizzazione, evitando di leggere file ancora in copia dal telefono.
- **System Tray**: chiusura ridotta a icona nel vassoio di sistema con menu rapido (*Apri finestra*, *Scansiona e trasferisci ora*, *Monitoraggio automatico*, *Esci*) e notifiche di riepilogo.
- **Avvio con Windows (`--tray`)**: registra l'avvio automatico per l'utente corrente (`HKCU\Software\Microsoft\Windows\CurrentVersion\Run`) partendo direttamente ridotto nella Tray.
- **Istanza singola**: impedisce aperture duplicate tramite `Mutex`.

---

## Download Portable (Windows x64)

Scarica l'ultima versione dalla sezione **[Releases](https://github.com/cyberMelo/MediaOrganizerNAS/releases/latest)**:

- **`MediaOrganizerNAS-v1.0.0-win-x64-portable.exe`** — eseguibile singolo **self-contained**: include tutto il necessario per funzionare subito su qualsiasi PC Windows 10/11 (64-bit) senza installazioni né prerequisiti aggiuntivi.

Le impostazioni vengono salvate in `%AppData%\MediaOrganizerNAS\settings.json`.

---

## Compilazione dai sorgenti e Test

### Prerequisiti
- Windows 10 / 11 (x64)
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)

### Comandi

```powershell
# Ripristino ed esecuzione test unitari
dotnet test MediaOrganizerNAS.sln -c Release

# Compilazione
dotnet build src\MediaOrganizerNAS\MediaOrganizerNAS.csproj -c Release

# Pubblicazione versione Portable (single-file self-contained, zero dipendenze)
dotnet publish src\MediaOrganizerNAS\MediaOrganizerNAS.csproj -c Release -r win-x64 `
  --self-contained true `
  -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true `
  -o release-artifacts
```

---

## Struttura del progetto

```text
MediaOrganizerNAS/
├── .forgejo/FUNDING.yml
├── .github/FUNDING.yml
├── docs/screenshots/
│   ├── main-window.png
│   └── preview-dryrun.png
├── src/MediaOrganizerNAS/
│   ├── Assets/
│   │   ├── app.ico
│   │   └── app-icon.png
│   ├── Models/
│   │   ├── AppSettings.cs
│   │   └── OrganizerModels.cs
│   ├── Services/
│   │   ├── CaptureDateReader.cs
│   │   ├── FolderWatcherCoordinator.cs
│   │   ├── MediaOrganizerService.cs
│   │   ├── SettingsStore.cs
│   │   └── StartupManager.cs
│   ├── App.xaml / App.xaml.cs
│   └── MainWindow.xaml / MainWindow.xaml.cs
├── tests/MediaOrganizerNAS.Tests/
│   ├── CaptureDateReaderTests.cs
│   └── MediaOrganizerServiceTests.cs
└── MediaOrganizerNAS.sln
```

---

## Supporto

Se questo progetto ti è utile, puoi offrire un caffè tramite PayPal:

[![Buy Me a Coffee](https://img.shields.io/badge/Buy%20Me%20a%20Coffee-PayPal-00457C?style=for-the-badge&logo=paypal&logoColor=white)](https://paypal.me/cannos)
