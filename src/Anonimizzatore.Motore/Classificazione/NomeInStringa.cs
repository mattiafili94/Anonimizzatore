using System.Text.RegularExpressions;
using Anonimizzatore.Motore.Mappa;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Anonimizzatore.Motore.Classificazione;

/// <summary>Una parte di un nome scritto dentro una stringa: come compare nel testo e, se è un nome, che cosa rappresenta.</summary>
/// <param name="Testo">Il testo della parte, con le sue parentesi; vuoto per lo schema omesso di <c>Vendite..Ordini</c>.</param>
/// <param name="Nome">Il nome con il suo ruolo, o <c>null</c> se la parte è vuota.</param>
public sealed record ParteDiNome(string Testo, NomeTrovato? Nome);

/// <summary>
/// Un nome di oggetto, anche a più parti, che occupa tutta una stringa: <c>OBJECT_ID('Vendite.dbo.Ordini')</c>,
/// <c>sp_rename 'dbo.Ordini'</c>. Ogni parte si decide e si sostituisce da sola, come in uno script.
/// </summary>
/// <param name="IndiceToken">Posizione del letterale stringa.</param>
public sealed partial record NomeInStringa(int IndiceToken, IReadOnlyList<ParteDiNome> Parti)
{
    // [nome con spazi], "nome" oppure un nome nudo (nelle stringhe può avere spazi: sp_help 'Righe ordine').
    private const string Parte = @"\[(?:[^\]]|\]\])+\]|""(?:[^""]|"""")+""|[^.\[\]""]+";

    [GeneratedRegex(@"^(?<p>" + Parte + @")(?:\.(?<p>" + Parte + @"|)){0,3}$")]
    private static partial Regex Forma();

    /// <summary>Le parti (con le parentesi) del nome, o <c>null</c> se la stringa non ha la forma di un nome.</summary>
    public static IReadOnlyList<string>? Dividi(string contenuto)
    {
        if (contenuto.Contains("$(", StringComparison.Ordinal)) return null;
        var m = Forma().Match(contenuto);
        if (!m.Success) return null;
        List<string> parti = [.. m.Groups["p"].Captures.Select(c => c.Value)];
        return parti[^1].Trim().Length == 0 ? null : parti;
    }

    public static QuoteType Apici(string parte) =>
        parte.StartsWith('[') ? QuoteType.SquareBracket : parte.StartsWith('"') ? QuoteType.DoubleQuote : QuoteType.NotQuoted;
}
