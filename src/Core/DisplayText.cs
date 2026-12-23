namespace ServerPatch.Core;

// The desktop and exported reports share labels. Stored values remain language independent.
public static class DisplayText
{
    public static string YesNo(bool value) => value ? "Sì" : "No";

    public static string PhaseName(Phase value) => value switch
    {
        Phase.Draft => "Bozza",
        Phase.Scheduled => "Pianificata",
        Phase.Running => "In corso",
        Phase.WaitingRestart => "In attesa del riavvio",
        Phase.RestartRequested => "Riavvio richiesto",
        Phase.Verifying => "Verifica in corso",
        Phase.ReviewRequired => "Verifica manuale richiesta",
        Phase.Cancelled => "Annullata",
        Phase.Completed => "Completata",
        Phase.Warnings => "Completata con avvisi",
        Phase.Failed => "Non riuscita",
        _ => "Stato sconosciuto"
    };

    public static string ActionName(PackageAction value) => value switch
    {
        PackageAction.Update => "Aggiornamento con Chocolatey",
        PackageAction.Adopt => "Passaggio alla gestione con Chocolatey",
        PackageAction.Online => "Aggiornamento dal produttore",
        _ => "Operazione sconosciuta"
    };

    public static string Operation(string value) => value switch
    {
        "Install" => "Installazione",
        "Uninstall" => "Disinstallazione",
        "Unknown" => "Operazione sconosciuta",
        _ => value
    };

    public static string Result(string value) => value switch
    {
        "Not started" => "Non avviata",
        "In progress" => "In corso",
        "Succeeded" => "Completata",
        "Succeeded with errors" => "Completata con errori",
        "Failed" => "Non riuscita",
        "Aborted" => "Interrotta",
        "Review" => "Da verificare",
        "Unknown" => "Esito sconosciuto",
        _ => value
    };
}
