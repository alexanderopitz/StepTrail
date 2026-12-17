using System.IO.Pipes;
using System.Text;

namespace StepTrail.Services;

/// <summary>
/// Sorgt dafür, dass StepTrail pro Benutzersitzung nur einmal läuft (globale Hotkeys und Maus-Hook
/// gibt es nur einmal). Eine zweite Instanz reicht ihre Kommandozeile (z. B. eine .stepguide-Datei)
/// über eine Named Pipe an die erste weiter und beendet sich.
/// Die Pipe ist mit <see cref="PipeOptions.CurrentUserOnly"/> auf den eigenen Benutzer beschränkt.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    /// <summary>Gleicher Name wie AppMutex im Installer – so erkennt das Setup eine laufende App.</summary>
    public const string MutexName = "StepTrail.SingleInstance";

    private const int MaxMessageLength = 32 * 1024;
    private static readonly string PipeName = $"StepTrail.{Environment.UserName}.{System.Diagnostics.Process.GetCurrentProcess().SessionId}";

    private readonly Mutex _mutex;
    private readonly CancellationTokenSource _cts = new();

    public SingleInstance()
    {
        _mutex = new Mutex(initiallyOwned: true, MutexName, out bool createdNew);
        IsFirstInstance = createdNew;
    }

    public bool IsFirstInstance { get; }

    /// <summary>Übergibt den Pfad (oder leer = nur nach vorn holen) an die laufende Instanz.</summary>
    public static bool SendToFirstInstance(string? argument)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(3000);
            using var writer = new StreamWriter(client, new UTF8Encoding(false));
            writer.Write(argument ?? string.Empty);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("Übergabe an laufende Instanz fehlgeschlagen", ex);
            return false;
        }
    }

    /// <summary>Nimmt Nachrichten weiterer Instanzen entgegen (Rückruf auf einem Hintergrund-Thread).</summary>
    public void Listen(Action<string> onMessage)
    {
        var token = _cts.Token;
        Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await using var server = new NamedPipeServerStream(PipeName, PipeDirection.In, 1,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await server.WaitForConnectionAsync(token).ConfigureAwait(false);

                    var buffer = new char[MaxMessageLength];
                    using var reader = new StreamReader(server, Encoding.UTF8);
                    int length = await reader.ReadBlockAsync(buffer, token).ConfigureAwait(false);
                    onMessage(new string(buffer, 0, length).Trim());
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    Log.Error("Fehler beim Empfang von einer zweiten Instanz", ex);
                    await Task.Delay(500, CancellationToken.None).ConfigureAwait(false);
                }
            }
        }, token);
    }

    public void Dispose()
    {
        _cts.Cancel();
        if (IsFirstInstance)
        {
            try { _mutex.ReleaseMutex(); } catch (ApplicationException) { /* bereits freigegeben */ }
        }
        _mutex.Dispose();
    }
}
