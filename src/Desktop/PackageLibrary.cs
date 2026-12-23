using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using ServerPatch.Core;

namespace ServerPatch.Desktop;

internal sealed class PackageLibrary
{
    private readonly MainWindow window;
    private readonly ItemTable<PackageInfo> packages = new("Archivio dei pacchetti approvati");
    private readonly ItemTable<PackageInfo> matches = new("Versioni trovate online", _ => true);
    private readonly ItemTable<AppInfo> profiles = new("Profili dei pacchetti supportati", a => !a.LocalOnly);
    private readonly TextBox exact = Ui.Entry("ID esatto del pacchetto Chocolatey");
    private readonly Label location = Ui.Caption("");
    public Control Archive { get; }
    public Control Catalog { get; }

    public PackageLibrary(MainWindow window)
    {
        this.window = window;
        packages.Column("ID pacchetto", 170, p => p.Id).Column("Versione", 90, p => p.Version, version: true)
            .Column("Byte", 85, p => p.Size).Column("SHA-256", 245, p => p.Hash).Column("File", 140, p => p.FileName);
        packages.Activated += PackageDetails;
        location.MaximumSize = new System.Drawing.Size(570, 0);
        Archive = Ui.Layout(Ui.Layout(packages, Ui.Row(location)), Ui.Row(
            window.Command("Verifica archivio", async () => Show("Verifica dell’archivio", await VerifyCurrent()), true, true),
            window.Command("Esamina cartella", Inspect, cancellable: true),
            window.Command("Importa pacchetti", Import, cancellable: true),
            window.Command("Esporta archivio", Export, cancellable: true),
            window.Command("Elimina vecchie versioni", Prune, cancellable: true),
            window.Command("Cambia unità", ChangeVolume),
            Ui.Button("Dettagli", PackageDetails)));

        profiles.Column("Prodotto", 125, p => p.Name).Column("Arch.", 63, p => p.Architecture)
            .Column("Formato", 85, p => p.Installer.ToUpperInvariant()).Column("Lingua", 76, p => p.Locale)
            .Column("ID approvato", 195, p => p.PackageId).Column("ID originale", 118, p => p.UpstreamId)
            .Column("Gestione", 108, p => p.LocalOnly ? "Solo locale" : p.Advanced ? "Avanzata" : "Standard");
        matches.Column("ID pacchetto", 145, p => p.Id).Column("Versione", 105, p => p.Version, version: true)
            .Column("Origine", 245, p => p.Source).Column("Note", 125, p => p.Notes);

        var split = new SplitContainer { Orientation = Orientation.Horizontal, Height = 480, SplitterDistance = 222, SplitterWidth = 7 };
        split.Panel1.Controls.Add(Ui.Layout(profiles, Ui.Row(
            window.Command("Cerca ID selezionati", () => Search(false), true, true),
            window.Command("Cerca ID originali", () => Search(true), cancellable: true),
            Ui.Button("Deseleziona tutto", profiles.UncheckAll),
            window.Command("Approva ID", Mapping))));
        split.Panel2.Controls.Add(Ui.Layout(matches, Ui.Row(Ui.Caption("ID pacchetto"), exact,
            window.Command("Cerca ID esatto", () => Lookup(new[] { exact.Text.Trim() }), cancellable: true),
            window.Command("Scarica versioni selezionate", Collect, true, true))));
        Catalog = split;
    }

    private void PackageDetails()
    {
        if (packages.Current is PackageInfo p) Dialogs.Review(window, p.Id,
            $"{p.FileName}    {p.Size:N0} byte\n{p.Source}\nSHA-256    {p.Hash}\n{p.Notes}");
    }

    private Task<FeedSnapshot> Execute(FeedRequest request) =>
        window.Service.FeedAsync(request, window.Progress, window.Token);

    private static string Describe(FeedSnapshot snapshot) =>
        $"{snapshot.Message}\n{snapshot.Path}\nSHA-256 del file SHA256SUMS\n{snapshot.Hash}\n\n" +
        string.Join("\n", snapshot.Packages.Select(p => $"{p.Id}    {p.Version}    {p.Size:N0} byte"));

    private void Show(string title, FeedSnapshot snapshot) => Dialogs.Review(window, title, Describe(snapshot));

    private void Display(FeedSnapshot snapshot)
    {
        location.Text = snapshot.Path.Length == 0 ? snapshot.Message : snapshot.Path;
        packages.LoadRows(snapshot.Packages);
    }

    private async Task<FeedSnapshot> VerifyCurrent()
    {
        var current = await Execute(new FeedRequest { Action = FeedAction.Verify });
        Display(current);
        return current;
    }

    public async Task Verify() => await VerifyCurrent();

    private async Task Inspect()
    {
        string path = Dialogs.Folder(window, "Scegli la cartella dei pacchetti Chocolatey completi di tutti i file");
        if (path != null) Show("Cartella dei pacchetti", await Execute(new FeedRequest { Action = FeedAction.InspectFolder, Path = path }));
    }

