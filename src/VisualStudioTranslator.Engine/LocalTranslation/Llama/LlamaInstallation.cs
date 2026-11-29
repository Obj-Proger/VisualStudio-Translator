using VisualStudioTranslator.Core.Rpc;

namespace VisualStudioTranslator.Engine.LocalTranslation.Llama;

/// <summary>
/// Where the server and the model live on this machine, and whether they are there. Everything is under one
/// folder of the user's local application data:
/// <code>
/// llama\runtime\&lt;build&gt;\llama-server.exe   the server and its libraries, one folder per build and backend
/// llama\models\&lt;model&gt;.gguf               the model
/// llama\models\&lt;model&gt;.mtp.gguf           its draft model, if it has one
/// llama\downloads\                         archives while they download
/// </code>
/// <para>
/// The model is the one the user chose and can change while the Engine runs (see <see cref="UseModel"/>); the
/// server stays the same.
/// </para>
/// </summary>
/// <param name="models">The models the user can choose between; the catalogue's when not given.</param>
internal sealed class LlamaInstallation(
    string root, RuntimePackage runtime, ModelPackage model, IReadOnlyList<ModelPackage>? models = null)
{
    private ModelPackage _model = model;
    /// <summary>Folders that begin like this are a build being unpacked, not a build.</summary>
    public const string InstallingPrefix = ".installing-";

    public static string DefaultRoot { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "VisualStudioTranslator",
        "llama");

    public string Root => root;

    public RuntimePackage Runtime => runtime;

    /// <summary>How much memory this machine has, as the choice of model goes by.</summary>
    public static long MachineMemory => GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;

    public ModelPackage Model => Volatile.Read(ref _model);

    public string RuntimesDirectory => Path.Combine(root, "runtime");

    public string RuntimeDirectory => Path.Combine(RuntimesDirectory, runtime.Folder);

    public string ServerPath => Path.Combine(RuntimeDirectory, LlamaCatalog.ServerFileName);

    /// <summary>
    /// The environment variable that points the server at a model file of the developer's own instead of the
    /// catalogue's, to compare models; nothing is downloaded for it. Translations are cached by the model file's name
    /// and size, so each model's stay apart.
    /// </summary>
    public const string ModelOverrideVariable = "VST_LLAMA_MODEL";

    public string ModelPath => OwnModel ?? CatalogModelPath;

    /// <summary>
    /// Where the model's draft model goes, or <see langword="null"/> when it has none or when the model is the
    /// developer's own (<see cref="ModelOverrideVariable"/>): a draft model for that is theirs to put beside it.
    /// </summary>
    public string? DraftPath =>
        OwnModel is null && Model.Draft is not null ? LlamaCatalog.DraftPathFor(CatalogModelPath) : null;

    public string DownloadsDirectory => Path.Combine(root, "downloads");

    /// <summary>Where a graphics card that failed with the installed server is remembered (see <see cref="GpuVerdict"/>).</summary>
    public string GpuVerdictPath => Path.Combine(root, "gpu-unusable.txt");

    /// <summary>Where the order of the machine's graphics cards is remembered (see <see cref="GpuRanking"/>).</summary>
    public string GpuRankingPath => Path.Combine(root, "gpu-ranking.txt");

    // The server is unpacked into a folder of its own and moved into place whole, and the model and its draft model
    // get their final names only once verified, so a file being there means the whole of it is.
    public bool IsRuntimeInstalled => File.Exists(ServerPath);

    /// <summary>
    /// Whether the model is there, with its draft model if it has one. Translating needs only the model; the draft
    /// model makes it faster.
    /// </summary>
    public bool IsModelInstalled => File.Exists(ModelPath) && (DraftPath is not { } draft || File.Exists(draft));

    public bool IsInstalled => IsRuntimeInstalled && IsModelInstalled;

    /// <summary>The installation for this machine: the default folder, and the model its memory suits.</summary>
    public static LlamaInstallation ForThisMachine() => new(
        DefaultRoot,
        LlamaCatalog.Runtime,
        LlamaCatalog.ChooseModel(LocalModelChoice.Automatic, MachineMemory));

    /// <summary>
    /// Makes another of the catalogue's models the one this installation is about: what is installed, what there
    /// is to download, and what the server loads. The file of the model before stays on disk, so going back to it
    /// costs no download.
    /// </summary>
    public void UseModel(ModelPackage chosen) => Volatile.Write(ref _model, chosen);

    /// <summary>
    /// The files of the other models the user can choose, and of their draft models, that are on disk though nothing
    /// uses them: what was downloaded for a model chosen before. Only those files, never anything else in the folder,
    /// and none while the developer's own model is in use (<see cref="ModelOverrideVariable"/>).
    /// </summary>
    public IReadOnlyList<string> UnusedModelFiles()
    {
        if (OwnModel is not null)
        {
            return [];
        }

        List<string> files = [];

        foreach (ModelPackage other in models ?? LlamaCatalog.Models)
        {
            if (string.Equals(other.FileName, Model.FileName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string path = Path.Combine(root, "models", other.FileName);
            string[] candidates = [path, LlamaCatalog.DraftPathFor(path)];

            foreach (string file in candidates)
            {
                if (File.Exists(file))
                {
                    files.Add(file);
                }
            }
        }

        return files;
    }

    private string CatalogModelPath => Path.Combine(root, "models", Model.FileName);

    private static string? OwnModel =>
        Environment.GetEnvironmentVariable(ModelOverrideVariable) is { Length: > 0 } custom && File.Exists(custom)
            ? custom
            : null;
}