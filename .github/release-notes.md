## Server Patch Manager 0.3.0-preview.1

Scarica **ServerPatchManager-0.3.0-preview.1.exe** e aprilo come amministratore sul server. È l’unico file da eseguire. Non occorre preparare pacchetti su un altro computer o installare un gestore di pacchetti.

1. In **Server → Cerca aggiornamenti** controlla Windows e le applicazioni insieme. **Applicazioni → Cerca online** consulta direttamente il catalogo WinGet senza configurazioni manuali.
2. Usa **Nascondi guida** o **Mostra guida** per comprimere o riaprire le spiegazioni dei pulsanti. L’interfaccia è in italiano.
3. Nel **Piano di intervento** controlla la selezione e il backup prima di autorizzare l’installazione. La ricerca da sola non installa aggiornamenti.

Se manca **.NET Framework 4.6.2**, il programma propone di installarlo dal file incluso. Il componente rimane sul server e può richiedere un riavvio manuale. Impostazioni, rapporti e interventi pianificati rimangono in ProgramData. Completa o annulla eventuali vecchi interventi con la versione che li ha creati.

### Prima della prova

- **Anteprima senza firma digitale.** Confronta il file con `SHA256SUMS` e usa una macchina virtuale ripristinabile.
- Serve un server con interfaccia grafica, esterno a un cluster. Gli aggiornamenti delle applicazioni richiedono accesso HTTPS al catalogo e alle origini autorizzate. Il programma propone solo varianti riconosciute e compatibili.
- **Server 2008 SP2 a 32 bit** usa lo stesso eseguibile. Sono previste la ricerca Windows Update e le varianti x86 ammesse di 7-Zip, Everything e WinMerge. Controlla i [prerequisiti SHA-2 e TLS](https://github.com/LorenzoFerri/server-patch-manager/blob/v0.3.0-preview.1/docs/setup.md).
- I test Windows coprono Server 2022 e 2025. Due contenitori isolati su Server 2022 x64 verificano aggiornamenti reali di 7-Zip a 32 e 64 bit. I sistemi precedenti al 2022 sono simulati. L’installazione di patch Windows e i riavvii reali restano da convalidare.

[Guida italiana](https://github.com/LorenzoFerri/server-patch-manager/blob/v0.3.0-preview.1/docs/setup.md) · [Dettagli delle prove](https://github.com/LorenzoFerri/server-patch-manager/blob/v0.3.0-preview.1/docs/windows-lab.md)