    private async Task Import()
    {
        string path = Dialogs.Folder(window, "Scegli la cartella dei pacchetti fornita dall’amministratore");
        if (path == null) return;
        string sha = Dialogs.Prompt(window, "Verifica origine", "Impronta SHA-256 del file SHA256SUMS ricevuta tramite un canale affidabile");
        if (string.IsNullOrEmpty(sha)) return;
        var incoming = await Execute(new FeedRequest { Action = FeedAction.InspectFolder, Path = path });
        await Change(new FeedRequest { Action = FeedAction.Import, Path = path, Hash = sha }, "Importa pacchetti",
            $"Approva solo pacchetti verificati e completi di tutti i file. Gli script possono essere eseguiti con i privilegi di SYSTEM.\n\n{Describe(incoming)}");
    }

    private async Task Export()
    {
        string path = Dialogs.Folder(window, "Scegli dove salvare l’archivio portatile dei pacchetti");
        if (path != null) Show("Archivio esportato", await Execute(new FeedRequest { Action = FeedAction.Export, Path = path }));
    }

    private Task Prune() => Change(new FeedRequest { Action = FeedAction.Prune }, "Elimina vecchie versioni",
        "Eliminare le copie obsolete? Restano le due versioni più recenti, quelle installate, quelle confermate e le dipendenze. " +
        "Prima di procedere, esporta i pacchetti necessari su altri server.");

    private async Task ChangeVolume()
    {
        var root = Dialogs.Prompt(window, "Percorso dell’archivio", @"Indica l’unità (es. D:\) o lascia vuoto per usare il percorso predefinito del server.");
        if (root == null) return;
        await Change(new FeedRequest { Action = FeedAction.ChangeVolume, Path = root }, "Cambia unità",
            $"Usare {(root == "" ? "il percorso predefinito" : root)} per i nuovi pacchetti? Quelli esistenti restano sull’unità precedente.");
    }

    private async Task Change(FeedRequest request, string title, string message)
    {
        if (!Dialogs.Review(window, title, message, title)) return;
        request.Confirmed = true;
        var snapshot = await Execute(request);
        window.Selection.Apps.LoadRows(Array.Empty<AppRow>());
        Display(snapshot);
        Show(title, snapshot);
    }

    public async Task RefreshCatalog()
    {
        profiles.LoadRows(await window.Service.CatalogAsync());
        matches.LoadRows(Array.Empty<PackageInfo>());
    }

    private async Task Mapping()
    {
        var variant = profiles.RequireRow();
        string id = Dialogs.Prompt(window, "Associa un pacchetto",
            $"ID pacchetto per {variant.Key}. Lascia vuoto per rimuovere l’associazione.", variant.PackageId);
        if (id == null) return;
        if (!Dialogs.Review(window, "Conferma associazione della variante",
            $"{variant.Key} → {(id == "" ? "predefinito" : id)}\nVerifica architettura, lingua, canale e modalità di installazione automatica del pacchetto.",
            "Salva associazione")) return;
        var settings = await window.Service.SettingsAsync();
        string key = settings.Mappings.Keys.SingleOrDefault(k => string.Equals(k, variant.Key, StringComparison.OrdinalIgnoreCase)) ?? variant.Key;
        if (id == "") settings.Mappings.Remove(key);
        else settings.Mappings[key] = id;
        await window.Service.SaveSettingsAsync(settings);
        window.Configure(settings);
        await RefreshCatalog();
    }

    private Task Search(bool upstream)
    {
        if (profiles.Selected.Count == 0) throw new InvalidOperationException("Seleziona almeno una voce del catalogo.");
        return Lookup(profiles.Selected.Select(p => upstream ? p.UpstreamId : p.PackageId));
    }

    private async Task Lookup(IEnumerable<string> ids)
    {
        matches.LoadRows(Array.Empty<PackageInfo>());
        var found = new List<PackageInfo>();
        foreach (var id in ids.Distinct(StringComparer.OrdinalIgnoreCase))
            found.AddRange(await window.Service.SearchAsync(id, window.Token));
        matches.LoadRows(found);
    }

    private async Task Collect()
    {
        var selected = matches.Selected.ToList();
        if (selected.Count == 0) throw new InvalidOperationException("Seleziona le versioni dei pacchetti da scaricare.");
        var source = (await window.Service.SettingsAsync()).OnlineSource;
        await Change(new FeedRequest { Action = FeedAction.Collect, Packages = selected, Source = source }, "Scarica pacchetti",
            $"Chocolatey Package Internalizer richiede una licenza Business o MSP. Verifica tutti gli script prima di eseguirli come SYSTEM.\n" +
            $"Prima di cercare aggiornamenti nell’archivio, associa ogni ID alla variante esatta del prodotto.\n" +
            $"Origine    {source}\n\n" + string.Join("\n", selected.Select(p => p.Id + "    " + p.Version)));
    }
}
