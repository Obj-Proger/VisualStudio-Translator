using AwesomeAssertions;
using VisualStudioTranslator.Core.Rpc;
using VisualStudioTranslator.Engine.LocalTranslation.Downloads;
using VisualStudioTranslator.Engine.LocalTranslation.Llama;
using Xunit;

namespace VisualStudioTranslator.Engine.Tests.LocalTranslation.Llama;

public sealed class LlamaCatalogTests
{
    private const long GiB = 1024L * 1024 * 1024;

    public static TheoryData<string> Files => ["runtime", "quality", "light", "quality draft", "light draft"];

    public static TheoryData<string> Models => ["quality", "light"];

    private static ModelPackage Model(string name) => name == "quality" ? LlamaCatalog.Quality : LlamaCatalog.Light;

    private static DownloadSource Source(string name) => name switch
    {
        "runtime" => LlamaCatalog.Runtime.Source,
        "quality draft" => LlamaCatalog.Quality.Draft!,
        "light draft" => LlamaCatalog.Light.Draft!,
        _ => Model(name).Source,
    };

    [Theory]
    [MemberData(nameof(Files))]
    public void Entry_IsAnHttpsAddressWithASizeAndAFullChecksum(string name)
    {
        DownloadSource source = Source(name);

        source.Url.Scheme.Should().Be(Uri.UriSchemeHttps);
        source.Size.Should().BePositive();
        source.Sha256.Should().MatchRegex("^[0-9a-f]{64}$");
    }

    [Fact]
    public void Runtime_AddressEndsInTheArchiveName()
    {
        LlamaCatalog.Runtime.Source.Url.AbsolutePath.Should().EndWith("/" + LlamaCatalog.Runtime.ArchiveName);
    }

    [Theory]
    [MemberData(nameof(Models))]
    public void Model_AddressEndsInTheFileName(string name)
    {
        Model(name).Source.Url.AbsolutePath.Should().EndWith("/" + Model(name).FileName);
    }

    [Theory]
    [InlineData("quality")]
    [InlineData("light")]
    [InlineData("quality draft")]
    [InlineData("light draft")]
    public void Model_IsPinnedToARevisionNotToWhateverIsLatest(string name)
    {
        Source(name).Url.AbsolutePath.Should().MatchRegex("/resolve/[0-9a-f]{40}/");
    }

    [Theory]
    [MemberData(nameof(Models))]
    public void Model_HasADraftModelMadeForIt(string name)
    {
        // "E4B" or "E2B", from "gemma-4-E4B-it.Q4_K_M.gguf": a draft model guesses for one size of Gemma 4 and is
        // no use to another.
        string size = Model(name).FileName.Split('-')[2];

        size.Should().MatchRegex("^E[0-9]B$");
        Path.GetFileName(Model(name).Draft!.Url.AbsolutePath).Should().Contain("-" + size + "-");
    }

    [Fact]
    public void DraftPathFor_IsBesideTheModel()
    {
        string model = Path.Combine("models", "gemma-4-E4B-it.Q4_K_M.gguf");

        LlamaCatalog.DraftPathFor(model).Should().Be(Path.Combine("models", "gemma-4-E4B-it.Q4_K_M.mtp.gguf"));
    }

    [Fact]
    public void Runtime_IsPinnedToItsBuild()
    {
        LlamaCatalog.Runtime.Source.Url.AbsolutePath.Should().Contain("/download/" + LlamaCatalog.Runtime.Build + "/")
            .And.Contain(LlamaCatalog.Runtime.Backend);
    }

    [Theory]
    [InlineData(8)]
    [InlineData(12)]
    public void ChooseModel_LittleMemory_IsTheLightModel(int gigabytes)
    {
        LlamaCatalog.ChooseModel(gigabytes * GiB).Should().BeSameAs(LlamaCatalog.Light);
    }

    [Fact]
    public void ChooseModel_MachineSoldWith16Gigabytes_IsTheQualityModel()
    {
        // What such a machine reports once the graphics and firmware have taken their share.
        LlamaCatalog.ChooseModel((long)(15.3 * GiB)).Should().BeSameAs(LlamaCatalog.Quality);
    }

    [Fact]
    public void ChooseModel_MemoryNotKnown_IsTheLightModel()
    {
        LlamaCatalog.ChooseModel(0).Should().BeSameAs(LlamaCatalog.Light);
    }

    [Theory]
    [InlineData(LocalModelChoice.Quality, 8)]
    [InlineData(LocalModelChoice.Light, 64)]
    public void ChooseModel_UsersChoice_WinsOverTheMemory(LocalModelChoice choice, int gigabytes)
    {
        ModelPackage expected = choice == LocalModelChoice.Quality ? LlamaCatalog.Quality : LlamaCatalog.Light;

        LlamaCatalog.ChooseModel(choice, gigabytes * GiB).Should().BeSameAs(expected);
    }

    [Fact]
    public void ChooseModel_Automatic_GoesByTheMemory()
    {
        LlamaCatalog.ChooseModel(LocalModelChoice.Automatic, 8 * GiB).Should().BeSameAs(LlamaCatalog.Light);
        LlamaCatalog.ChooseModel(LocalModelChoice.Automatic, 32 * GiB).Should().BeSameAs(LlamaCatalog.Quality);
    }

    [Fact]
    public void ChooseModel_ChoiceFromANewerExtension_GoesByTheMemory()
    {
        LlamaCatalog.ChooseModel((LocalModelChoice)42, 8 * GiB).Should().BeSameAs(LlamaCatalog.Light);
    }
}