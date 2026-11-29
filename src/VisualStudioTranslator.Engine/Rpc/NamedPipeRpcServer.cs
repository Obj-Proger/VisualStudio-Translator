using System.IO.Pipes;
using System.Security.Principal;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StreamJsonRpc;
using VisualStudioTranslator.Core.Rpc;
using VisualStudioTranslator.Engine.Lifecycle;

namespace VisualStudioTranslator.Engine.Rpc;

/// <summary>
/// Hosts <see cref="ITranslatorService"/> on a named pipe restricted to the current
/// Windows user, accepting connections from one or more Vsix clients for as long as
/// the Engine process is running. Each connection is reported to <see cref="ClientTracker"/>,
/// which is what lets the Engine notice when the last client has gone.
/// </summary>
internal sealed class NamedPipeRpcServer : BackgroundService
{
    private readonly ITranslatorService _service;
    private readonly ClientTracker _clients;
    private readonly ILogger<NamedPipeRpcServer> _logger;
    private readonly string _pipeName;

    /// <summary>Listens on <see cref="PipeName"/>, the pipe the extension connects to.</summary>
    public NamedPipeRpcServer(ITranslatorService service, ClientTracker clients, ILogger<NamedPipeRpcServer> logger)
        : this(service, clients, logger, PipeName)
    {
    }

    /// <summary>
    /// Listens on a pipe of its own: for tests, which must never reach the Engine the user's Visual Studio is
    /// running, and act on their real models.
    /// </summary>
    internal NamedPipeRpcServer(
        ITranslatorService service, ClientTracker clients, ILogger<NamedPipeRpcServer> logger, string pipeName)
    {
        _service = service;
        _clients = clients;
        _logger = logger;
        _pipeName = pipeName;
    }

    /// <summary>
    /// The name of the pipe this Engine build listens on. Scoped to the current user and
    /// the wire protocol's major version, so an incompatible or stale Engine never
    /// intercepts a connection meant for another one.
    /// </summary>
    public static string PipeName { get; } = BuildPipeName();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.ListeningOnPipe(_pipeName);

        while (!stoppingToken.IsCancellationRequested)
        {
            NamedPipeServerStream pipe = CreatePipe();

            try
            {
                await pipe.WaitForConnectionAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                pipe.Dispose();
                break;
            }

            _ = HandleConnectionAsync(pipe, stoppingToken);
        }
    }

    private async Task HandleConnectionAsync(NamedPipeServerStream pipe, CancellationToken stoppingToken)
    {
        _clients.ClientConnected();

        try
        {
            using (pipe)
            using (JsonRpc jsonRpc = new(pipe, pipe))
            {
                jsonRpc.AddLocalRpcTarget(_service);
                jsonRpc.StartListening();

                try
                {
                    await jsonRpc.Completion.WaitAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // The Engine is shutting down; the pipe is disposed by the using block above.
                }
                catch (Exception ex)
                {
                    _logger.ClientConnectionEndedUnexpectedly(_pipeName, ex);
                }
            }
        }
        finally
        {
            _clients.ClientDisconnected();
        }
    }

    private NamedPipeServerStream CreatePipe() =>
        new(
            _pipeName,
            PipeDirection.InOut,
            NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    private static string BuildPipeName()
    {
        string? userSid = WindowsIdentity.GetCurrent().User?.Value;
        return PipeNaming.GetPipeName(userSid ?? "unknown");
    }
}