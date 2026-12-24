using System.Text.Json;
using Anonimizzatore.Motore.Anonimizzazione;
using Anonimizzatore.Motore.Controllo;
using Anonimizzatore.Motore.Deanonimizzazione;
using Anonimizzatore.Motore.Legenda;
using Anonimizzatore.Motore.Mappa;
using Anonimizzatore.Motore.Profili;
using Anonimizzatore.Motore.SchemaDb;

namespace Anonimizzatore.Interfaccia.Servizi;

/// <summary>Il risultato dell'ultimo "Anonimizza": tutto ciò che serve per mostrarlo, copiarlo e controllarlo.</summary>
public sealed record SessioneAnonimizzazione(
    IReadOnlyList<string> ScriptOriginali,
    RisultatoAnonimizzazione Risultato,
    TestoUnico Testo,
    EsitoControllo Controllo,
    Guid ProfiloId);

/// <summary>Il risultato dell'ultimo "Ripristina".</summary>
public sealed record SessioneRipristino(string Risposta, RisultatoDeAnonimizzazione Risultato, Guid ProfiloId);

/// <summary>Che cosa ha fatto l'importazione di un backup.</summary>
public sealed record EsitoImportBackup(int Aggiunti, int Sostituiti, int Lasciati);

/// <summary>
/// Lo stato dell'app: i profili (con le loro mappe), quello in uso e il lavoro in corso nelle due schermate, che resta anche
/// se si cambia pagina. Chiama il motore; non contiene regole di anonimizzazione.
/// </summary>
public sealed class StatoApp(OpzioniApp opzioni, IProtezioneDati protezione)
{
    private readonly ArchivioProfili _archivio = new(Path.Combine(opzioni.CartellaDati, "profili"), protezione);
    private readonly string _fileImpostazioni = Path.Combine(opzioni.CartellaDati, "impostazioni.json");
    private readonly SemaphoreSlim _una = new(1, 1);
    private List<ProfiloSalvato> _profili = [];

    // Gli ultimi script anonimizzati, per profilo: al ritorno dice quali commenti c'erano davvero.
    private readonly Dictionary<Guid, string> _ultimoTesto = [];
    private Guid? _correnteId;

    public event Action? Cambiato;

    public bool Caricato { get; private set; }
    public bool Occupato { get; private set; }
    public IReadOnlyList<ProfiloSalvato> Profili => _profili;

    /// <summary>File di profilo che non si sono potuti leggere (con il motivo): se ne parla all'utente, non si ignorano.</summary>
    public IReadOnlyList<string> ProfiliIllegibili { get; private set; } = [];

    public ProfiloSalvato? Corrente => _profili.FirstOrDefault(p => p.Profilo.Id == _correnteId);

    public string Versione => opzioni.Versione;
    public string CartellaDati => opzioni.CartellaDati;
    public bool Anteprima => opzioni.Anteprima;

    // --- lavoro in corso: Anonimizza ---

    /// <summary>Il contenuto degli editor degli script (sempre almeno uno).</summary>
    public List<string> Script { get; } = [""];

    public SessioneAnonimizzazione? Anonimizzato { get; private set; }

    /// <summary>Gli script non vuoti, nell'ordine: sono quelli che si anonimizzano.</summary>
    public IReadOnlyList<string> ScriptDaAnonimizzare => [.. Script.Where(s => !string.IsNullOrWhiteSpace(s))];

    /// <summary>Vero se il risultato mostrato corrisponde agli script e al profilo di adesso.</summary>
    public bool AnonimizzatoAggiornato =>
        Anonimizzato is { } a && a.ProfiloId == _correnteId && a.ScriptOriginali.SequenceEqual(ScriptDaAnonimizzare);

    // --- lavoro in corso: Ripristina ---

    public string RispostaIa { get; set; } = "";

    public SessioneRipristino? Ripristinato { get; private set; }

    public bool RipristinatoAggiornato =>
        Ripristinato is { } r && r.ProfiloId == _correnteId && r.Risposta == RispostaIa;

    // --- caricamento ---

    public async Task CaricaAsync()
    {
        await _una.WaitAsync();
        try
        {
            var (profili, errori) = await Task.Run(_archivio.CaricaTuttiTollerante);
            _profili = [.. profili];
            ProfiliIllegibili = errori;
            _correnteId = LeggiProfiloCorrente();
            if (Corrente is null) _correnteId = _profili.FirstOrDefault()?.Profilo.Id;
            Caricato = true;
        }
        finally
        {
            _una.Release();
        }
        Cambiato?.Invoke();
    }

