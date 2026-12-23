# Avviare Server Patch Manager

Scarica **`ServerPatchManager-0.3.0-preview.1.exe`** dalla [release su GitHub](https://github.com/LorenzoFerri/server-patch-manager/releases/tag/v0.3.0-preview.1). Usa lo stesso file anche su Windows Server 2008 SP2 a 32 bit. È una versione di prova senza firma digitale. Controlla la provenienza e confronta l’impronta SHA-256 con quella in `SHA256SUMS`. Provala prima su una macchina virtuale che puoi ripristinare.

## Primo avvio

1. Apri il file sul server e autorizza l’esecuzione come amministratore. Non serve installare Server Patch Manager o WinGet, né preparare pacchetti su un altro PC.
2. Se manca **.NET Framework 4.6.2**, il programma ti propone di installarlo dal pacchetto incluso. Solo questo prerequisito resta installato. Se Windows richiede un riavvio, eseguilo quando è sicuro e riapri lo stesso file.
3. In **Server**, scegli **Cerca aggiornamenti**. Il programma controlla Windows e le applicazioni installate e propone una selezione. La ricerca non installa aggiornamenti.
4. Nel **Piano di intervento** verifica le voci selezionate e gli eventuali errori di ricerca. In **Applicazioni → Dettagli** puoi controllare l’indirizzo di download e l’impronta SHA-256. Chiudi le applicazioni da aggiornare e usa **Anteprima** per leggere il piano.
5. Conferma di aver verificato il backup e la possibilità di ripristino. Se vuoi programmare l’intervento, attiva **Pianifica intervento** e scegli gli orari. Scegli **Verifica e autorizza…** e conferma **Installa ora senza riavviare** oppure **Pianifica intervento**. Per un intervento immediato lascia aperta la finestra fino alla fine. Un riavvio pianificato richiede un’autorizzazione separata.

Alla chiusura il programma rimuove la copia temporanea dell’app. Impostazioni, cronologia, rapporti e copie necessarie agli interventi pianificati rimangono in `%ProgramData%\ServerPatchManager`. Prima di cambiare versione, completa o annulla gli interventi in sospeso con la versione che li ha creati.

## Requisiti del server

La manutenzione richiede un server con interfaccia grafica, esterno a un cluster, e almeno 10 GiB liberi sul disco di sistema. Le versioni previste sono Server 2008 SP2 x86 o x64 e Server 2008 R2 SP1, 2012, 2012 R2, 2016, 2019, 2022 e 2025 x64. I sistemi precedenti al 2022 richiedono ancora [prove su Windows reale](windows-lab.md).

Su **Server 2008** verifica i [prerequisiti Microsoft per le firme SHA-2](https://support.microsoft.com/en-us/servicing/os/windows/2020/09/2019-sha-2-code-signing-support-requirement-for-windows-and-wsus) o gli aggiornamenti che li sostituiscono. Il file include la [versione corretta di .NET 4.6.2](https://learn.microsoft.com/en-us/intune/configmgr/core/clients/deploy/prerequisites-for-deploying-clients-to-windows-computers#known-issue-with-net-version-462-on-windows-server-2008-sp2). Gli aggiornamenti del sistema operativo restano separati.

| Versione | Prerequisiti da verificare |
| --- | --- |
| 2008 SP2 | KB4493730, KB4474419 aggiornato e supporto TLS 1.2 per le applicazioni online ([KB4019276 per x86](https://www.catalog.update.microsoft.com/ScopedViewInline.aspx?updateid=0ef32cde-6b2c-45f5-bb74-124c37f59706)) |
| 2008 R2 SP1 | KB4490628, KB4474419 aggiornato e TLS 1.2 abilitato per le connessioni in uscita |

## Se mancano aggiornamenti

**Windows Update** usa l’origine già configurata sul server, anche WSUS. Sui sistemi fuori supporto potrebbero non esserci aggiornamenti applicabili.

Per le applicazioni il programma consulta il [catalogo pubblico WinGet](https://github.com/microsoft/winget-pkgs) via `api.github.com` e `raw.githubusercontent.com`. Il server deve poter raggiungere via HTTPS anche i siti autorizzati dei produttori, con certificati attendibili e TLS compatibile. Per gli interventi pianificati verifica l’accesso anche per l’account SYSTEM. Il programma controlla l’impronta SHA-256 prima di avviare il file scaricato.

Su **2008 SP2 a 32 bit** il programma cerca aggiornamenti per le varianti riconosciute di 7-Zip, Everything e WinMerge installate per tutti gli utenti. La disponibilità dipende dalla compatibilità della versione proposta con il sistema, l’architettura e il formato installato. Se la ricerca online fallisce, puoi controllare separatamente **Windows Update → Scansiona Windows**.
