using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using VisualStudioTranslator.Core.Languages;
using VisualStudioTranslator.Core.Rpc;
using VisualStudioTranslator.Engine.LocalTranslation.Downloads;
using VisualStudioTranslator.Engine.LocalTranslation.Llama;
using Xunit;

namespace VisualStudioTranslator.Engine.Tests.LocalTranslation.Llama;

// The installer with the real downloader; only the network is a stand-in, serving small files in place of the
// real ones.
public sealed class LlamaInstallerTests : IDisposable
{
    private static readonly LanguagePair EnglishToRussian = LanguagePair.Create("en", "ru")!;
    private static readonly Uri RuntimeAddress = new("https://github.example/llama-b1-bin-win-cpu-x64.zip");
    private static readonly Uri ModelAddress = new("https://models.example/model.gguf");
    private static readonly Uri OtherModelAddress = new("https://models.example/other.gguf");
    private static readonly Uri DraftAddress = new("https://models.example/mtp-model.gguf");

    private readonly string _root = Path.Combine(Path.GetTempPath(), "vst-llama-install-" + Path.GetRandomFileName());
    private readonly byte[] _model = Encoding.UTF8.GetBytes("a model of a few bytes");
    private readonly byte[] _otherModel = Encoding.UTF8.GetBytes("another model, a little longer than the first");
    private readonly byte[] _draft = Encoding.UTF8.GetBytes("its draft model");
    private readonly FakeNetwork _network = new();
    private readonly HttpClient _http;
    private long? _freeSpace;
    private byte[] _archive;

    public LlamaInstallerTests()
    {
        _archive = Archive(("llama-server.exe", "server"), ("llama.dll", "library"));
        _http = new HttpClient(_network) { Timeout = Timeout.InfiniteTimeSpan };
    }

    public void Dispose()
    {
        // Disposes the fake network with it.
        _http.Dispose();

        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static byte[] Archive(params (string Name, string Content)[] entries)
    {
        using MemoryStream stream = new();

        using (ZipArchive zip = new(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach ((string name, string content) in entries)
            {
                using StreamWriter writer = new(zip.CreateEntry(name).Open());
                writer.Write(content);
            }
        }

        return stream.ToArray();
    }

    private static DownloadSource SourceOf(Uri address, byte[] content) =>
        new(address, content.Length, Convert.ToHexStringLower(SHA256.HashData(content)));

    private LlamaInstallation Installation(string? modelChecksum = null)
    {
        _network.Files[RuntimeAddress] = _archive;
        _network.Files[ModelAddress] = _model;

        DownloadSource model = SourceOf(ModelAddress, _model);

        return new LlamaInstallation(
            _root,
            new RuntimePackage("b1", "cpu", "llama-b1-bin-win-cpu-x64.zip", SourceOf(RuntimeAddress, _archive)),
            new ModelPackage("Test model", "model.gguf", modelChecksum is null ? model : model with { Sha256 = modelChecksum }),
            // The two the user can choose between, as the catalogue's are; only their file names matter here.
            models: [new ModelPackage("Test model", "model.gguf", model), OtherModelPackage()]);
    }

    // The same, with a model that has a draft model.
    private LlamaInstallation InstallationWithDraft()
    {
        LlamaInstallation installation = Installation();
        _network.Files[DraftAddress] = _draft;
        installation.UseModel(installation.Model with { Draft = SourceOf(DraftAddress, _draft) });

        return installation;
    }

    private ModelPackage OtherModel()
    {
        _network.Files[OtherModelAddress] = _otherModel;
        return OtherModelPackage();
    }

    private ModelPackage OtherModelPackage() => new("Other model", "other.gguf", SourceOf(OtherModelAddress, _otherModel));

    // Installs the first model, then the other one, as a user who changed their mind in the settings does.
    private async Task<LlamaInstallation> BothInstalledAsync(LlamaInstaller installer, LlamaInstallation installation)
    {
        await installer.StartInstallAsync(EnglishToRussian, Token);
        (await FinishedAsync(installer)).State.Should().Be(ModelInstallState.Installed);
        installation.UseModel(OtherModel());
        await installer.StartInstallAsync(EnglishToRussian, Token);
        (await FinishedAsync(installer)).State.Should().Be(ModelInstallState.Installed);

        return installation;
    }

    private LlamaInstaller Installer(LlamaInstallation installation) => new(
        new FileDownloader(_http, freeSpace: _ => _freeSpace),
        installation,
        NullLogger<LlamaInstaller>.Instance);

    private static async Task<ModelInstallStatus> FinishedAsync(LlamaInstaller installer)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(30);
        ModelInstallStatus status = await installer.GetStatusAsync(EnglishToRussian, Token);

        while (status.State == ModelInstallState.Installing && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10, Token);
            status = await installer.GetStatusAsync(EnglishToRussian, Token);
        }

        return status;
    }

