using System.IO.Pipes;
using System.Text;

namespace StepTrail.Services;

/// <summary>
/// Makes sure StepTrail runs only once per user session (global hotkeys and the mouse hook
/// exist only once). A second instance passes its command line (e.g. a .stepguide file)
/// to the first one via a named pipe and exits.
/// The pipe is restricted to the current user with <see cref="PipeOptions.CurrentUserOnly"/>.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    /// <summary>Same name as AppMutex in the installer – that's how setup detects a running app.</summary>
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

    /// <summary>Passes the path (or empty = just bring to front) to the running instance.</summary>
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
            Log.Error("Handing over to the running instance failed", ex);
            return false;
        }
    }

    /// <summary>Receives messages from further instances (callback on a background thread).</summary>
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
                    Log.Error("Error while receiving from a second instance", ex);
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
