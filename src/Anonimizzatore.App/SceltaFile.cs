using System.Windows;
using System.Windows.Threading;
using Anonimizzatore.Interfaccia.Servizi;
using Microsoft.Win32;

namespace Anonimizzatore.App;

/// <summary>Le finestre di Windows per scegliere un file.</summary>
internal sealed class SceltaFile(Window finestra) : ISceltaFile
{
    public Task<string?> DoveSalvareAsync(string nomeProposto, string estensione, string descrizione) =>
        MostraAsync(new SaveFileDialog { FileName = nomeProposto, DefaultExt = estensione, Filter = Filtro(estensione, descrizione) });

    public Task<string?> QualeAprireAsync(string estensione, string descrizione) =>
        MostraAsync(new OpenFileDialog { DefaultExt = estensione, Filter = Filtro(estensione, descrizione) });

    private static string Filtro(string estensione, string descrizione) => $"{descrizione} (*{estensione})|*{estensione}|Tutti i file (*.*)|*.*";

    // La finestra si apre dopo che WebView2 ha finito di gestire il clic: aprirla durante un suo evento lo bloccherebbe.
    private async Task<string?> MostraAsync(FileDialog dialogo) =>
        await finestra.Dispatcher.InvokeAsync(() => dialogo.ShowDialog(finestra) == true ? dialogo.FileName : null, DispatcherPriority.Background);
}