    private static void InstallRuntimeByHand(LlamaInstallation installation)
    {
        Directory.CreateDirectory(installation.RuntimeDirectory);
        File.WriteAllText(installation.ServerPath, "server");
    }

    [Fact]
    public async Task GetStatusAsync_NothingInstalled_SaysHowMuchThereIsToDownloadWithoutDownloading()
    {
        LlamaInstallation installation = Installation();
        using LlamaInstaller installer = Installer(installation);

        ModelInstallStatus status = await installer.GetStatusAsync(EnglishToRussian, Token);

        status.State.Should().Be(ModelInstallState.NotInstalled);
        status.TotalBytes.Should().Be(_archive.Length + _model.Length);
        status.SourceHosts.Should().Equal(ModelAddress.Host, RuntimeAddress.Host);
        status.RuntimeOnly.Should().BeFalse();
        _network.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task GetStatusAsync_OnlyTheServerMissing_SaysSoAndNamesOnlyWhereItComesFrom()
    {
        LlamaInstallation installation = InstallationWithDraft();
        Directory.CreateDirectory(Path.GetDirectoryName(installation.ModelPath)!);
        File.WriteAllBytes(installation.ModelPath, _model);
        File.WriteAllBytes(installation.DraftPath!, _draft);
        using LlamaInstaller installer = Installer(installation);

        ModelInstallStatus status = await installer.GetStatusAsync(EnglishToRussian, Token);

        status.State.Should().Be(ModelInstallState.NotInstalled);
        status.RuntimeOnly.Should().BeTrue();
        status.TotalBytes.Should().Be(_archive.Length);
        status.SourceHosts.Should().Equal(RuntimeAddress.Host);
    }

    [Fact]
    public async Task GetStatusAsync_OnlyTheModelMissing_NamesOnlyWhereItComesFrom()
    {
        LlamaInstallation installation = Installation();
        InstallRuntimeByHand(installation);
        using LlamaInstaller installer = Installer(installation);

        ModelInstallStatus status = await installer.GetStatusAsync(EnglishToRussian, Token);

        status.RuntimeOnly.Should().BeFalse();
        status.SourceHosts.Should().Equal(ModelAddress.Host);
    }

    [Fact]
    public async Task StartInstallAsync_InstallsTheServerAndTheModel()
    {
        LlamaInstallation installation = Installation();
        using LlamaInstaller installer = Installer(installation);

        await installer.StartInstallAsync(EnglishToRussian, Token);
        ModelInstallStatus status = await FinishedAsync(installer);

        status.State.Should().Be(ModelInstallState.Installed);
        File.ReadAllText(installation.ServerPath).Should().Be("server");
        File.ReadAllText(Path.Combine(installation.RuntimeDirectory, "llama.dll")).Should().Be("library");
        File.ReadAllBytes(installation.ModelPath).Should().Equal(_model);
        installation.IsInstalled.Should().BeTrue();
    }

    [Fact]
    public async Task StartInstallAsync_LeavesNoArchiveOrUnpackingFolderBehind()
    {
        LlamaInstallation installation = Installation();
        using LlamaInstaller installer = Installer(installation);

        await installer.StartInstallAsync(EnglishToRussian, Token);
        await FinishedAsync(installer);

        Directory.EnumerateFiles(installation.DownloadsDirectory).Should().BeEmpty();
        Directory.EnumerateDirectories(installation.RuntimesDirectory).Should().Equal(installation.RuntimeDirectory);
    }

    [Fact]
    public async Task StartInstallAsync_ReportsProgressWhileDownloading()
    {
        LlamaInstallation installation = Installation();
        using LlamaInstaller installer = Installer(installation);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _network.Hold[ModelAddress] = release.Task;

        await installer.StartInstallAsync(EnglishToRussian, Token);
        await _network.Arrived(ModelAddress).WaitAsync(Token);
        ModelInstallStatus during = await installer.GetStatusAsync(EnglishToRussian, Token);
        release.SetResult();
        await FinishedAsync(installer);

        during.State.Should().Be(ModelInstallState.Installing);
        during.TotalBytes.Should().Be(_archive.Length + _model.Length);
        during.DoneBytes.Should().Be(_archive.Length);
    }

    [Fact]
    public async Task StartInstallAsync_CalledAgainWhileRunning_JoinsTheRunningInstallation()
    {
        LlamaInstallation installation = Installation();
        using LlamaInstaller installer = Installer(installation);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _network.Hold[ModelAddress] = release.Task;

        await installer.StartInstallAsync(EnglishToRussian, Token);
        await _network.Arrived(ModelAddress).WaitAsync(Token);
        ModelInstallStatus second = await installer.StartInstallAsync(LanguagePair.Create("en", "de")!, Token);
        release.SetResult();
        await FinishedAsync(installer);

        second.State.Should().Be(ModelInstallState.Installing);
        _network.Requests.Should().Equal(RuntimeAddress, ModelAddress);
    }

    [Fact]
    public async Task StartInstallAsync_ServerAlreadyInstalled_DownloadsOnlyTheModel()
    {
        LlamaInstallation installation = Installation();
        InstallRuntimeByHand(installation);
        using LlamaInstaller installer = Installer(installation);

        (await installer.GetStatusAsync(EnglishToRussian, Token)).TotalBytes.Should().Be(_model.Length);

        await installer.StartInstallAsync(EnglishToRussian, Token);

        (await FinishedAsync(installer)).State.Should().Be(ModelInstallState.Installed);
        _network.Requests.Should().Equal(ModelAddress);
    }

    [Fact]
    public async Task GetStatusAsync_ModelWithADraftModel_CountsItInTheDownload()
    {
        LlamaInstallation installation = InstallationWithDraft();
        using LlamaInstaller installer = Installer(installation);

        ModelInstallStatus status = await installer.GetStatusAsync(EnglishToRussian, Token);

        status.TotalBytes.Should().Be(_archive.Length + _model.Length + _draft.Length);
    }

    [Fact]
    public async Task StartInstallAsync_ModelWithADraftModel_InstallsItBesideTheModel()
    {
        LlamaInstallation installation = InstallationWithDraft();
        using LlamaInstaller installer = Installer(installation);

        await installer.StartInstallAsync(EnglishToRussian, Token);
        ModelInstallStatus status = await FinishedAsync(installer);

        status.State.Should().Be(ModelInstallState.Installed);
        _network.Requests.Should().Equal(RuntimeAddress, ModelAddress, DraftAddress);
        installation.DraftPath.Should().Be(LlamaCatalog.DraftPathFor(installation.ModelPath));
        File.ReadAllBytes(installation.DraftPath!).Should().Equal(_draft);
    }

    [Fact]
    public async Task StartInstallAsync_DraftModelDownloading_CountsTheModelAsDone()
    {
        LlamaInstallation installation = InstallationWithDraft();
        using LlamaInstaller installer = Installer(installation);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _network.Hold[DraftAddress] = release.Task;

        await installer.StartInstallAsync(EnglishToRussian, Token);
        await _network.Arrived(DraftAddress).WaitAsync(Token);
        ModelInstallStatus during = await installer.GetStatusAsync(EnglishToRussian, Token);
        release.SetResult();
        await FinishedAsync(installer);

        during.State.Should().Be(ModelInstallState.Installing);
        during.TotalBytes.Should().Be(_archive.Length + _model.Length + _draft.Length);
        during.DoneBytes.Should().Be(_archive.Length + _model.Length);
    }

    [Fact]
    public async Task StartInstallAsync_ModelThereButNotItsDraftModel_DownloadsOnlyTheDraftModel()
    {
        LlamaInstallation installation = InstallationWithDraft();
        InstallRuntimeByHand(installation);
        Directory.CreateDirectory(Path.GetDirectoryName(installation.ModelPath)!);
        File.WriteAllBytes(installation.ModelPath, _model);
        using LlamaInstaller installer = Installer(installation);

        installation.IsInstalled.Should().BeFalse();
        (await installer.GetStatusAsync(EnglishToRussian, Token)).TotalBytes.Should().Be(_draft.Length);

        await installer.StartInstallAsync(EnglishToRussian, Token);

        (await FinishedAsync(installer)).State.Should().Be(ModelInstallState.Installed);
        _network.Requests.Should().Equal(DraftAddress);
    }

    [Fact]
    public async Task StartInstallAsync_EverythingInstalled_SaysSoWithoutDownloading()
    {
        LlamaInstallation installation = Installation();
        InstallRuntimeByHand(installation);
        Directory.CreateDirectory(Path.GetDirectoryName(installation.ModelPath)!);
        File.WriteAllBytes(installation.ModelPath, _model);
        using LlamaInstaller installer = Installer(installation);

        ModelInstallStatus status = await installer.StartInstallAsync(EnglishToRussian, Token);

        status.State.Should().Be(ModelInstallState.Installed);
        _network.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task StartInstallAsync_ModelFailsVerification_KeepsTheServerAndRetriesOnlyTheModel()
    {
        using (LlamaInstaller failing = Installer(Installation(modelChecksum: new string('0', 64))))
        {
            await failing.StartInstallAsync(EnglishToRussian, Token);
            ModelInstallStatus failed = await FinishedAsync(failing);

            failed.State.Should().Be(ModelInstallState.Failed);
            failed.Detail.Should().Contain("verification");
        }

        LlamaInstallation installation = Installation();
        installation.IsRuntimeInstalled.Should().BeTrue();
        using LlamaInstaller installer = Installer(installation);

        await installer.StartInstallAsync(EnglishToRussian, Token);

        (await FinishedAsync(installer)).State.Should().Be(ModelInstallState.Installed);
        _network.Requests.Should().Equal(RuntimeAddress, ModelAddress, ModelAddress);
    }

    [Fact]
    public async Task GetStatusAsync_AnotherModelChosen_IsAboutThatModel()
    {
        LlamaInstallation installation = Installation();
        using LlamaInstaller installer = Installer(installation);
        await installer.StartInstallAsync(EnglishToRussian, Token);
        await FinishedAsync(installer);

        installation.UseModel(OtherModel());
        ModelInstallStatus status = await installer.GetStatusAsync(EnglishToRussian, Token);

        status.State.Should().Be(ModelInstallState.NotInstalled);
        status.TotalBytes.Should().Be(_otherModel.Length);
    }

    [Fact]
    public async Task GetStatusAsync_OnlyTheModelChosen_HasNothingUnused()
    {
        LlamaInstallation installation = Installation();
        using LlamaInstaller installer = Installer(installation);
        await installer.StartInstallAsync(EnglishToRussian, Token);

        ModelInstallStatus status = await FinishedAsync(installer);

        status.State.Should().Be(ModelInstallState.Installed);
        status.UnusedBytes.Should().Be(0);
    }

    [Fact]
    public async Task GetStatusAsync_ModelChosenBeforeStillOnDisk_SaysHowMuchItTakesUp()
    {
        LlamaInstallation installation = Installation();
        using LlamaInstaller installer = Installer(installation);
        string firstModel = installation.ModelPath;
        await BothInstalledAsync(installer, installation);
        File.WriteAllBytes(LlamaCatalog.DraftPathFor(firstModel), _draft);

        ModelInstallStatus status = await installer.GetStatusAsync(EnglishToRussian, Token);

        status.State.Should().Be(ModelInstallState.Installed);
        status.UnusedBytes.Should().Be(_model.Length + _draft.Length);
    }

    [Fact]
    public async Task RemoveUnusedModelsAsync_DeletesTheModelChosenBeforeAndItsDraftOnly()
    {
        LlamaInstallation installation = Installation();
        using LlamaInstaller installer = Installer(installation);
        string firstModel = installation.ModelPath;
        await BothInstalledAsync(installer, installation);
        string firstDraft = LlamaCatalog.DraftPathFor(firstModel);
        File.WriteAllBytes(firstDraft, _draft);
        string stranger = Path.Combine(Path.GetDirectoryName(firstModel)!, "mine.gguf");
        File.WriteAllText(stranger, "a model of the user's own");

        long freed = await installer.RemoveUnusedModelsAsync(Token);

        freed.Should().Be(_model.Length + _draft.Length);
        File.Exists(firstModel).Should().BeFalse();
        File.Exists(firstDraft).Should().BeFalse();
        File.ReadAllBytes(installation.ModelPath).Should().Equal(_otherModel);
        File.Exists(stranger).Should().BeTrue();
        (await installer.GetStatusAsync(EnglishToRussian, Token)).UnusedBytes.Should().Be(0);
    }

    [Fact]
    public async Task RemoveUnusedModelsAsync_NothingUnused_FreesNothing()
    {
        LlamaInstallation installation = Installation();
        using LlamaInstaller installer = Installer(installation);
        await installer.StartInstallAsync(EnglishToRussian, Token);
        await FinishedAsync(installer);

        (await installer.RemoveUnusedModelsAsync(Token)).Should().Be(0);
        File.Exists(installation.ModelPath).Should().BeTrue();
    }

    [Fact]
    public async Task RemoveUnusedModelsAsync_WhileInstalling_DeletesNothing()
    {
        LlamaInstallation installation = Installation();
        using LlamaInstaller installer = Installer(installation);
        string firstModel = installation.ModelPath;
        await installer.StartInstallAsync(EnglishToRussian, Token);
        await FinishedAsync(installer);
        installation.UseModel(OtherModel());
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _network.Hold[OtherModelAddress] = release.Task;
        await installer.StartInstallAsync(EnglishToRussian, Token);
        await _network.Arrived(OtherModelAddress).WaitAsync(Token);

        long freed = await installer.RemoveUnusedModelsAsync(Token);
        release.SetResult();
        await FinishedAsync(installer);

        freed.Should().Be(0);
        File.Exists(firstModel).Should().BeTrue();
    }

    [Fact]
    public async Task GetStatusAsync_FailureOfTheModelChosenBefore_IsNotReportedForTheOneChosenNow()
    {
        LlamaInstallation installation = Installation(modelChecksum: new string('0', 64));
        using LlamaInstaller installer = Installer(installation);
        await installer.StartInstallAsync(EnglishToRussian, Token);
        (await FinishedAsync(installer)).State.Should().Be(ModelInstallState.Failed);

        installation.UseModel(OtherModel());

        (await installer.GetStatusAsync(EnglishToRussian, Token)).State.Should().Be(ModelInstallState.NotInstalled);
    }

    [Fact]
    public async Task StartInstallAsync_ModelChosenMeanwhile_FinishesTheOneItStartedWithAndKeepsBoth()
    {
        LlamaInstallation installation = Installation();
        using LlamaInstaller installer = Installer(installation);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _network.Hold[ModelAddress] = release.Task;
        string firstModel = installation.ModelPath;

        await installer.StartInstallAsync(EnglishToRussian, Token);
        await _network.Arrived(ModelAddress).WaitAsync(Token);
        installation.UseModel(OtherModel());
        release.SetResult();
        await FinishedAsync(installer);
        await installer.StartInstallAsync(EnglishToRussian, Token);
        ModelInstallStatus status = await FinishedAsync(installer);

        status.State.Should().Be(ModelInstallState.Installed);
        File.ReadAllBytes(firstModel).Should().Equal(_model);
        File.ReadAllBytes(installation.ModelPath).Should().Equal(_otherModel);
        _network.Requests.Should().Equal(RuntimeAddress, ModelAddress, OtherModelAddress);
    }

    [Fact]
    public async Task StartInstallAsync_ArchiveWithAPathInIt_IsRefusedAndNothingLandsOutsideTheFolder()
    {
        _archive = Archive(("llama-server.exe", "server"), ("../escaped.dll", "library"));
        LlamaInstallation installation = Installation();
        using LlamaInstaller installer = Installer(installation);

        await installer.StartInstallAsync(EnglishToRussian, Token);
        ModelInstallStatus status = await FinishedAsync(installer);

        status.State.Should().Be(ModelInstallState.Failed);
        installation.IsRuntimeInstalled.Should().BeFalse();
        File.Exists(Path.Combine(installation.RuntimesDirectory, "escaped.dll")).Should().BeFalse();
        Directory.EnumerateDirectories(installation.RuntimesDirectory).Should().BeEmpty();
    }

    [Fact]
    public async Task StartInstallAsync_ArchiveWithoutTheServer_IsRefused()
    {
        _archive = Archive(("llama.dll", "library"));
        LlamaInstallation installation = Installation();
        using LlamaInstaller installer = Installer(installation);

        await installer.StartInstallAsync(EnglishToRussian, Token);

        (await FinishedAsync(installer)).State.Should().Be(ModelInstallState.Failed);
        installation.IsRuntimeInstalled.Should().BeFalse();
    }

    [Fact]
    public async Task StartInstallAsync_DownloadFails_SaysToCheckTheConnection()
    {
        LlamaInstallation installation = Installation();
        _network.Files.Remove(ModelAddress);
        using LlamaInstaller installer = Installer(installation);

        await installer.StartInstallAsync(EnglishToRussian, Token);
        ModelInstallStatus status = await FinishedAsync(installer);

        status.State.Should().Be(ModelInstallState.Failed);
        status.Detail.Should().Contain("network");
    }

    [Fact]
    public async Task StartInstallAsync_DiskTooFull_SaysSo()
    {
        _freeSpace = 0;
        LlamaInstallation installation = Installation();
        using LlamaInstaller installer = Installer(installation);

        await installer.StartInstallAsync(EnglishToRussian, Token);
        ModelInstallStatus status = await FinishedAsync(installer);

        status.State.Should().Be(ModelInstallState.Failed);
        status.Detail.Should().Contain("disk space");
        _network.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task StartInstallAsync_RemovesBuildsLeftFromBefore()
    {
        LlamaInstallation installation = Installation();
        string older = Path.Combine(installation.RuntimesDirectory, "b0");
        Directory.CreateDirectory(older);
        File.WriteAllText(Path.Combine(older, "llama-server.exe"), "older server");
        using LlamaInstaller installer = Installer(installation);

        await installer.StartInstallAsync(EnglishToRussian, Token);
        await FinishedAsync(installer);

        Directory.Exists(older).Should().BeFalse();
    }

    [Fact]
    public async Task GetStatusAsync_AfterAFailure_SaysWhy()
    {
        LlamaInstallation installation = Installation(modelChecksum: new string('0', 64));
        using LlamaInstaller installer = Installer(installation);

        await installer.StartInstallAsync(EnglishToRussian, Token);
        await FinishedAsync(installer);

        ModelInstallStatus status = await installer.GetStatusAsync(EnglishToRussian, Token);

        status.State.Should().Be(ModelInstallState.Failed);
        status.Detail.Should().NotBeNullOrEmpty();
    }

    // Serves whole files by address and remembers which were asked for.
    private sealed class FakeNetwork : HttpMessageHandler
    {
        private readonly Lock _gate = new();
        private readonly List<Uri> _requests = [];
        private readonly Dictionary<Uri, TaskCompletionSource> _arrived = [];

        public Dictionary<Uri, byte[]> Files { get; } = [];

        /// <summary>Requests for these addresses wait for the task before they are answered.</summary>
        public Dictionary<Uri, Task> Hold { get; } = [];

        public IReadOnlyList<Uri> Requests
        {
            get
            {
                lock (_gate)
                {
                    return [.. _requests];
                }
            }
        }

        public Task Arrived(Uri address) => Signal(address).Task;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Uri address = request.RequestUri!;

            lock (_gate)
            {
                _requests.Add(address);
            }

            Signal(address).TrySetResult();

            if (Hold.TryGetValue(address, out Task? hold))
            {
                await hold.WaitAsync(cancellationToken);
            }

            if (!Files.TryGetValue(address, out byte[]? content))
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(content) };
        }

        private TaskCompletionSource Signal(Uri address)
        {
            lock (_gate)
            {
                if (!_arrived.TryGetValue(address, out TaskCompletionSource? signal))
                {
                    signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    _arrived[address] = signal;
                }

                return signal;
            }
        }
    }
}