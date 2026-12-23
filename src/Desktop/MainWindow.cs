using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using ServerPatch.Core;

namespace ServerPatch.Desktop;

internal enum Page { Server, Windows, Applications, Plan, Archive, History, Logs, Diagnostics, Catalog }

public sealed class MainWindow : Form
{
    private readonly Dictionary<Page, Control> pages = new();
    private readonly Dictionary<Page, Button> links = new();
    private readonly Dictionary<Page, string> hints = new();
    private readonly Dictionary<Page, ActionGuide> guides = new();
    private readonly ToolTip tips = new() { ShowAlways = true, AutoPopDelay = 15000 };
    private readonly Button toggleGuide;
    private bool guideOpen = true;
    private readonly Panel body = new() { Dock = DockStyle.Fill };
    private readonly Label title = Ui.Heading("", 16);
    private readonly Label hint = Ui.Caption("");
    private readonly Label status = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
        AutoEllipsis = true, Padding = new Padding(12, 0, 6, 0), UseMnemonic = false };
    private readonly ProgressBar progress = new() { Dock = DockStyle.Right, Width = 150, Visible = false };
    private readonly Button stop;
    private readonly Overview overview;
    private readonly MaintenancePlan plan;
    private readonly PackageLibrary library;
    private IDisposable watcher;
    private CancellationTokenSource operation;

    internal Page CurrentPage { get; private set; }
    internal IConsoleService Service { get; }
    internal Inventory Selection { get; }
    internal Sessions Sessions { get; }
    internal IProgress<ProgressEvent> Progress { get; private set; }
    internal CancellationToken Token => operation.Token;

    public MainWindow(IConsoleService service, string jobId = null)
    {
        Service = service ?? throw new ArgumentNullException(nameof(service));
        SuspendLayout();
        Text = "Server Patch Manager";
        Font = new Font("Segoe UI", 9.5f);
        ForeColor = Ui.Ink;
        BackColor = Ui.Canvas;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        var screen = Screen.FromPoint(Cursor.Position).WorkingArea;
        Size = new Size(Math.Min(1280, screen.Width), Math.Min(820, screen.Height));
        MinimumSize = new Size(Math.Min(790, screen.Width), Math.Min(590, screen.Height));

        var navigation = new Panel { Dock = DockStyle.Left, BackColor = Ui.Ink, Width = 177, AutoScroll = true };
        var brand = Ui.Heading("SERVER PATCH\nMANAGER", 11);
        brand.ForeColor = Color.White;
        brand.Padding = new Padding(16, 18, 0, 18);

        Selection = new Inventory(this);
        Sessions = new Sessions(this);
        plan = new MaintenancePlan(this);
        library = new PackageLibrary(this);
        overview = new Overview(this);
        Add(Page.Server, "Server", "Cerca gli aggiornamenti di Windows e delle applicazioni, poi verifica la selezione.", overview.Content);
        Add(Page.Windows, "Windows Update", "Scegli le patch disponibili dalla sorgente configurata sul server.", Selection.Windows);
        Add(Page.Applications, "Applicazioni", "Cerca gli aggiornamenti online. In Dettagli trovi l’origine dei file e le impronte SHA-256.", Selection.Applications);
        Add(Page.Plan, "Piano di intervento", "Per modificare la selezione torna a Windows Update o Applicazioni. I filtri conservano le spunte.", plan.Content);
        Add(Page.Archive, "Archivio pacchetti", "Qui puoi gestire i pacchetti locali di Chocolatey, se li utilizzi.", library.Archive);
        Add(Page.History, "Sessioni", "Seleziona un intervento per controllarne l’avanzamento, l’esito e i rapporti.", Sessions.History);
        Add(Page.Logs, "Registri", "Consulta il registro della sessione o le operazioni di manutenzione di Windows.", Sessions.Logs);
        Add(Page.Diagnostics, "Cronologia", "Consulta gli eventi di Windows Update e verifica se serve un riavvio.", Selection.Diagnostics);
        Add(Page.Catalog, "Catalogo", "Per cercare pacchetti Chocolatey indica la sorgente HTTPS nelle impostazioni del server.", library.Catalog);

        foreach (Page page in Enum.GetValues(typeof(Page)))
        {
            var button = links[page];
            navigation.Controls.Add(button);
            navigation.Controls.SetChildIndex(button, 0);
        }
        navigation.Controls.Add(brand);
        brand.Dock = DockStyle.Top;
        navigation.Controls.SetChildIndex(brand, navigation.Controls.Count - 1);
        toggleGuide = Ui.Button("Nascondi guida", () =>
        {
            guideOpen = !guideOpen;
            toggleGuide.Text = toggleGuide.AccessibleName = guideOpen ? "Nascondi guida" : "Mostra guida";
            ShowGuide();
        });
        Describe(toggleGuide, "Mostra o nasconde le spiegazioni dei pulsanti in tutte le schede.");
        toggleGuide.Margin = new Padding(14, 5, 0, 5);
        var banner = Ui.Row(title, toggleGuide, hint);
        banner.SetFlowBreak(toggleGuide, true);
        hint.Margin = new Padding(0, 0, 0, 12);
        var work = Ui.Layout(body, banner);
        work.Padding = new Padding(18, 8, 18, 12);
        work.Resize += (_, _) => hint.MaximumSize = new Size(Math.Max(300, work.ClientSize.Width - 40), 0);

        stop = Ui.Button("Interrompi", () => operation?.Cancel());
        Describe(stop, "Chiede di interrompere la ricerca o il trasferimento in corso.");
        stop.Dock = DockStyle.Right;
        stop.Visible = false;
        var strip = new Panel { Dock = DockStyle.Bottom, Height = 38, BackColor = Color.White, Padding = new Padding(0, 4, 8, 4) };
        strip.Controls.AddRange(new Control[] { status, progress, stop });
        Controls.AddRange(new Control[] { work, strip, navigation });
        ShowPage(Page.Server);
        ResumeLayout(true);

        Shown += async (_, _) =>
        {
            await Run("Lettura dei dati del server", async () =>
            {
                watcher = Service.Watch(OnJobChanged);
                if (string.IsNullOrEmpty(jobId)) await overview.Refresh();
                else
                {
                    await Sessions.Open(jobId);
                    Configure(await Service.SettingsAsync());
                }
            });
        };
        FormClosing += (_, e) =>
        {
            if (operation == null) return;
            e.Cancel = true;
            SetStatus("Attendi la fine dell’operazione prima di chiudere.");
        };
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            watcher?.Dispose();
            tips.Dispose();
        }
        base.Dispose(disposing);
    }

    private void OnJobChanged()
    {
        if (IsDisposed || Disposing || !IsHandleCreated) return;
        try { BeginInvoke(new Action(Sessions.Notify)); }
        catch (InvalidOperationException) when (IsDisposed || Disposing || !IsHandleCreated) { }
    }

    private void Describe(Button button, string description)
    {
        button.AccessibleDescription = description;
        tips.SetToolTip(button, description);
    }

    private void ShowGuide()
    {
        var guide = guides[CurrentPage];
        guide.Visible = guideOpen;
        if (guideOpen) guide.Fit(body.ClientSize);
    }

    private void Add(Page page, string label, string description, Control content)
    {
        var b = Ui.Button(label, () => Navigate(page));
        b.AutoSize = false;
        b.Height = 43;
        b.Dock = DockStyle.Top;
        b.TextAlign = ContentAlignment.MiddleLeft;
        b.Padding = new Padding(13, 1, 0, 1);
        b.FlatAppearance.BorderSize = 0;
        b.ForeColor = Color.White;
        b.FlatAppearance.MouseOverBackColor = Color.FromArgb(41, 78, 90);
        links.Add(page, b);
        hints.Add(page, description);
        Describe(b, description);
        var guide = new ActionGuide(page, content, tips);
        guides.Add(page, guide);
        var view = Ui.Layout(content, guide);
        view.Visible = false;
        view.SizeChanged += (_, _) => guide.Fit(view.ClientSize);
        view.VisibleChanged += (_, _) => guide.Fit(view.ClientSize);
        pages.Add(page, view);
        body.Controls.Add(view);
    }

    private async void Navigate(Page page)
    {
        if (operation != null) return;
        ShowPage(page);
        if (page == Page.Server)
            await Run("Lettura dei dati del server", overview.Loaded ? overview.LoadNotice : overview.Refresh);
        if (page == Page.History || page == Page.Logs) await Run("Caricamento delle sessioni", Sessions.Refresh);
        if (page == Page.Archive) await Run("Verifica dell’archivio pacchetti", library.Verify);
        if (page == Page.Catalog) await Run("Caricamento del catalogo", library.RefreshCatalog);
    }

    internal Task UpdateNotice() => overview.LoadNotice();

    internal void ShowPage(Page page)
    {
        if (page == Page.Plan) plan.ShowScanSummary();
        pages[CurrentPage].Visible = false;
        CurrentPage = page;
        foreach (var pair in links) pair.Value.BackColor = pair.Key == page ? Ui.Accent : Ui.Ink;
        title.Text = links[page].Text;
        hint.Text = hints[page];
        pages[page].Visible = true;
        pages[page].BringToFront();
        ShowGuide();
    }

    internal void Configure(Settings profile)
    {
        plan.Configure(profile);
        Selection.Clear();
    }

    internal Button Command(string label, Func<Task> action, bool primary = false, bool cancellable = false)
        => Ui.Button(label, () => _ = Run(label, action, cancellable), primary);

    internal void SetStatus(string message, bool error = false)
    {
        status.ForeColor = error ? Ui.Warning : Ui.Ink;
        status.Text = message;
    }

    internal async Task Run(string label, Func<Task> action, bool cancellable = false)
    {
        if (operation != null) return;
        using var request = new CancellationTokenSource();
        operation = request;
        stop.Visible = cancellable;
        body.Enabled = false;
        progress.Visible = true;
        progress.Style = ProgressBarStyle.Marquee;
        SetStatus(label + "…");
        Progress = new Progress<ProgressEvent>(p =>
        {
            if (operation != request) return;
            SetStatus(p.Stage + "   " + p.Message);
            progress.Style = p.Percent < 0 ? ProgressBarStyle.Marquee : ProgressBarStyle.Continuous;
            if (p.Percent >= 0) progress.Value = Math.Min(100, p.Percent);
        });
        try
        {
            await action();
            SetStatus("Pronto");
        }
        catch (OperationCanceledException) { SetStatus("Richiesta annullata."); }
        catch (Exception ex)
        {
            SetStatus(ex.Message, true);
            MessageBox.Show(this, ex.Message, label, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            operation = null;
            Progress = null;
            body.Enabled = true;
            stop.Visible = progress.Visible = false;
        }
    }
}
