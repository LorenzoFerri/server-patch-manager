## Server Patch Manager 0.3.0-preview.2

**Anteprima per il laboratorio, con copertura parziale.** Leggi i [risultati per i 21 profili](https://github.com/LorenzoFerri/server-patch-manager/blob/v0.3.0-preview.2/docs/application-tests.md) prima della prova.

Scarica **ServerPatchManager-0.3.0-preview.2.exe** e aprilo come amministratore sul server. È l’unico file da eseguire. Per la ricerca diretta serve una connessione HTTPS compatibile con GitHub e con i siti dei produttori. Il programma consulta WinGet senza richiederne l’installazione.

1. In **Server → Cerca aggiornamenti** controlla Windows e le applicazioni insieme. **Applicazioni → Cerca online** consulta direttamente il catalogo WinGet senza configurazioni manuali.
2. Per un programma assente scegli **Applicazioni → Installa applicazione…**, seleziona una variante e premi **Aggiungi al piano**.
3. Usa **Nascondi guida** o **Mostra guida** per comprimere o riaprire le spiegazioni dei pulsanti. L’interfaccia è in italiano.
4. Nel **Piano di intervento** controlla la selezione e il backup prima di autorizzare l’installazione. La ricerca da sola non installa aggiornamenti.

Se manca **.NET Framework 4.6.2**, il programma propone di installarlo dal file incluso. Il componente rimane sul server e può richiedere un riavvio manuale. Impostazioni, rapporti e interventi pianificati rimangono in ProgramData. Completa o annulla eventuali vecchi interventi con la versione che li ha creati.

### Modifiche principali

- **Server** mostra il nome commerciale di Windows e distingue il ruolo nel dominio dalla funzione di host Hyper-V. Il piano mostra i consensi relativi ai ruoli confermati. Abbiamo verificato il riconoscimento di un controller di dominio su Server 2008 SP2 x86.
- **Archivio** scarica e aggiorna i pacchetti senza installarli. Puoi trasferirli come ZIP con impronta SHA-256, cercare gli aggiornamenti locali e avviare l’installazione da archivio. Su Server 2008 SP2 x86 è riuscito l’aggiornamento di 7-Zip dalla 26.05 alla 26.06 in una VM senza rete.
- PuTTY usa la sostituzione nativa MSI dopo la verifica del pacchetto. WinRAR conserva la lingua rilevata e attende il completamento del programma di installazione.
- Il servizio di Everything può restare attivo. Le istanze utente devono essere chiuse.
- Un problema di pulizia dei file temporanei viene indicato separatamente dall’esito della verifica della versione.

### Prima della prova

- **Anteprima senza firma digitale.** Confronta il file con `SHA256SUMS` e usa una macchina virtuale ripristinabile.
- Serve un server con interfaccia grafica, esterno a un cluster. La ricerca online e i nuovi download richiedono accesso HTTPS al catalogo e alle origini autorizzate. Il programma propone solo varianti riconosciute e compatibili.
- L’EXE include KB956250 per i sistemi **Server 2008 SP2** privi del componente condiviso di .NET. Nella VM a 32 bit abbiamo verificato l’avvio con i [prerequisiti di sistema](https://github.com/LorenzoFerri/server-patch-manager/blob/v0.3.0-preview.2/docs/setup.md) già presenti. La ricerca online si è fermata durante la connessione TLS a GitHub. Per la prova di 7-Zip abbiamo trasferito un archivio preparato su un sistema connesso. La build 6001 senza SP2 viene rifiutata.
- Su Server 2022 e 2025 x64 hanno completato il ciclo 10 profili dall’interfaccia e altri 7 su Server Core. L’aggiornamento di Chrome preinstallato è riuscito separatamente. Per Java 8 è disponibile il confronto di versione. PDFCreator e VMware Tools richiedono la procedura del produttore.
- I risultati su Server Core 2016 e 2019 coprono i componenti di gestione delle applicazioni. L’installazione di patch Windows e i riavvii gestiti dal programma restano da convalidare.

[Guida italiana](https://github.com/LorenzoFerri/server-patch-manager/blob/v0.3.0-preview.2/docs/setup.md) · [Dettagli delle prove](https://github.com/LorenzoFerri/server-patch-manager/blob/v0.3.0-preview.2/docs/windows-lab.md)
