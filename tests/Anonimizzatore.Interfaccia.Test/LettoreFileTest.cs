using System.Text;
using Anonimizzatore.Interfaccia.Servizi;

namespace Anonimizzatore.Interfaccia.Test;

public class LettoreFileTest
{
    private const string Testo = "<a b=\"città\"/>";

    public static TheoryData<byte[]> Codifiche => new()
    {
        new UTF8Encoding(false).GetBytes(Testo),
        (byte[])[.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(Testo)],
        Encoding.Unicode.GetBytes(Testo),
        (byte[])[.. Encoding.Unicode.Preamble, .. Encoding.Unicode.GetBytes(Testo)],
        (byte[])[.. Encoding.BigEndianUnicode.Preamble, .. Encoding.BigEndianUnicode.GetBytes(Testo)],
        Encoding.Latin1.GetBytes(Testo),
    };

    [Theory]
    [MemberData(nameof(Codifiche))]
    public void Riconosce_la_codifica(byte[] dati) => Assert.Equal(Testo, LettoreFile.Decodifica(dati));

    [Fact]
    public void Un_file_binario_non_si_apre() => Assert.Null(LettoreFile.Decodifica([0x50, 0x4B, 3, 4, 0, 0, 0, 8]));

    [Fact]
    public void Un_file_vuoto_e_un_testo_vuoto() => Assert.Equal("", LettoreFile.Decodifica([]));
}
