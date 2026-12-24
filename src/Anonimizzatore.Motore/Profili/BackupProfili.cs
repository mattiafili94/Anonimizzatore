using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Anonimizzatore.Motore.Profili;

/// <summary>Il backup non si può aprire: il messaggio è pronto per l'utente.</summary>
public sealed class BackupNonLeggibileException(string messaggio, Exception? causa = null) : Exception(messaggio, causa);

/// <summary>
/// Backup dei profili in un solo file protetto da password, da riaprire su un altro PC (i profili nella cartella dei dati sono
/// legati all'utente di Windows, questo no).
/// <para>
/// Formato: intestazione in chiaro (firma, iterazioni, sale, nonce), poi i profili cifrati con AES-256-GCM. La chiave si ricava dalla
/// password con PBKDF2-SHA256. AES-GCM autentica anche l'intestazione: un file modificato non si apre.
/// </para>
/// </summary>
public static class BackupProfili
{
    public const string Estensione = ".anonbackup";

    /// <summary>Il file contiene i nomi veri e può finire su una chiavetta o in un cloud: una password corta si indovina.</summary>
    public const int LunghezzaMinimaPassword = 12;

    private const int Iterazioni = 600_000;
    private const int MassimoIterazioni = 10_000_000; // un file rovinato non deve bloccare l'app per ore
    private const int LunghezzaSale = 16;
    private const int LunghezzaNonce = 12;
    private const int LunghezzaTag = 16;

    private static ReadOnlySpan<byte> Firma => "ANONBAK1"u8;
    private static int LunghezzaIntestazione => Firma.Length + sizeof(int) + LunghezzaSale + LunghezzaNonce;

    public static byte[] Crea(IEnumerable<ProfiloSalvato> profili, string password)
    {
        ArgumentNullException.ThrowIfNull(profili);
        if (password.Length < LunghezzaMinimaPassword)
            throw new ArgumentException($"La password deve avere almeno {LunghezzaMinimaPassword} caratteri.", nameof(password));

        var dati = JsonSerializer.SerializeToUtf8Bytes(
            profili.Select(ArchivioProfili.InFile).ToList(), ArchivioProfili.OpzioniJson);

        var file = new byte[LunghezzaIntestazione + LunghezzaTag + dati.Length];
        var intestazione = file.AsSpan(0, LunghezzaIntestazione);
        Firma.CopyTo(intestazione);
        BinaryPrimitives.WriteInt32LittleEndian(intestazione[Firma.Length..], Iterazioni);
        RandomNumberGenerator.Fill(intestazione[(Firma.Length + sizeof(int))..]); // sale e nonce

        using var aes = Cifrario(intestazione, Iterazioni, password);
        aes.Encrypt(Nonce(intestazione), dati, file.AsSpan(LunghezzaIntestazione + LunghezzaTag),
            file.AsSpan(LunghezzaIntestazione, LunghezzaTag), intestazione);
        CryptographicOperations.ZeroMemory(dati);
        return file;
    }

    /// <exception cref="BackupNonLeggibileException">Non è un backup, la password è sbagliata o il file è danneggiato.</exception>
    public static IReadOnlyList<ProfiloSalvato> Leggi(byte[] file, string password)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(password);

        if (file.Length < LunghezzaIntestazione + LunghezzaTag || !file.AsSpan().StartsWith(Firma))
            throw new BackupNonLeggibileException("Questo file non è un backup dell'Anonimizzatore.");

        var intestazione = file.AsSpan(0, LunghezzaIntestazione);
        var iterazioni = BinaryPrimitives.ReadInt32LittleEndian(intestazione[Firma.Length..]);
        if (iterazioni is < 1 or > MassimoIterazioni) throw new BackupNonLeggibileException("Il file di backup è danneggiato.");

        var dati = new byte[file.Length - LunghezzaIntestazione - LunghezzaTag];
        try
        {
            using var aes = Cifrario(intestazione, iterazioni, password);
            aes.Decrypt(Nonce(intestazione), file.AsSpan(LunghezzaIntestazione + LunghezzaTag),
                file.AsSpan(LunghezzaIntestazione, LunghezzaTag), dati, intestazione);
            var profili = JsonSerializer.Deserialize<List<ArchivioProfili.FileProfilo>>(dati, ArchivioProfili.OpzioniJson) ?? [];
            return [.. profili.Select(ArchivioProfili.DaFile)];
        }
        catch (CryptographicException e)
        {
            throw new BackupNonLeggibileException("La password è sbagliata, oppure il file è danneggiato.", e);
        }
        catch (Exception e) when (e is JsonException or InvalidDataException)
        {
            throw new BackupNonLeggibileException("Il backup è stato creato con una versione diversa dell'app: aggiorna l'app e riprova.", e);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(dati);
        }
    }

    private static ReadOnlySpan<byte> Nonce(ReadOnlySpan<byte> intestazione) => intestazione[^LunghezzaNonce..];

    private static AesGcm Cifrario(ReadOnlySpan<byte> intestazione, int iterazioni, string password)
    {
        // Forma normalizzata: la stessa "è" si può scrivere in due modi, a seconda della tastiera.
        var chiave = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password.Normalize(NormalizationForm.FormC)),
            intestazione.Slice(Firma.Length + sizeof(int), LunghezzaSale), iterazioni, HashAlgorithmName.SHA256, 32);
        try
        {
            return new AesGcm(chiave, LunghezzaTag);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(chiave);
        }
    }
}
