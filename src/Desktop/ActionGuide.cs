using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace ServerPatch.Desktop;

// One description drives the on-screen guide, keyboard accessibility and tooltip.
// Match the initial accessible name so an action can show a changing count.
internal sealed class ActionGuide : Panel
{
    private readonly Panel list = new()
    {
        Dock = DockStyle.Fill, AutoScroll = true, BackColor = Color.White,
        AccessibleName = "Guida ai comandi", TabStop = true
    };
    private readonly List<Entry> entries = new();
    private readonly Font actionFont;

    public ActionGuide(Page page, Control content, ToolTip tips)
    {
        BackColor = Ui.Canvas;
        Controls.Add(list);
        actionFont = new Font("Segoe UI", 9.5f, FontStyle.Bold);
        var buttons = Buttons(content).ToDictionary(b => b.AccessibleName);
        foreach (var entry in Descriptions(page))
        {
            string caption = entry.Caption, text = entry.Text;
            if (!buttons.TryGetValue(caption, out var button)) continue;
            button.AccessibleDescription = text;
            tips.SetToolTip(button, text);
            var name = new Label { Text = caption, Font = actionFont, ForeColor = Ui.Accent, UseMnemonic = false };
            var description = new Label { Text = text, ForeColor = Ui.Ink, UseMnemonic = false };
            entry.NameLabel = name;
            entry.TextLabel = description;
            entry.Command = button;
            button.VisibleChanged += (_, _) =>
            {
                if (Parent != null && name.Visible != button.Visible) Fit(Parent.ClientSize);
            };
            entries.Add(entry);
            list.Controls.Add(name);
            list.Controls.Add(description);

            void Reveal(object sender, EventArgs args)
            {
                if (!Visible) return;
                if (Dock == DockStyle.Top)
                {
                    // Align the whole compact entry with the top of the viewport.
                    int offset = name.Top - list.AutoScrollPosition.Y - Padding.Bottom;
                    list.AutoScrollPosition = new Point(0, Math.Max(0, offset));
                }
                else
                {
                    list.ScrollControlIntoView(description);
                    list.ScrollControlIntoView(name);
                }
            }
            button.Enter += Reveal;
            button.MouseEnter += Reveal;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) actionFont.Dispose();
        base.Dispose(disposing);
    }

    private static IEnumerable<Button> Buttons(Control root)
    {
        foreach (Control child in root.Controls)
        {
            if (child is Button button) yield return button;
            else if (child is Panel or SplitContainer)
                foreach (var nested in Buttons(child)) yield return nested;
        }
    }

    // On small desktops keep the full width available for tables.
    public void Fit(Size area)
    {
        if (!Visible || area.Width < 200 || area.Height < 100) return;
        bool side = area.Width >= 60 * Font.Height;
        Dock = side ? DockStyle.Right : DockStyle.Top;
        int gap = Math.Max(8, Font.Height / 2);
        Padding = side ? new Padding(gap, 0, 0, 0) : new Padding(0, 0, 0, gap);
        if (side) Width = Math.Min(20 * Font.Height, area.Width / 3);
        int width = (side ? Width - gap : area.Width) - SystemInformation.VerticalScrollBarWidth - 2 * gap;
        int titleWidth = side ? width : Math.Min(width / 3, 14 * Font.Height);
        int y = gap;
        int rowHeight = 0;

        list.SuspendLayout();
        list.AutoScrollPosition = Point.Empty;
        foreach (var entry in entries)
        {
            var name = entry.NameLabel;
            var description = entry.TextLabel;
            name.Visible = description.Visible = entry.Command.Visible;
            if (!entry.Command.Visible) continue;
            int titleHeight = Place(name, gap, y, titleWidth);
            int textHeight = side ? Place(description, gap, y + titleHeight + 2, width)
                : Place(description, titleWidth + 2 * gap, y, width - titleWidth - gap);
            if (side) y += gap + titleHeight + 2 + textHeight;
            else rowHeight = Math.Max(rowHeight, Math.Max(titleHeight, textHeight));
        }
        if (!side)
        {
            // The compact view shows one complete entry and follows mouse or keyboard focus.
            Height = Math.Min(rowHeight + 3 * gap, area.Height / 4);
            foreach (var entry in entries)
            {
                if (!entry.Command.Visible) continue;
                entry.NameLabel.Top = entry.TextLabel.Top = y;
                y += rowHeight + 2 * gap;
            }
            y -= gap;
        }
        list.AutoScrollMinSize = new Size(0, y);
        list.ResumeLayout(true);
    }