    // --- profili ---

    /// <summary>Un nome valido per un profilo, o il motivo per cui non lo è.</summary>
    public string? ErroreNomeProfilo(string? nome, Guid? ignora = null)
    {
        nome = nome?.Trim();
        if (string.IsNullOrEmpty(nome)) return "Scrivi un nome per il profilo.";
        if (_profili.Any(p => p.Profilo.Id != ignora && NomeSql.Confronto.Equals(p.Profilo.Nome, nome)))
            return "Esiste già un profilo con questo nome.";
        return null;
    }

    public async Task<string?> CreaProfiloAsync(string nome, SchemaDatabase? schema = null)
    {
        if (ErroreNomeProfilo(nome) is { } errore) return errore;
        var profilo = new ProfiloSalvato(new Profilo { Nome = nome.Trim() }, new MappaCliente()) { Schema = schema };
        await SalvaFileAsync(profilo);
        _profili = [.. _profili.Append(profilo).OrderBy(p => p.Profilo.Nome, NomeSql.Confronto)];
        await SelezionaAsync(profilo.Profilo.Id);
        return null;
    }

    public async Task SelezionaAsync(Guid id)
    {
        if (_profili.All(p => p.Profilo.Id != id)) return;
        _correnteId = id;
        await Task.Run(() => ScriviProfiloCorrente(id));
        Cambiato?.Invoke();
    }

    public async Task<string?> RinominaAsync(Guid id, string nome)
    {
        var profilo = _profili.FirstOrDefault(p => p.Profilo.Id == id);
        if (profilo is null) return "Profilo non trovato.";
        if (ErroreNomeProfilo(nome, id) is { } errore) return errore;
        profilo.Profilo.Nome = nome.Trim();
        await SalvaFileAsync(profilo);
        _profili = [.. _profili.OrderBy(p => p.Profilo.Nome, NomeSql.Confronto)];
        Cambiato?.Invoke();
        return null;
    }

    /// <summary>Salva un profilo cambiato (regole, liste). Il risultato già mostrato non vale più: era fatto con le regole di prima.</summary>
    public async Task SalvaAsync(ProfiloSalvato profilo)
    {
        await SalvaFileAsync(profilo);
        if (profilo.Profilo.Id == _correnteId) Anonimizzato = null;
        Cambiato?.Invoke();
    }

    /// <summary>Mette (o toglie, con <c>null</c>) lo schema del database di un profilo. Il risultato già mostrato non vale più.</summary>
    public async Task ImpostaSchemaAsync(Guid id, SchemaDatabase? schema)
    {
        var profilo = _profili.FirstOrDefault(p => p.Profilo.Id == id);
        if (profilo is null) return;
        profilo.Schema = schema;
        await SalvaAsync(profilo);
    }

    public async Task EliminaAsync(Guid id)
    {
        await _una.WaitAsync();
        try
        {
            await Task.Run(() => _archivio.Elimina(id));
        }
        finally
        {
            _una.Release();
        }
        _profili = [.. _profili.Where(p => p.Profilo.Id != id)];
        if (_correnteId == id) _correnteId = _profili.FirstOrDefault()?.Profilo.Id;
        await Task.Run(() => ScriviProfiloCorrente(_correnteId));
        Cambiato?.Invoke();
    }

    /// <summary>
    /// "Rigenera nomi": svuota la mappa del profilo (nomi anonimi e commenti) e riparte da 1. Il risultato mostrato non vale più,
    /// perché i suoi nomi non si ripristinerebbero.
    /// </summary>
    public async Task RigeneraNomiAsync(Guid id)
    {
        var profilo = _profili.FirstOrDefault(p => p.Profilo.Id == id);
        if (profilo is null) return;
        await _una.WaitAsync(); // mai mentre un'anonimizzazione sta usando la stessa mappa
        try
        {
            profilo.Mappa.Rigenera();
            _ultimoTesto.Remove(id);
            await Task.Run(() => _archivio.Salva(profilo));
        }
        finally
        {
            _una.Release();
        }
        if (id == _correnteId)
        {
            Anonimizzato = null;
            Ripristinato = null;
        }
        Cambiato?.Invoke();
    }

