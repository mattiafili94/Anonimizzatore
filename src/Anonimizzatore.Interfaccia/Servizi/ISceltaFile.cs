namespace Anonimizzatore.Interfaccia.Servizi;

/// <summary>Le finestre "Salva con nome" e "Apri" del sistema: le mette a disposizione l'host (app o anteprima).</summary>
public interface ISceltaFile
{
    /// <summary>Il percorso scelto, o <c>null</c> se l'utente annulla.</summary>
    Task<string?> DoveSalvareAsync(string nomeProposto, string estensione, string descrizione);

    /// <summary>Il file scelto, o <c>null</c> se l'utente annulla.</summary>
    Task<string?> QualeAprireAsync(string estensione, string descrizione);
}