    private static int Place(Label text, int x, int y, int width)
    {
        int height = text.GetPreferredSize(new Size(width, 0)).Height;
        text.SetBounds(x, y, width, height);
        return height;
    }

    private sealed class Entry
    {
        public string Caption { get; }
        public string Text { get; }
        public Button Command { get; set; }
        public Label NameLabel { get; set; }
        public Label TextLabel { get; set; }
        public Entry(string caption, string text) { Caption = caption; Text = text; }
    }

    private static Entry[] Descriptions(Page page) => page switch
    {
        Page.Server => new[]
        {
            new Entry("Cerca aggiornamenti", "Controlla Windows e le applicazioni. Preseleziona gli aggiornamenti standard e apre il piano per la verifica."),
            new Entry("Aggiorna dati", "Rilegge lo stato del server e azzera le selezioni. Ripristina gli orari del profilo."),
            new Entry("Verifica Acronis", "Controlla il backup con un rapporto JSON o tramite API. Verifica a parte la possibilità di ripristino."),
            new Entry("Genera rapporto", "Salva l’inventario e gli aggiornamenti Windows disponibili nella sezione Sessioni."),
            new Entry("Impostazioni", "Imposta orari, spazio libero minimo ed esclusioni per questo server."),
            new Entry("Importa profilo", "Dopo la conferma applica i parametri di manutenzione e le esclusioni del file JSON."),
            new Entry("Esporta profilo", "Salva i parametri di manutenzione e le esclusioni in un file JSON."),
            new Entry("Interventi in sospeso", "Apre la prima sessione da completare. Il numero indica quante richiedono attenzione.")
        },
        Page.Windows => new[]
        {
            new Entry("Scansiona Windows", "Cerca le patch nella sorgente configurata sul server e azzera le precedenti selezioni Windows."),
            new Entry("Seleziona visibili non SQL", "Seleziona solo le patch consentite e visibili, escludendo SQL. Le patch esclusive vanno pianificate da sole."),
            new Entry("Deseleziona tutto", "Toglie tutte le spunte Windows, anche dalle righe nascoste dal filtro."),
            new Entry("Dettagli e condizioni", "Mostra la revisione, le condizioni di licenza e il motivo di eventuali blocchi."),
            new Entry("Rivedi piano", "Apre il piano con le patch e le applicazioni selezionate.")
        },
        Page.Applications => new[]
        {
            new Entry("Cerca online", "Confronta le versioni con WinGet. Per Oracle JRE 8 mostra solo la versione. Per PDFCreator e VMware Tools consulta Dettagli."),
            SearchArchive(),
            new Entry("Installa applicazione…", "Scegli un’applicazione da installare sul server. Il programma cerca la versione online."),
            InstallFromArchive(),
            new Entry("Aggiungi al piano", "Prepara la nuova installazione da sola. Se ci sono altre selezioni, conferma la sostituzione."),
            new Entry("Annulla", "Torna alle applicazioni senza modificare la selezione."),
            new Entry("Seleziona standard visibili", "Seleziona le proposte standard visibili. Le operazioni avanzate richiedono una scelta esplicita."),
            new Entry("Deseleziona tutto", "Toglie le spunte da tutte le applicazioni, comprese quelle nascoste."),
            new Entry("Dettagli", "Mostra versione, architettura e motivo della scelta. Per gli aggiornamenti indica origine e impronta SHA-256."),
            new Entry("Rivedi piano", "Mostra insieme le applicazioni e le patch Windows selezionate."),
            new Entry("Conferma versione", "Registra la versione installata come verificata e riattiva gli aggiornamenti."),
            new Entry("Sospendi versione", "Blocca la versione segnalata e sospende gli aggiornamenti del prodotto. La versione installata rimane sul server."),
            new Entry("Riprendi aggiornamenti", "Riattiva la ricerca delle versioni ammesse dal profilo.")
        },
        Page.Archive => new[]
        {
            new Entry("Scarica selezionati", "Cerca su WinGet e salva i pacchetti spuntati, anche quelli nascosti dal filtro. Puoi preparare varianti assenti dal server."),
            new Entry("Aggiorna archivio", "Cerca online le ultime versioni di tutti i pacchetti già archiviati, indipendentemente dal filtro e dalle spunte."),
            new Entry("Esporta archivio…", "Crea un nuovo ZIP con l’intero archivio. Comunica l’impronta SHA-256 tramite un canale sicuro e separato."),
            new Entry("Importa archivio…", "Verifica lo ZIP con l’impronta SHA-256 ricevuta separatamente da una fonte fidata, poi importa i pacchetti."),
            SearchArchive(),
            InstallFromArchive()
        },
        Page.Plan => new[]
        {
            new Entry("Anteprima", "Mostra il piano e segnala i controlli ancora necessari. Puoi leggerlo prima di dare qualsiasi autorizzazione."),
            new Entry("Verifica e autorizza…", "Avvia o pianifica il lavoro solo dopo la verifica e la conferma. Il riavvio richiede un consenso a parte.")
        },
        Page.History => new[]
        {
            new Entry("Aggiorna", "Rilegge le sessioni del server e aggiorna il riepilogo."),
            new Entry("Apri registro", "Mostra le operazioni della sessione selezionata. Puoi anche fare doppio clic sulla riga."),
            new Entry("Annulla azione", "Annulla un intervento o un riavvio ancora in attesa. Le modifiche già applicate restano valide."),
            new Entry("Esamina interruzione", "Dopo i controlli manuali sul server, consente di chiudere una sessione interrotta senza ripetere le installazioni."),
            new Entry("Esporta rapporto", "Copia i dati completi della sessione in una cartella privata."),
            new Entry("ZIP diagnostico", "Crea un file ZIP ridotto per l’assistenza. Controllane il contenuto prima di condividerlo.")
        },
        Page.Logs => new[]
        {
            new Entry("Aggiorna", "Rilegge il registro della sessione. Attiva CBS per vedere le operazioni di manutenzione di Windows."),
            new Entry("Copia", "Copia negli appunti il testo selezionato. Se la selezione è vuota, copia tutto il testo visualizzato.")
        },
        Page.Diagnostics => new[]
        {
            new Entry("Carica cronologia", "Legge le operazioni di Windows Update. Puoi nascondere gli aggiornamenti delle definizioni di Defender."),
            new Entry("Dettagli evento", "Spiega l’esito dell’operazione selezionata e mostra il relativo codice."),
            new Entry("Diagnostica riavvio", "Verifica i segnali di riavvio in sospeso senza riavviare il server.")
        },
        _ => throw new ArgumentOutOfRangeException(nameof(page))
    };

    private static Entry SearchArchive() => new("Cerca in archivio",
        "Confronta le applicazioni installate con i soli pacchetti locali. Sostituisce i risultati e le spunte delle applicazioni.");

    private static Entry InstallFromArchive() => new("Installa da archivio…",
        "Scegli una variante già archiviata per installare un’applicazione assente. Verifica e autorizza l’operazione nel piano.");
}
