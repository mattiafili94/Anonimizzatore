namespace Anonimizzatore.Interfaccia.Servizi;

public sealed record Notifica(Guid Id, string Testo);

/// <summary>
/// Conferme brevi che non chiedono nulla ("Testo copiato"): una alla volta in basso, spariscono da sole. Gli errori non passano da
/// qui: restano a schermo finché non si risolvono.
/// </summary>
public sealed class Notifiche
{
    // Sempre una lista nuova: il timer che toglie una notifica gira su un altro thread mentre la pagina può disegnare questa.
    private readonly Lock _blocco = new();
    private IReadOnlyList<Notifica> _elenco = [];

    public IReadOnlyList<Notifica> Elenco => _elenco;

    public event Action? Cambiato;

    public void Mostra(string testo, TimeSpan? durata = null)
    {
        var notifica = new Notifica(Guid.NewGuid(), testo);
        lock (_blocco) _elenco = [.. _elenco, notifica];
        Cambiato?.Invoke();
        _ = Task.Delay(durata ?? TimeSpan.FromSeconds(3)).ContinueWith(_ =>
        {
            lock (_blocco) _elenco = [.. _elenco.Where(n => n.Id != notifica.Id)];
            Cambiato?.Invoke();
        });
    }
}
