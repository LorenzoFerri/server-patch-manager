## Server Patch Manager 0.3.0-preview.1

**Anteprima per il laboratorio, con copertura parziale.** Leggi i [risultati per i 21 profili](https://github.com/LorenzoFerri/server-patch-manager/blob/v0.3.0-preview.1/docs/application-tests.md) prima della prova.

Scarica **ServerPatchManager-0.3.0-preview.1.exe** e aprilo come amministratore sul server. È l’unico file da eseguire. Non occorre preparare pacchetti su un altro computer o installare un gestore di pacchetti.

1. In **Server → Cerca aggiornamenti** controlla Windows e le applicazioni insieme. **Applicazioni → Cerca online** consulta direttamente il catalogo WinGet senza configurazioni manuali.
2. Per un programma assente scegli **Applicazioni → Installa applicazione…**, seleziona una variante e premi **Aggiungi al piano**.
3. Usa **Nascondi guida** o **Mostra guida** per comprimere o riaprire le spiegazioni dei pulsanti. L’interfaccia è in italiano.
4. Nel **Piano di intervento** controlla la selezione e il backup prima di autorizzare l’installazione. La ricerca da sola non installa aggiornamenti.

Se manca **.NET Framework 4.6.2**, il programma propone di installarlo dal file incluso. Il componente rimane sul server e può richiedere un riavvio manuale. Impostazioni, rapporti e interventi pianificati rimangono in ProgramData. Completa o annulla eventuali vecchi interventi con la versione che li ha creati.

### Prima della prova

- **Anteprima senza firma digitale.** Confronta il file con `SHA256SUMS` e usa una macchina virtuale ripristinabile.
- Serve un server con interfaccia grafica, esterno a un cluster. Gli aggiornamenti delle applicazioni richiedono accesso HTTPS al catalogo e alle origini autorizzate. Il programma propone solo varianti riconosciute e compatibili.
- Per **Server 2008 SP2 a 32 bit** è previsto lo stesso eseguibile. Questa configurazione è stata simulata. Sono previste la ricerca Windows Update e le varianti x86 ammesse di 7-Zip, Everything e WinMerge. Controlla i [prerequisiti SHA-2 e TLS](https://github.com/LorenzoFerri/server-patch-manager/blob/v0.3.0-preview.1/docs/setup.md).
- Su Server 2022 e 2025 x64 abbiamo verificato installazione e aggiornamento di 8 profili dall’interfaccia e altri 7 tramite i componenti dell’applicazione su Server Core. Restano incompleti Chrome, PuTTY, WinRAR, Java 8, PDFCreator e VMware Tools.
- Le prove su Server Core hanno verificato installazione e aggiornamento per 10 profili su 21 nella versione 2016 e 9 nella versione 2019. Manca la prova con interfaccia su Server 2008–2019. L’installazione di patch Windows e i riavvii reali restano da convalidare.

[Guida italiana](https://github.com/LorenzoFerri/server-patch-manager/blob/v0.3.0-preview.1/docs/setup.md) · [Dettagli delle prove](https://github.com/LorenzoFerri/server-patch-manager/blob/v0.3.0-preview.1/docs/windows-lab.md)
