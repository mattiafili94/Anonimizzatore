using Anonimizzatore.Interfaccia.Servizi;

namespace Anonimizzatore.Anteprima;

/// <summary>Nel browser non ci sono le finestre di Windows: si usa sempre lo stesso file nella cartella temporanea dell'anteprima.</summary>
internal sealed class SceltaFileFinta(string cartella) : ISceltaFile
{
    public Task<string?> DoveSalvareAsync(string nomeProposto, string estensione, string descrizione) => Percorso(estensione);

    public Task<string?> QualeAprireAsync(string estensione, string descrizione) => Percorso(estensione);

    private Task<string?> Percorso(string estensione) => Task.FromResult<string?>(Path.Combine(cartella, "prova" + estensione));
}
