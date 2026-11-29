namespace VisualStudioTranslator.Core.Rpc;

/// <summary>
/// Where installing a language model for one direction stands. Sent as a number, so values are
/// never renumbered or reused: add new ones at the end.
/// </summary>
public enum ModelInstallState
{
    /// <summary>A model for this direction is installed and ready.</summary>
    Installed = 0,

    /// <summary>
    /// No model is installed. Nothing has been looked up on the network: this answer costs
    /// nothing and sends nothing, so it can be asked for before the user has agreed to anything.
    /// </summary>
    NotInstalled = 1,

    /// <summary>The model server has no model for this direction.</summary>
    Unavailable = 2,

    /// <summary>A model is being downloaded and installed right now.</summary>
    Installing = 3,

    /// <summary>The last attempt failed; <see cref="ModelInstallStatus.Detail"/> says why. Starting again retries.</summary>
    Failed = 4,

    /// <summary>The model server could not be reached, so it is not known whether a model exists.</summary>
    RegistryUnreachable = 5,
}

public sealed record ModelInstallStatus
{
    public required ModelInstallState State { get; init; }

    /// <summary>
    /// The size of the download in bytes: what there is to download before it starts, so the user can be told,
    /// and the whole of it while installing. 0 when not known.
    /// </summary>
    public long TotalBytes { get; init; }

    /// <summary>How much of it has arrived.</summary>
    public long DoneBytes { get; init; }

    /// <summary>
    /// The hosts the download would come from, one for each place there is something to fetch from. Present before
    /// anything is downloaded, so the user can be told where from before they agree; the client joins them in its own
    /// language.
    /// </summary>
    public IReadOnlyList<string> SourceHosts { get; init; } = [];

    /// <summary>
    /// The model is there and only the program that runs it is missing, as after that program has been removed or
    /// changed with an update. The user is then not asked about a language model they already have.
    /// </summary>
    public bool RuntimeOnly { get; init; }

    /// <summary>
    /// With <see cref="ModelInstallState.Installed"/>: how much of the disk models chosen before still take up, which
    /// nothing uses now. 0 when there are none. Added in protocol version 1.5.
    /// </summary>
    public long UnusedBytes { get; init; }

    /// <summary>A short, user-facing reason for <see cref="ModelInstallState.Failed"/> and the other unsuccessful states. Never contains any of the user's text.</summary>
    public string? Detail { get; init; }
}