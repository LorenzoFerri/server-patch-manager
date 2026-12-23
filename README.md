# Server Patch Manager

[**Scarica l’EXE per Windows**](https://github.com/LorenzoFerri/server-patch-manager/releases/download/v0.3.0-preview.1/ServerPatchManager-0.3.0-preview.1.exe) · [Guida italiana](docs/setup.md) · [Esiti per applicazione](docs/application-tests.md)

**Anteprima pubblica 0.3.0-preview.1.** Scarica il file direttamente, senza account GitHub. La [pagina della release](https://github.com/LorenzoFerri/server-patch-manager/releases/tag/v0.3.0-preview.1) contiene le note e l’impronta SHA-256. Le modifiche successive su `main` sono in prova per la versione 0.3.0-preview.2.

**Un solo eseguibile sul server.** Per Windows il programma usa Windows Update o WSUS. Per le applicazioni consulta il [catalogo WinGet](https://github.com/microsoft/winget-pkgs) via Internet, scarica i file dalle origini autorizzate e ne verifica l’impronta SHA-256. Non usa Chocolatey. Non serve installare WinGet né preparare pacchetti su un altro PC.

1. Apri il file come amministratore. Se manca .NET Framework 4.6.2, il programma propone di installarlo dal pacchetto incluso. Windows può richiedere un riavvio.
2. In **Server → Cerca aggiornamenti** controlla Windows e le applicazioni compatibili insieme. Per le sole applicazioni usa **Applicazioni → Cerca online**.
3. Verifica le proposte nel **Piano di intervento** prima di autorizzare le modifiche. Usa **Nascondi guida** e **Mostra guida** per comprimere o riaprire le spiegazioni dei comandi.

La versione di prova è priva di firma digitale. Usala prima in una macchina virtuale ripristinabile.

Per una nuova installazione scegli **Applicazioni → Installa applicazione…**, seleziona la variante e premi **Aggiungi al piano**. Controlla la versione prima di autorizzare l’intervento.

### Novità su `main` per la preview 0.3.0-preview.2

La pagina **Server** mostra il nome commerciale di Windows. Il ruolo nel dominio e la funzione di host Hyper-V sono verificati separatamente. Un controller di dominio può anche ospitare macchine virtuali. Il piano mostra le autorizzazioni pertinenti al server rilevato.

In **Archivio** puoi scaricare gli installer senza avviarli, aggiornare la raccolta e trasferire i pacchetti tramite uno ZIP. Sullo stesso server bastano **Scarica selezionati** e **Cerca in archivio**. La [guida all’archivio](docs/setup.md#archivio-delle-applicazioni) spiega come verificare e importare lo ZIP su un altro server. Il percorso online resta disponibile direttamente nello stesso EXE.

**Copertura parziale.** Durante lo sviluppo della preview pubblica, su Server 2022 e 2025 hanno completato installazione e aggiornamento 8 profili dall’interfaccia e altri 7 dai componenti del programma. Le prove successive su `main` hanno confermato anche PuTTY e WinRAR italiano su entrambi i desktop. Gli [esiti per applicazione](docs/application-tests.md) distinguono le due versioni e i casi ancora aperti.

**Windows Server 2008 SP2 a 32 bit.** Nella [prova reale](docs/windows-lab.md#server-2008-x86-guest) con i [prerequisiti indicati](docs/setup.md#requisiti-del-server), la build di sviluppo ha installato 7-Zip x86 26.05 e l’ha aggiornato alla 26.06 da archivio senza rete. La ricerca diretta su GitHub resta bloccata dalla negoziazione TLS. La preview pubblica richiede KB956250 separatamente se manca il componente condiviso di .NET. La build di sviluppo lo include.

![Schermata Server in italiano con dati di prova](docs/server.png)

## What the executable does

Server Patch Manager is a Windows Forms desktop application for local maintenance. The portable launcher requests elevation, runs the application from a protected temporary directory and removes that copy on exit. If required, it offers to install the bundled Microsoft .NET Framework 4.6.2 redistributable. On Server 2008 SP2 the development launcher also checks the native .NET loader. If necessary it offers the matching KB956250 component from the bundled Microsoft .NET 4 redistributable. It extracts only to protected storage and runs the update through Windows Update Standalone Installer. It never installs the older .NET runtime. Prerequisites remain installed and may require a manual restart. Settings, reports, session history and scheduled workers use `%ProgramData%\ServerPatchManager`.

- **Windows Update** uses Windows Update Agent with the server’s configured source, including WSUS. It covers applicable operating system, Defender and approved SQL Server updates.
- **Applicazioni → Cerca online** reads the [WinGet community catalog](https://github.com/microsoft/winget-pkgs) directly from the server. It downloads installers from [approved locations](src/Windows/OnlineRules.cs) only after authorization. The server needs HTTPS access to GitHub and the selected download sites.
- **Archivio** stores WinGet manifests and verified installers in a protected local directory. The optional ZIP transfer requires the SHA-256 digest of the whole ZIP from a trusted independent channel. Offline installation uses the same inventory, platform checks, approvals and post-install verification as the online path.
- **Piano di intervento** shows a preview and requires confirmation of backup and recovery readiness. The optional [Acronis check](docs/backup.md) helps evaluate backup status. Keep the application open during immediate work. Immediate jobs never request a restart.
- **Sessioni** tracks progress and recovery. Scheduled jobs run as SYSTEM under Task Scheduler. A scheduled restart requires separate approval. Sign out of RDP if a restart is planned. Closing a connection may leave the session signed in.

## Coverage and limits

**Unsigned lab preview.** Use a restorable VM and review the [Windows lab matrix](docs/windows-lab.md). Finish or cancel existing jobs using the version that created them before switching versions. Keep reports private.

| Windows Server target | Architecture | Validation |
| --- | --- | --- |
| 2008 SP2 | x86 or x64 | [Launcher tested on a real x86 guest](docs/windows-lab.md#server-2008-x86-guest). The x64 profile is simulated. Check [SHA-2 and TLS prerequisites](docs/setup.md). The rules include 7-Zip, Everything and WinMerge x86, but live discovery failed during TLS negotiation on the x86 guest. |
| 2008 R2 SP1, 2012 and 2012 R2 | x64 | Simulated OS profiles. Application availability depends on the installed variant and Windows build. |
| 2016 and 2019 | x64 | [Server Core guests](docs/application-tests.md) exercise online lookup, installation and upgrade. Desktop maintenance remains unverified. |
| 2022 and 2025 | x64 | The Windows runs exercise the launcher, WinForms controls and native integrations. [Application tests](docs/application-tests.md) cover live WinGet lookup, first installation and upgrades on disposable hosts. |

Maintenance requires a full, non-clustered server with a desktop and at least 10 GiB free on the system drive. The container tests exercise the update adapter in isolation on x64 Windows. Live Windows patch installation and maintenance reboots still need end-to-end testing. Updates for old releases depend on what the configured service and publishers still provide.

The Italian interface uses numeric Windows builds and roles, SIDs, service identifiers, UTC and update revisions for decisions. Product names, publisher licenses and system messages can retain their original language. The guide covers the commands on all eight pages and also follows keyboard focus.

[Product rules](src/Core/Products.cs) check the installation’s identity, scope, version, architecture, format and channel. Upgrades require a recognized machine-wide installation. Fresh installs require a supported variant, no conflicting registration and a separate approved plan. Unsupported products, ambiguous variants and per-user installs stay visible for review. The app rechecks the exact approved release and SHA-256 before execution, uses local installer arguments and verifies the resulting inventory. Metadata and installer availability depend on GitHub and the publisher. A matching digest alone cannot establish publisher trust. HTTPS access is required for the operator and for SYSTEM when scheduling online updates. VLC uses a fixed VideoLAN mirror at `ftp.fau.de`.

## Architecture

| Project | Responsibility |
| --- | --- |
| [Core](src/Core) | Use cases, approval snapshots, policies, session transitions and adapter contracts. |
| [Windows](src/Windows) | Inventory, Windows Update callbacks, WinGet metadata, publisher downloads, protected storage, Task Scheduler, reporting and Acronis. |
| [Desktop](src/Desktop) | Italian WinForms views, contextual help, selections and operator prompts. Depends only on Core. |
| [App](src/App/Program.cs) | Composition root for the UI and worker processes. Constructs adapters and injects dependencies. |
| [Tests](tests) | Simulated maintenance, desktop checks, read-only Windows probes and isolated update fixtures. |

A machine-wide lock serializes admission and settings changes. A separate session lease prevents competing workers. The desktop subscribes to changes. Completion callbacks and service notifications drive progress. Jobs requiring review block new plans. Recovery never reruns installers or requests another restart.

## Build and release

Use a current .NET SDK on Windows with .NET Framework 4.6.2 reference assemblies. The [launcher build](docs/windows-lab.md#build-and-probe-the-launcher) also needs NSIS 3.13.

~~~powershell
dotnet build ServerPatch.sln -c Release
.\tests\bin\Release\net462\ServerPatch.Tests.exe it-IT
.\installer\Build-Setup.ps1
~~~

On Linux with Mono reference assemblies in `/usr/lib/mono/4.6.2-api`, build the solution and run `mono tests/bin/Release/net462/ServerPatch.Tests.exe it-IT` for offline checks. The application itself runs on Windows.

Set [the project version](Directory.Build.props), update [release notes](.github/release-notes.md) and push a matching tag such as `v0.3.0-preview.1`. After the build and desktop checks pass on both Windows versions, [GitHub Actions](.github/workflows/build.yml) publishes the tested executable and `SHA256SUMS`. Versions with a suffix are marked as prereleases. Branch pushes and pull requests run the checks without publishing.