    /// <summary>
    /// Dimentica i valori veri (<c>val_001</c>) trovati nei piani di esecuzione; i nomi degli oggetti restano. Il lavoro mostrato non vale
    /// più: i suoi valori non si ripristinerebbero.
    /// </summary>
    public async Task CancellaValoriAsync(Guid id)
    {
        var profilo = _profili.FirstOrDefault(p => p.Profilo.Id == id);
        if (profilo is null) return;
        await _una.WaitAsync(); // mai mentre un'anonimizzazione sta usando la stessa mappa
        try
        {
            profilo.Mappa.RimuoviValori();
            await Task.Run(() => _archivio.Salva(profilo));
        }
        finally
        {
            _una.Release();
        }
        if (Anonimizzato?.ProfiloId == id) Anonimizzato = null;
        if (Ripristinato?.ProfiloId == id) Ripristinato = null;
        Cambiato?.Invoke();
    }

    // --- backup ---

    /// <summary>Scrive tutti i profili in un file protetto da password.</summary>
    public async Task CreaBackupAsync(string percorso, string password)
    {
        await _una.WaitAsync(); // mai mentre un'anonimizzazione sta cambiando una mappa
        try
        {
            await Task.Run(() =>
            {
                // Prima un file temporaneo: se qualcosa va storto un backup precedente con lo stesso nome resta integro.
                var temporaneo = percorso + ".tmp";
                File.WriteAllBytes(temporaneo, BackupProfili.Crea(_profili, password));
                File.Move(temporaneo, percorso, overwrite: true);
            });
        }
        finally
        {
            _una.Release();
        }
    }

    /// <summary>
    /// Riporta i profili di un backup. Quelli già presenti restano come sono, a meno di <paramref name="sostituisci"/>. Se il file non
    /// si apre non cambia niente.
    /// </summary>
    /// <exception cref="BackupNonLeggibileException">Password sbagliata, o file che non è un backup.</exception>
    public async Task<EsitoImportBackup> ImportaBackupAsync(string percorso, string password, bool sostituisci)
    {
        int aggiunti = 0, sostituiti = 0, lasciati = 0;
        await _una.WaitAsync();
        try
        {
            var letti = await Task.Run(() => BackupProfili.Leggi(File.ReadAllBytes(percorso), password));
            foreach (var profilo in letti)
            {
                var id = profilo.Profilo.Id;
                var presente = _profili.Any(p => p.Profilo.Id == id);
                if (presente && !sostituisci)
                {
                    lasciati++;
                    continue;
                }

                profilo.Profilo.Nome = NomeLibero(profilo.Profilo.Nome, id);
                await Task.Run(() => _archivio.Salva(profilo));
                _profili = [.. _profili.Where(p => p.Profilo.Id != id).Append(profilo).OrderBy(p => p.Profilo.Nome, NomeSql.Confronto)];
                if (presente) sostituiti++;
                else aggiunti++;

                // Il lavoro mostrato era fatto con la mappa di prima.
                _ultimoTesto.Remove(id);
                if (Anonimizzato?.ProfiloId == id) Anonimizzato = null;
                if (Ripristinato?.ProfiloId == id) Ripristinato = null;
            }

            // Un file che qui non si apriva (copiato dal vecchio PC) può essere appena stato riscritto dal backup.
            ProfiliIllegibili = (await Task.Run(_archivio.CaricaTuttiTollerante)).Errori;
            if (Corrente is null)
            {
                _correnteId = _profili.FirstOrDefault()?.Profilo.Id;
                await Task.Run(() => ScriviProfiloCorrente(_correnteId));
            }
        }
        finally
        {
            _una.Release();
            Cambiato?.Invoke();
        }
        return new EsitoImportBackup(aggiunti, sostituiti, lasciati);
    }

    /// <summary>Il nome, o "nome (backup)", "nome (backup 2)"... se un altro profilo lo usa già.</summary>
    private string NomeLibero(string nome, Guid id)
    {
        var libero = nome;
        for (var n = 1; ErroreNomeProfilo(libero, id) is not null; n++)
            libero = $"{nome} ({(n == 1 ? "backup" : $"backup {n}")})";
        return libero;
    }

    // --- Anonimizza ---

    public void AggiungiScript()
    {
        Script.Add("");
        Cambiato?.Invoke();
    }

    /// <summary>Mette un testo nel primo riquadro vuoto, o in uno nuovo: non sovrascrive mai ciò che c'è.</summary>
    public void AggiungiTesto(string testo)
    {
        var vuoto = Script.FindIndex(string.IsNullOrWhiteSpace);
        if (vuoto >= 0) Script[vuoto] = testo;
        else Script.Add(testo);
        Cambiato?.Invoke();
    }

