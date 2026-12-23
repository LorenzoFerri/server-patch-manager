# Installazione e aggiornamento delle applicazioni

Durante lo sviluppo di **0.3.0-preview.1** abbiamo verificato i [21 profili](../tests/ApplicationMatrix.txt) su quattro versioni di Windows Server x64. I totali indicano quanti profili hanno completato almeno una volta sia l’installazione sia l’aggiornamento. I log identificano il commit di ogni prova.

| Sistema | Cicli verificati | Percorso |
| --- | --- | --- |
| 2008 SP2, 2008 R2 SP1, 2012, 2012 R2 | Nessuna prova reale | Simulazioni di compatibilità |
| 2016 | 10/21 | Solo componenti su Server Core |
| 2019 | 9/21 | Solo componenti su Server Core |
| 2022 | 15/21 | 8 dall’interfaccia e altri 7 su Server Core |
| 2025 | 15/21 | 8 dall’interfaccia e altri 7 su Server Core |

## Risultati cumulativi per la preview 0.3.0-preview.2

Per la [preview 0.3.0-preview.2](https://github.com/LorenzoFerri/server-patch-manager/releases/tag/v0.3.0-preview.2) abbiamo aggiunto ai risultati precedenti le prove descritte qui sotto. I risultati riguardano solo le varianti indicate.

| Sistema x64 | Cicli completi | Copertura |
| --- | --- | --- |
| 2016 | 13/21 | Componenti su Server Core |
| 2019 | 12/21 | Componenti su Server Core |
| 2022 | 17/21 | [10 su 10 candidati dall’interfaccia](https://github.com/LorenzoFerri/server-patch-manager/actions/runs/51243203098) e altri 7 con i componenti su Server Core |
| 2025 | 17/21 | [10 su 10 candidati dall’interfaccia](https://github.com/LorenzoFerri/server-patch-manager/actions/runs/51243206610) e altri 7 con i componenti su Server Core |

I due desktop hanno completato i cicli di VLC, Notepad++, PuTTY, WinSCP, WinRAR italiano, SumatraPDF, WinMerge, Everything e Adobe Reader x86 e x64. Gli altri sette profili verificati su Core sono 7-Zip, Firefox, Firefox ESR, Git, Visual C++ x86 e x64 e PowerShell 7. Non tutti i test sono stati eseguiti sullo stesso commit.

| Applicazione | Esito dopo le correzioni |
| --- | --- |
| PuTTY x64 MSI | 0.84 → 0.85 su [2022](https://github.com/LorenzoFerri/server-patch-manager/actions/runs/51238932688), [2025](https://github.com/LorenzoFerri/server-patch-manager/actions/runs/51238936262) e [Core 2016 e 2019](https://github.com/LorenzoFerri/server-patch-manager/actions/runs/51240496886). Il programma verifica il pacchetto MSI e la relazione tra le due versioni prima di affidare la sostituzione a Windows Installer. Serve l’approvazione dell’intervento avanzato. |
| WinRAR italiano x64 | 7.22 → 7.23 con lingua conservata su [2022](https://github.com/LorenzoFerri/server-patch-manager/actions/runs/51240483691), [2025](https://github.com/LorenzoFerri/server-patch-manager/actions/runs/51240487360) e [Core 2016 e 2019](https://github.com/LorenzoFerri/server-patch-manager/actions/runs/51240496886). Il programma riconosce la lingua dalle risorse del file installato e attende la fine dei processi figli dell’installer. |
| Everything x64 | 1.4.1.1031 → 1.4.1.1032 anche su [Core 2016 e 2019](https://github.com/LorenzoFerri/server-patch-manager/actions/runs/51240496886). Può restare in esecuzione il servizio identificato da Windows. Le finestre dell’utente vanno chiuse. |
| SumatraPDF x64 | 3.6 → 3.6.1 sui due desktop. Su [Core 2016](https://github.com/LorenzoFerri/server-patch-manager/actions/runs/51243182052/job/158284329428) è scaduto il limite di sei minuti del laboratorio. Su [Core 2019](https://github.com/LorenzoFerri/server-patch-manager/actions/runs/51243182052/job/158284329898) l’installer termina con codice 0 e l’inventario conferma 3.6. Windows nega poi l’eliminazione del file temporaneo (0x80070005). L’intervento richiede verifica manuale e il ciclo resta incompleto. |
| Reader e Firefox | Nella [ripetizione sui due sistemi Core](https://github.com/LorenzoFerri/server-patch-manager/actions/runs/51243493079) Windows non ha confermato la prima installazione di Reader x86 e x64. Firefox e Firefox ESR hanno completato entrambi i cicli su Core 2016 e superato il tempo massimo su Core 2019. |
| Chrome x64 MSI | [Aggiornamento dall’interfaccia](https://github.com/LorenzoFerri/server-patch-manager/actions/runs/51243502693) dalla versione preinstallata 159.0.8154.59 alla 159.0.8154.113 sui due desktop. La [prima installazione](https://github.com/LorenzoFerri/server-patch-manager/actions/runs/51226485179) è stata verificata separatamente. Anche su [Core 2019](https://github.com/LorenzoFerri/server-patch-manager/actions/runs/51243481926/job/158285316597) è riuscita la prima installazione, mentre su [Core 2016](https://github.com/LorenzoFerri/server-patch-manager/actions/runs/51243481926/job/158285316248) il pacchetto ha restituito il codice MSI 1603. Chrome resta fuori dal conteggio dei cicli completi. |
| Oracle Java 8 | La ricerca indica la versione pubblicata per JRE 8 x86 e x64. Due registrazioni simulate hanno ottenuto 8.0.5130.4 dal catalogo reale. Nessuna installazione. Il [manifesto](https://github.com/microsoft/winget-pkgs/blob/master/manifests/o/Oracle/JavaRuntimeEnvironment/8.0.5130.4/Oracle.JavaRuntimeEnvironment.installer.yaml) prevede la rimozione della versione precedente. Verificare [licenza](https://www.oracle.com/downloads/licenses/javase-license1.html) e applicazioni dipendenti. |
| PDFCreator e VMware Tools | Solo inventario. PDFCreator Free è diverso dal [pacchetto per uso aziendale](https://www.pdfforge.org/pdfcreator/download). Per VMware Tools serve una [macchina virtuale VMware](https://knowledge.broadcom.com/external/article?legacyId=2004754). |

I workflow con più profili restano rossi anche se è fallito un solo caso. Verificare la riga della singola applicazione nei log.

### Prove dell’archivio

Su [Server 2022](https://github.com/LorenzoFerri/server-patch-manager/actions/runs/51312305690/job/158514364609) e [Server 2025](https://github.com/LorenzoFerri/server-patch-manager/actions/runs/51312305690/job/158514364717) WinMerge x64 è stato installato alla versione 2.16.60 dall’interfaccia. **Archivio → Scarica selezionati** ha trovato la versione 2.16.60.2 su WinGet. Dopo esportazione e importazione in una cartella protetta vuota, il test ha eliminato lo ZIP e rifiutato le richieste HTTP del gestore delle applicazioni. **Cerca in archivio** e il piano hanno completato l’aggiornamento con zero richieste HTTP per i pacchetti. Su Server 2025 sono stati segnalati cambiamenti di stato dei servizi DeviceInstall, sppsvc e WPDBusEnum. La versione finale è stata verificata su entrambi i server. Queste prove riguardano profili già inclusi nella tabella.

### Server 2008 SP2 a 32 bit

Nella [VM con Windows Server 2008 Enterprise](windows-lab.md#server-2008-x86-guest) il programma si apre in italiano. Le ricerche dirette di 7-Zip e WinMerge si sono fermate durante la connessione TLS a `api.github.com`, prima del download.

Nella prova separata dell’archivio il motore dell’app ha cercato e scaricato su un sistema connesso due versioni reali di 7-Zip x86 tramite WinGet. Nella stessa VM senza scheda di rete, **Installa da archivio…** ha installato la 26.05 e **Cerca in archivio** ha proposto la 26.06. Entrambi gli interventi sono stati confermati dal piano e conclusi con codice 0. Anche `7z.exe` ha confermato 26.06 x86. La ricerca online da Server 2008 resta da risolvere.

## Come leggere i risultati

- **Interfaccia** indica la prova dai pulsanti WinForms su [Server 2022](https://github.com/LorenzoFerri/server-patch-manager/actions/runs/51227442822) e [Server 2025](https://github.com/LorenzoFerri/server-patch-manager/actions/runs/51227446376). Il [test](../tests/DesktopRun.cs) avvia la finestra nel processo di prova, sceglie il programma, aggiunge la proposta al piano, conferma l’intervento e verifica la prima installazione. Poi usa **Cerca online**, seleziona l’aggiornamento ed esegue un secondo intervento. Controlla il risultato salvato, la presenza del rapporto e la versione registrata in Windows. Gli avvisi sui servizi restano nei log.
- **Core** indica una prova senza interfaccia. Su 2022 e 2025 l’applicazione era già presente o in conflitto sull’immagine desktop. I [componenti di ricerca e installazione](../tests/OnlineFixture.cs) hanno eseguito il ciclo in un contenitore pulito con Windows Server Core. Questa prova non copre l’interfaccia, la conferma del piano o la manutenzione del server.
- **Incompleto** indica che almeno una fase manca o è fallita. Questi casi non contribuiscono al totale.

Il laboratorio fornisce soltanto l’identificativo della variante. L’applicazione cerca entrambe le versioni nel catalogo pubblico WinGet, scarica i file e ne controlla l’impronta SHA-256. Per creare la condizione di aggiornamento il test sceglie la versione stabile precedente alla prima installazione. L’eseguibile distribuito cerca quella corrente. Non sono inclusi pacchetti di prova o collegamenti diretti agli installer nel test.

## Risultati per profilo nella preview 0.3.0-preview.1

| Profilo provato | 2016 | 2019 | 2022 | 2025 | Versioni verificate o motivo del blocco |
| --- | --- | --- | --- | --- | --- |
| 7-Zip x64 MSI | Core | Core | Core | Core | 26.05 → 26.06 |
| Google Chrome x64 MSI | Incompleto | Incompleto | Incompleto | Incompleto | Il file della versione precedente non corrispondeva all’impronta del manifesto. Esecuzione bloccata. |
| Firefox x64 italiano | Core | Incompleto | Core | Core | 162.0.1 → 162.0.2 |
| Firefox ESR x64 italiano | Core | Incompleto | Core | Core | 153.8.0 → 153.9.0 |
| VLC x64 | Core | Core | Interfaccia | Interfaccia | 3.0.23 → 3.0.24 |
| Notepad++ x64 | Core | Core | Interfaccia | Interfaccia | 8.9.9 → 8.9.9.1 |
| PuTTY x64 MSI | Incompleto | Incompleto | Incompleto | Incompleto | Il manifesto richiede la disinstallazione preventiva. Il programma non la automatizza. |
| WinSCP x86 | Core | Core | Interfaccia | Interfaccia | 6.7.1 → 6.7.2 |
| WinRAR x64 | Incompleto | Incompleto | Incompleto | Incompleto | Il profilo non identifica con certezza la lingua da preservare. |
| Git x64 | Core | Core | Core | Core | 2.56.1 → 2.56.1.2 |
| SumatraPDF x64 | Incompleto | Incompleto | Interfaccia | Interfaccia | 3.6 → 3.6.1 |
| WinMerge x64 | Core | Core | Interfaccia | Interfaccia | 2.16.60 → 2.16.60.2 |
| Everything x64 | Incompleto | Incompleto | Interfaccia | Interfaccia | 1.4.1.1031 → 1.4.1.1032 |
| Adobe Acrobat Reader x86 | Incompleto | Incompleto | Interfaccia | Interfaccia | 26.003.22110 → 26.003.22210 |
| Adobe Acrobat Reader x64 | Incompleto | Incompleto | Interfaccia | Interfaccia | 26.003.22182 → 26.003.22210 |
| Oracle Java 8 x64 | Incompleto | Incompleto | Incompleto | Incompleto | Richiede una verifica separata di licenza e procedura. |
| Visual C++ 2015+ x86 | Core | Core | Core | Core | 14.51.36247.0 → 14.52.37029.0 |
| Visual C++ 2015+ x64 | Core | Core | Core | Core | 14.51.36247.0 → 14.52.37029.0 |
| PowerShell 7 x64 MSI | Incompleto | Core | Core | Core | 7.6.10.0 → 7.6.11.0 |
| PDFCreator x64 MSI | Incompleto | Incompleto | Incompleto | Incompleto | Solo inventario. Installazione affidata al produttore. |
| VMware Tools x64 | Incompleto | Incompleto | Incompleto | Incompleto | Solo inventario. Installazione affidata al produttore. |

## Windows Server 2016 e 2019 nella preview 0.3.0-preview.1

La [prova iniziale di 7-Zip](https://github.com/LorenzoFerri/server-patch-manager/actions/runs/51226129179) ha verificato il passaggio da 26.05 a 26.06 su Server Core 2016 (build 14393) e 2019 (build 17763). Il laboratorio usa l’isolamento Hyper-V su un host 2022 e verifica la build dentro ogni sistema ospite. Restano da collaudare la UI e l’intervento completo su installazioni desktop di queste versioni.

Nella [prima prova estesa](https://github.com/LorenzoFerri/server-patch-manager/actions/runs/51227084755) un caso bloccato ha interrotto le verifiche successive. La [nuova esecuzione sui 21 profili](https://github.com/LorenzoFerri/server-patch-manager/actions/runs/51232919648) ha registrato tutti i 42 esiti. Il workflow segnala un errore complessivo perché alcuni cicli non sono riusciti.

- Su 2016 SumatraPDF non ha concluso la prova nei sei minuti previsti per il singolo caso. PowerShell 7 è escluso dalle [regole del programma](../src/Windows/OnlineRules.cs) sulle build precedenti alla 17763.
- Su 2019 Firefox e Firefox ESR hanno superato il limite di tempo dopo la verifica del primo installer. SumatraPDF 3.6 è comparso nell’inventario ma l’accesso al file temporaneo è stato negato durante la pulizia.
- Su entrambi i sistemi Everything è risultato in uso e Windows non ha confermato le due installazioni di Reader. Per Chrome, PuTTY, WinRAR, Java 8, PDFCreator e VMware Tools valgono i motivi riportati nella tabella.

## Limiti e anomalie della preview 0.3.0-preview.1

La [prima installazione di Chrome corrente](https://github.com/LorenzoFerri/server-patch-manager/actions/runs/51226485179) è riuscita su Server Core 2022 e 2025. L’applicazione ha trovato la versione 159.0.8154.113, l’ha installata e l’ha riconosciuta in una nuova ricerca. Resta da verificare il passaggio da una versione precedente.

La [prima esecuzione in contenitori](https://github.com/LorenzoFerri/server-patch-manager/actions/runs/51222828529) ha completato 12 cicli su 2022 e 11 su 2025. Visual C++ x86 ha ricevuto HTTP 504 dal catalogo su 2025. Nella [prova mirata](https://github.com/LorenzoFerri/server-patch-manager/actions/runs/51225072970) è passato su 2025 e ha ricevuto HTTP 504 su 2022. Entrambe le esecuzioni complessive rimangono fallite.

Dopo le [correzioni al riconoscimento](https://github.com/LorenzoFerri/server-patch-manager/commit/a7e59ca6239693569577d4ac923056ccd2743956), Everything e le due varianti di Reader hanno superato la prova con interfaccia su entrambi i server. Su Server Core il servizio Everything resta un blocco e Reader ha dato errori di conferma dell’installazione o di pulizia del file temporaneo. Il programma richiede un server con interfaccia grafica per la manutenzione.

I test non avviano i programmi installati per verificarne tutte le funzioni. Le prove x86 su Windows x64 non dimostrano la compatibilità con Windows Server 2008 a 32 bit. L’avvio dell’eseguibile portabile è verificato separatamente. Non sono stati collaudati l’installazione di patch Windows e il riavvio reale. Consulta il [protocollo per i sistemi Windows](windows-lab.md) per i dettagli.
