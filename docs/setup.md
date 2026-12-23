# Avviare Server Patch Manager

Scarica [ServerPatchManager-0.3.0-preview.1.exe](https://github.com/LorenzoFerri/server-patch-manager/releases/download/v0.3.0-preview.1/ServerPatchManager-0.3.0-preview.1.exe). Il file è portabile e non ha firma digitale. Prima di provarlo su una macchina virtuale ripristinabile, confronta l’impronta SHA-256 con quella della [release pubblica](https://github.com/LorenzoFerri/server-patch-manager/releases/tag/v0.3.0-preview.1).

Le correzioni successive a questa anteprima sono disponibili nelle [build di sviluppo](https://github.com/LorenzoFerri/server-patch-manager/actions/workflows/build.yml). Per provarle accedi a GitHub, scegli l’ultima esecuzione riuscita di `main`, scarica **ServerPatch-lab** ed estrai `ServerPatchManager.exe`. Consulta gli [esiti distinti per versione](application-tests.md).

## Primo avvio

1. Apri il file sul server e autorizza l’esecuzione come amministratore. Non serve installare Server Patch Manager o WinGet, né preparare pacchetti su un altro PC.
2. Se manca **.NET Framework 4.6.2**, il programma ti propone di installarlo dal pacchetto incluso. I prerequisiti restano installati. Se Windows richiede un riavvio, eseguilo quando è sicuro e riapri lo stesso file.
3. In **Server**, scegli **Cerca aggiornamenti**. Il programma controlla Windows e le applicazioni installate e propone una selezione. La ricerca non installa aggiornamenti.
4. Nel **Piano di intervento** verifica le voci selezionate e gli eventuali errori di ricerca. In **Applicazioni → Dettagli** puoi controllare l’indirizzo di download e l’impronta SHA-256. Chiudi le applicazioni da aggiornare e usa **Anteprima** per leggere il piano.
5. Conferma di aver verificato il backup e la possibilità di ripristino. Se vuoi programmare l’intervento, attiva **Pianifica intervento** e scegli gli orari. Scegli **Verifica e autorizza…** e conferma **Installa ora senza riavviare** oppure **Pianifica intervento**. Per un intervento immediato lascia aperta la finestra fino alla fine. Un riavvio pianificato richiede un’autorizzazione separata.

Alla chiusura il programma rimuove la copia temporanea dell’app. Impostazioni, cronologia, rapporti e copie necessarie agli interventi pianificati rimangono in `%ProgramData%\ServerPatchManager`. Prima di cambiare versione, completa o annulla gli interventi in sospeso con la versione che li ha creati.

## Nome e ruoli del server

Nella versione di sviluppo **Server → Aggiorna dati** mostra il nome commerciale dichiarato da Windows e aggiorna due voci distinte, **Ruolo nel dominio** e **Host Hyper-V**. Il piano mostra le autorizzazioni di entrambi quando le due funzioni coesistono. Se Windows non conferma i ruoli, puoi esaminare l’anteprima ma l’autorizzazione rimane bloccata. Controlla le righe **Attenzione** nella pagina Server.

## Archivio delle applicazioni

Disponibile dalla build di sviluppo **0.3.0-preview.2**. È facoltativo. La ricerca online e l’installazione diretta continuano a funzionare senza preparare un archivio.

1. Apri **Archivio**, filtra per nome e spunta le varianti desiderate. Controlla architettura, formato e lingua. Puoi scegliere anche un programma assente. Le spunte restano attive quando cambi filtro.
2. Premi **Scarica selezionati**. L’applicazione cerca su WinGet, scarica dal produttore e verifica i file. Leggi l’esito di ciascuna variante. **Aggiorna archivio** ricontrolla le varianti già archiviate. I pacchetti completati restano disponibili se interrompi il download.
3. Per aggiornare un programma già presente scegli **Cerca in archivio**. Seleziona la proposta, apri **Rivedi piano** e controlla che l’origine sia **Archivio locale**. Per un programma assente usa **Installa da archivio…** e **Aggiungi al piano**.
4. Verifica la versione e l’impronta SHA-256 e autorizza l’intervento. La verifica finale confronta la versione installata con quella approvata. Gli interventi pianificati mantengono la stessa origine.

### Trasferire i pacchetti tra server

Sul server di origine usa **Esporta archivio…** e scegli un nuovo nome. Lo ZIP contiene solo l’indice, i manifesti WinGet e gli installer. Comunica l’impronta SHA-256 dell’intero ZIP tramite un canale separato e fidato. Sul server di destinazione scegli **Importa archivio…**, seleziona il file e incolla l’impronta ricevuta. Chiunque possa sostituire sia lo ZIP sia il valore di confronto può far apparire autentico un archivio alterato.

Il programma controlla nuovamente le regole dei prodotti e l’integrità dei file compatibili prima di pubblicare il nuovo indice. Le varianti incompatibili con il server vengono ignorate. Una versione precedente a quella già archiviata o un’impronta differente per la stessa versione bloccano l’importazione. Il nuovo formato ZIP è specifico di Server Patch Manager. Le cartelle di RAMDAC 0.5 usano un formato diverso.

La copia locale si trova in `%ProgramData%\ServerPatchManager\Archive`. Per usarla sullo stesso server non occorrono esportazione e importazione. La ricerca in archivio mantiene l’origine locale anche se manca un file. **Server → Cerca aggiornamenti** avvia invece una ricerca online. Windows Update, Acronis e gli eventuali servizi del produttore hanno connessioni proprie.

## Installare un programma assente

Apri **Applicazioni → Installa applicazione…** e scegli il prodotto, l’architettura, il formato e la lingua tra le varianti proposte. Con **Aggiungi al piano** il programma cerca la versione stabile sul catalogo WinGet e prepara un piano dedicato. Se hai già selezionato altre operazioni ti chiede di confermare la sostituzione. Una ricerca non riuscita lascia intatta la selezione precedente.

Controlla la versione e l’origine in anteprima e autorizza l’intervento. Al termine verifica l’esito in **Sessioni**. Con **Applicazioni → Cerca online** puoi controllare gli aggiornamenti per i programmi installati. Il laboratorio sceglie una versione precedente soltanto per collaudare l’aggiornamento. L’eseguibile per gli utenti cerca la versione stabile corrente del canale consentito.

Consulta la [tabella delle prove per applicazione](application-tests.md). Una variante può mancare se il programma è già presente, se esiste un’installazione in conflitto o se il prodotto richiede l’intervento del produttore.

## Requisiti del server

La manutenzione richiede un server con interfaccia grafica, esterno a un cluster, e almeno 10 GiB liberi sul disco di sistema. Le versioni previste sono Server 2008 SP2 x86 o x64 e Server 2008 R2 SP1, 2012, 2012 R2, 2016, 2019, 2022 e 2025 x64. Sui sistemi precedenti al 2022 le [prove con interfaccia grafica](windows-lab.md) sono ancora parziali.

Su **Server 2008** controlla prima la versione con `winver`. Per la build 6001 occorre installare il [Service Pack 2 di Microsoft](https://www.microsoft.com/en-us/download/details.aspx?id=5104) e riavviare. Il programma accetta le build 6002 e 6003. Server 2008 R2 è una versione diversa e richiede SP1.

Verifica i [prerequisiti Microsoft per le firme SHA-2](https://support.microsoft.com/en-us/servicing/os/windows/2020/09/2019-sha-2-code-signing-support-requirement-for-windows-and-wsus) o gli aggiornamenti che li sostituiscono. Il file include la [versione corretta di .NET 4.6.2](https://learn.microsoft.com/en-us/intune/configmgr/core/clients/deploy/prerequisites-for-deploying-clients-to-windows-computers#known-issue-with-net-version-462-on-windows-server-2008-sp2). Gli aggiornamenti del sistema operativo restano separati.

| Versione | Prerequisiti da verificare |
| --- | --- |
| 2008 SP2 | KB4493730, KB4474419 aggiornato e supporto TLS 1.2 per le applicazioni online ([KB4019276 per x86](https://www.catalog.update.microsoft.com/ScopedViewInline.aspx?updateid=0ef32cde-6b2c-45f5-bb74-124c37f59706)) |
| 2008 R2 SP1 | KB4490628, KB4474419 aggiornato e TLS 1.2 abilitato per le connessioni in uscita |

Nel [test su Server 2008 x86](windows-lab.md#server-2008-x86-guest) il solo SP2 non è bastato. Se il programma di installazione di .NET segnala `0x80096010` (nella prima preview `-2146869232`), verifica prima l’impronta SHA-256 della release. Su un sistema con file integro controlla i prerequisiti SHA-2 nella tabella e completa i riavvii richiesti. Nella VM la verifica dei file Microsoft è riuscita dopo KB4493730, KB4474419 e un riavvio. Mantieni attivi i controlli delle firme.

### Il componente condiviso di .NET su Server 2008 SP2

Se Windows segnala che serve .NET 4 anche se è già installato, può mancare il componente condiviso di Windows che avvia il runtime. Nella VM a 32 bit la versione registrata era 394806 e mancava la funzione `CLRCreateInstance` in `mscoree.dll`. Il codice di avvio era `0x80131700`.

- **Preview pubblica 0.3.0-preview.1**. Il componente è un prerequisito separato. Nel laboratorio [KB956250 di Microsoft](https://www.catalog.update.microsoft.com/ScopedViewInline.aspx?updateid=6d5bd96f-c862-4888-9edd-3514384cbd8f) ha risolto l’errore dopo un riavvio.
- **Build di sviluppo 0.3.0-preview.2**. Su Server 2008 SP2 il programma controlla anche il file di sistema. Se necessario propone di installare KB956250 dal [pacchetto Microsoft incluso](https://www.microsoft.com/en-us/download/details.aspx?id=17718), scegliendo la variante x86 o x64. Windows può chiedere un riavvio prima di procedere con .NET 4.6.2. Riapri lo stesso file dopo ogni riavvio richiesto. Il programma non modifica automaticamente le autorità di certificazione o le impostazioni TLS.

## Se mancano aggiornamenti

**Windows Update** usa l’origine già configurata sul server, anche WSUS. Sui sistemi fuori supporto potrebbero non esserci aggiornamenti applicabili.

Per le applicazioni il programma consulta il [catalogo pubblico WinGet](https://github.com/microsoft/winget-pkgs) via `api.github.com` e `raw.githubusercontent.com`. Il server deve poter raggiungere via HTTPS anche i siti autorizzati dei produttori, con certificati attendibili e TLS compatibile. Per gli interventi pianificati verifica l’accesso anche per l’account SYSTEM. Il programma controlla l’impronta SHA-256 prima di avviare il file scaricato.

Se GitHub segnala di aver raggiunto il [limite di richieste](https://docs.github.com/en/rest/using-the-rest-api/rate-limits-for-the-rest-api), il programma sospende le altre ricerche online della scansione. Se disponibili, mostra l’orario UTC di ripristino o i secondi di attesa. Ripeti **Cerca online** dopo l’intervallo indicato. Un accesso negato senza indicazioni di limite viene mostrato separatamente.

Su **2008 SP2 a 32 bit** le regole prevedono 7-Zip, Everything e WinMerge. Nel test su build 6003 GitHub ha rifiutato la negoziazione TLS anche con TLS 1.2 attivo. La [compatibilità TLS di .NET Framework](https://learn.microsoft.com/en-us/dotnet/framework/network-programming/tls) dipende anche dalle funzionalità di Windows. Mantieni attivi i controlli sui certificati. Nella [prova senza rete](windows-lab.md#server-2008-x86-guest) abbiamo installato e aggiornato 7-Zip x86 importando pacchetti scaricati su un sistema con accesso a WinGet. Puoi controllare separatamente **Windows Update → Scansiona Windows** se hai un’origine compatibile.
