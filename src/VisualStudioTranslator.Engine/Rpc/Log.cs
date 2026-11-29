using Microsoft.Extensions.Logging;
using VisualStudioTranslator.Core.Languages;
using VisualStudioTranslator.Core.Rpc;

namespace VisualStudioTranslator.Engine.Rpc;

/// <summary>
/// Source-generated log messages for the RPC layer. Defined as extension methods so the
/// message templates are compiled once and their arguments are evaluated only when the
/// corresponding log level is enabled.
/// </summary>
internal static partial class Log
{
    [LoggerMessage(Level = LogLevel.Information, Message = "Handshake from {ProductName} {VisualStudioVersion}, extension {ExtensionVersion}, protocol {ProtocolMajor}.{ProtocolMinor}.")]
    public static partial void Handshake(
        this ILogger logger,
        string productName,
        string visualStudioVersion,
        string extensionVersion,
        int protocolMajor,
        int protocolMinor);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Client protocol major version {ClientMajor} is incompatible with this Engine's major version {ServiceMajor}.")]
    public static partial void IncompatibleClientProtocol(this ILogger logger, int clientMajor, int serviceMajor);

    [LoggerMessage(Level = LogLevel.Information, Message = "Listening on named pipe '{PipeName}'.")]
    public static partial void ListeningOnPipe(this ILogger logger, string pipeName);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A client connection on '{PipeName}' ended unexpectedly.")]
    public static partial void ClientConnectionEndedUnexpectedly(this ILogger logger, string pipeName, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "No registered provider can translate {LanguagePair}.")]
    public static partial void NoProviderAvailable(this ILogger logger, LanguagePair languagePair);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Translated documentation: {Segments} segments, {Cached} cached, {Translated} translated, {Unchanged} unchanged.")]
    public static partial void DocumentationTranslated(this ILogger logger, int segments, int cached, int translated, int unchanged);

    // Debug: the extension asks every second while a model downloads, which can take hours.
    [LoggerMessage(Level = LogLevel.Debug, Message = "Model status asked for {LanguagePair}: {State}.")]
    public static partial void ModelStatusAnswered(this ILogger logger, LanguagePair languagePair, ModelInstallState state);

    [LoggerMessage(Level = LogLevel.Information, Message = "Installing the model for {LanguagePair} was requested: {State}.")]
    public static partial void ModelInstallRequested(this ILogger logger, LanguagePair languagePair, ModelInstallState state);

    [LoggerMessage(Level = LogLevel.Information, Message = "Removing the models no longer used was requested: {Bytes} bytes freed.")]
    public static partial void UnusedModelsRemoved(this ILogger logger, long bytes);
}