    public void RimuoviScript(int indice)
    {
        if (Script.Count <= 1) Script[0] = "";
        else Script.RemoveAt(indice);
        Cambiato?.Invoke();
    }

    /// <summary>I nomi anonimi trovati negli script, se sembrano già anonimizzati (vedi <see cref="NomiAnonimi.GiaPresenti"/>).</summary>
    public IReadOnlyList<string> NomiGiaAnonimi() =>
        Corrente is { } corrente
            ? [.. ScriptDaAnonimizzare.SelectMany(s => NomiAnonimi.GiaPresenti(s, corrente.Mappa)).Distinct(NomeSql.Confronto)]
            : [];

    /// <summary>Anonimizza gli script non vuoti con il profilo in uso, controlla il risultato e salva la mappa aggiornata.</summary>
    public async Task AnonimizzaAsync()
    {
        var corrente = Corrente ?? throw new InvalidOperationException("Nessun profilo scelto.");
        var script = ScriptDaAnonimizzare;
        if (script.Count == 0) return;

        await _una.WaitAsync();
        try
        {
            Occupato = true;
            Cambiato?.Invoke();

            // Una copia delle regole: nel frattempo l'utente può cambiarle nella pagina Profili.
            var regole = corrente.Profilo.Copia();
            var schema = corrente.Schema;
            var sessione = await Task.Run(() =>
            {
                var risultato = AnonimizzatoreScript.Anonimizza(script, regole, corrente.Mappa, schema);
                var testo = TestoPerIA.Componi(risultato, corrente.Mappa, schema, regole);
                var schemaAllegato = schema is null ? null : SchemaAnonimizzato.Genera(
                    schema, risultato.Script.Where(s => s.Testo is not null).Select(s => s.Testo!), regole, corrente.Mappa);
                var controllo = ControlloAntiFuga.Verifica(script, risultato, corrente.Mappa, regole, schemaAllegato);
                _archivio.Salva(corrente); // la mappa è cresciuta: i nomi nuovi devono restare
                return new SessioneAnonimizzazione(script, risultato, testo, controllo, corrente.Profilo.Id);
            });
            Anonimizzato = sessione;
            // Solo gli script: la legenda cita /* c001 */ come esempio.
            _ultimoTesto[corrente.Profilo.Id] = string.Join('\n', sessione.Risultato.Script.Select(x => x.Testo));
        }
        finally
        {
            Occupato = false;
            _una.Release();
            Cambiato?.Invoke();
        }
    }

    // --- Ripristina ---

    public async Task RipristinaAsync()
    {
        var corrente = Corrente ?? throw new InvalidOperationException("Nessun profilo scelto.");
        if (string.IsNullOrWhiteSpace(RispostaIa)) return;
        var risposta = RispostaIa;

        await _una.WaitAsync();
        try
        {
            Occupato = true;
            Cambiato?.Invoke();
            var inviato = _ultimoTesto.GetValueOrDefault(corrente.Profilo.Id, "");
            var risultato = await Task.Run(() => new DeAnonimizzatore(corrente.Mappa).DeAnonimizza(risposta, inviato));
            Ripristinato = new SessioneRipristino(risposta, risultato, corrente.Profilo.Id);
        }
        finally
        {
            Occupato = false;
            _una.Release();
            Cambiato?.Invoke();
        }
    }

    // --- file ---

    private async Task SalvaFileAsync(ProfiloSalvato profilo)
    {
        await _una.WaitAsync();
        try
        {
            await Task.Run(() => _archivio.Salva(profilo));
        }
        finally
        {
            _una.Release();
        }
    }

    private Guid? LeggiProfiloCorrente()
    {
        try
        {
            if (!File.Exists(_fileImpostazioni)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(_fileImpostazioni));
            return doc.RootElement.TryGetProperty("profiloCorrente", out var v) && Guid.TryParse(v.GetString(), out var id) ? id : null;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return null; // le impostazioni non sono essenziali: si riparte dal primo profilo
        }
    }

    private void ScriviProfiloCorrente(Guid? id)
    {
        try
        {
            Directory.CreateDirectory(opzioni.CartellaDati);
            File.WriteAllText(_fileImpostazioni, JsonSerializer.Serialize(new { profiloCorrente = id }));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // non è grave: alla prossima apertura si parte dal primo profilo
        }
    }
}
