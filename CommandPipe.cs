using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace HdrToggle;

/// <summary>What a command-line command prints and returns.</summary>
internal sealed record CommandResult(int ExitCode, string Output = "", string Error = "");

/// <summary>
/// HdrToggle.exe --only &lt;name|id&gt;: include one saved monitor and leave out the others. Runs in the tray app when
/// it's running (see <see cref="CommandPipe"/>), so only one process writes settings.json, and in the command-line
/// process otherwise.
/// </summary>
internal static class IncludeOnlyCommand
{
    public const string Name = "only";

    /// <param name="save">Saves <paramref name="settings"/>; returns null, or a message if it couldn't.</param>
    public static CommandResult Run(AppSettings settings, string query, Func<string?> save)
    {
        if (settings.ProtectExistingFile)
            return new(1, Error: $"{AppSettings.FilePath} couldn't be read, so it wasn't changed. See the log.");

        var matches = settings.MatchSaved(query);
        if (matches.Count != 1)
        {
            string why = matches.Count == 0
                ? $"No saved monitor matches \"{query}\"."
                : $"\"{query}\" matches more than one saved monitor. Use its id.";
            string saved = settings.Monitors.Count == 0
                ? "  (none yet)"
                : string.Join(Environment.NewLine, settings.Monitors.Select(kv => $"  {kv.Value.FriendlyName}  ({kv.Key})"));
            return new(1, Error: $"{why} Saved monitors:{Environment.NewLine}{saved}");
        }

        string id = matches[0];
        string name = settings.Monitors[id].FriendlyName;
        if (!settings.IncludeOnly(id)) return new(0, $"Included: {name} (no change)");
        if (save() is { } problem) return new(1, Error: problem);
        Log.Write($"Command line: included only {name}.");
        return new(0, $"Included: {name}");
    }
}

/// <summary>
/// A named pipe the tray app listens on, so a command-line copy of the exe can hand it a command instead of writing
/// settings.json behind its back (the tray app saves its in-memory settings on every change). One request per
/// connection: a command and its argument, answered with a <see cref="CommandResult"/>. Only the current user in the
/// current session can connect.
/// </summary>
internal sealed class CommandPipe : IDisposable
{
    private const int MaxMessageBytes = 64 * 1024;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(5);

    private static string PipeName { get; } =
        $"HDRToggle.{WindowsIdentity.GetCurrent().User}.{Process.GetCurrentProcess().SessionId}";

    private readonly SynchronizationContext _ui;
    private readonly Func<string, string, CommandResult> _handle;
    private readonly CancellationTokenSource _stop = new();

    /// <param name="handle">Runs each command on <paramref name="ui"/>'s thread.</param>
    public CommandPipe(SynchronizationContext ui, Func<string, string, CommandResult> handle)
    {
        _ui = ui;
        _handle = handle;
        _ = Task.Run(ListenAsync);
    }

    public void Dispose() => _stop.Cancel();

    private async Task ListenAsync()
    {
        var token = _stop.Token;
        while (!token.IsCancellationRequested)
        {
            try
            {
                await using var pipe = CreateServer();
                await pipe.WaitForConnectionAsync(token);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(RequestTimeout);

                var request = await ReadAsync(pipe, timeout.Token);
                var result = request.Length == 2
                    ? await OnUiThread(request[0], request[1]).WaitAsync(timeout.Token)
                    : new CommandResult(2, Error: "HDR Toggle didn't understand the request.");
                await WriteAsync(pipe, [result.ExitCode.ToString(), result.Output, result.Error], timeout.Token);

                // Closing now could drop the answer before the client reads it; wait for the client to hang up.
                try { while (await pipe.ReadAsync(new byte[1], timeout.Token) > 0) { } } catch (IOException) { }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                Log.Write($"Command pipe: {ex.Message}");
                // Don't spin if the pipe can't be created, e.g. another process already holds the name.
                try { await Task.Delay(1000, token); } catch (OperationCanceledException) { return; }
            }
        }
    }

    private static NamedPipeServerStream CreateServer()
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        // FirstPipeInstance: fail rather than share the name with a pipe some other process made first.
        return NamedPipeServerStreamAcl.Create(PipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 0, 0, security);
    }

    private Task<CommandResult> OnUiThread(string command, string argument)
    {
        var done = new TaskCompletionSource<CommandResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ui.Post(_ =>
        {
            try { done.SetResult(_handle(command, argument)); }
            catch (Exception ex)
            {
                Log.Write($"Command \"{command}\" failed: {ex}");
                done.SetResult(new CommandResult(1, Error: ex.Message));
            }
        }, null);
        return done.Task;
    }

    /// <summary>Sends a command to the running tray app and waits up to 5 seconds for its answer.</summary>
    public static CommandResult Send(string command, string argument)
    {
        using var timeout = new CancellationTokenSource(RequestTimeout);
        using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            // No synchronization context in command-line mode, so blocking on these can't deadlock.
            pipe.ConnectAsync(timeout.Token).GetAwaiter().GetResult();
            WriteAsync(pipe, [command, argument], timeout.Token).GetAwaiter().GetResult();
            var reply = ReadAsync(pipe, timeout.Token).GetAwaiter().GetResult();
            if (reply.Length != 3 || !int.TryParse(reply[0], out int code))
                return new(1, Error: "HDR Toggle sent an answer this version doesn't understand.");
            return new(code, reply[1], reply[2]);
        }
        catch (OperationCanceledException)
        {
            return new(1, Error: $"HDR Toggle is running but didn't answer within {RequestTimeout.TotalSeconds:0} seconds.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return new(1, Error: $"Couldn't reach the running HDR Toggle: {ex.Message}");
        }
    }

    // A message is a 4-byte little-endian length, then UTF-8 text with the parts separated by NUL.

    private static async Task WriteAsync(PipeStream pipe, string[] parts, CancellationToken token)
    {
        byte[] body = Encoding.UTF8.GetBytes(string.Join('\0', parts));
        byte[] message = new byte[4 + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(message, body.Length);
        body.CopyTo(message, 4);
        await pipe.WriteAsync(message, token);
        await pipe.FlushAsync(token);
    }

    private static async Task<string[]> ReadAsync(PipeStream pipe, CancellationToken token)
    {
        byte[] header = new byte[4];
        await pipe.ReadExactlyAsync(header, token);
        int length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length is < 0 or > MaxMessageBytes) throw new InvalidDataException($"Message of {length} bytes.");
        byte[] body = new byte[length];
        await pipe.ReadExactlyAsync(body, token);
        return Encoding.UTF8.GetString(body).Split('\0');
    }
}
