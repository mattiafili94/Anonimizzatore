using System.Text;

namespace Anonimizzatore.Interfaccia.Servizi;

/// <summary>
/// Trasforma i byte di un file scelto dall'utente in testo. SSMS salva script e piani in UTF-8 o in UTF-16, con o senza l'indicazione
/// iniziale (BOM); i vecchi script sono nella codifica di Windows.
/// </summary>
public static class LettoreFile
{
    /// <summary>Oltre questa dimensione l'editor e l'IA non servono più a niente.</summary>
    public const int DimensioneMassima = 20 * 1024 * 1024;

    /// <summary>I tipi di file proposti dalla finestra di Windows.</summary>
    public const string Estensioni = ".sql,.sqlplan,.xdl,.xml,.txt";

    /// <summary>Il testo del file, o <c>null</c> se non è un file di testo.</summary>
    public static string? Decodifica(byte[] dati)
    {
        ArgumentNullException.ThrowIfNull(dati);
        var testo = (dati switch
        {
            [0xEF, 0xBB, 0xBF, ..] => Encoding.UTF8.GetString(dati, 3, dati.Length - 3),
            [0xFF, 0xFE, ..] => Encoding.Unicode.GetString(dati, 2, dati.Length - 2),
            [0xFE, 0xFF, ..] => Encoding.BigEndianUnicode.GetString(dati, 2, dati.Length - 2),
            // UTF-16 senza indicazione: uno script inizia con una lettera o con "<", quindi un byte su due è zero.
            [not 0, 0, not 0, 0, ..] => Encoding.Unicode.GetString(dati),
            [0, not 0, 0, not 0, ..] => Encoding.BigEndianUnicode.GetString(dati),
            _ => Utf8OWindows(dati),
        });
        return testo.Contains('\0') ? null : testo;
    }

    private static string Utf8OWindows(byte[] dati)
    {
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(dati);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(dati);
        }
    }
}
