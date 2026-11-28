using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using VisualStudioTranslator.Core.Caching;
using VisualStudioTranslator.Core.Documentation;
using VisualStudioTranslator.Core.Languages;
using VisualStudioTranslator.Core.Providers.Abstractions;
using VisualStudioTranslator.Core.Quality;
using VisualStudioTranslator.Engine.Caching;
using VisualStudioTranslator.Engine.Translation;
using Xunit;

namespace VisualStudioTranslator.Engine.Tests.Translation;

public sealed class TranslationOrchestratorTests
{
    private const string Returns = "Returns the number of items.";
    private const string Gets = "Gets the current value.";
    private const string Sets = "Sets the new name.";
    private const string Creates = "Creates a new instance.";
    private const string Removes = "Removes the item from the list.";

    // Every translation here has to pass the real validator for a Russian target, so each is
    // written with the right script, a plausible length, matching punctuation and no
    // placeholder lost.
    private static readonly Dictionary<string, string> Translations = new()
    {
        [Returns] = "Возвращает количество элементов.",
        [Gets] = "Получает текущее значение.",
        [Sets] = "Задаёт новое имя.",
        [Creates] = "Создаёт новый экземпляр.",
        [Removes] = "Удаляет элемент из списка.",
        ["Returns the number of items in ⟦0⟧."] = "Возвращает количество элементов в ⟦0⟧.",
        ["Gets the ⟦0⟧ instance now."] = "Получает ⟦0⟧ экземпляр сейчас.",
        ["Removes the ⟦0⟧ item from the list."] = "Удаляет элемент ⟦0⟧ ] из списка.",
    };

    // Left in English, which the validator turns down for a Russian target.
    private static readonly Dictionary<string, string> Rejected = new() { [Returns] = "Returns the number of items." };

    private static readonly LanguagePair EnglishToRussian = LanguagePair.Create("en", "ru")!;

    private static TranslationOrchestrator Orchestrator(ITranslationCache cache, RejectedTranslations? rejections = null) =>
        new(cache, rejections ?? new RejectedTranslations(new FakeTimeProvider()), NullLogger<TranslationOrchestrator>.Instance);

    private static readonly LanguagePair AnyToRussian = LanguagePair.Create(LanguageTag.Undetermined, "ru")!;

    private static TranslationRequest Request(DocumentModel document, LanguagePair? languages = null) =>
        new() { Document = document, Languages = languages ?? EnglishToRussian };

    // One summary paragraph per sentence, so every sentence is its own segment.
    private static DocumentModel Doc(params string[] sentences) => new()
    {
        Summary = new Section
        {
            Blocks = [.. sentences.Select(sentence => (Block)new Paragraph { Inlines = [new TextRun { Text = sentence }] })],
        },
    };

    // The text of each segment with every non-text inline dropped, which is enough to see what
    // was translated and what was left alone.
    private static List<string> Texts(DocumentModel document) =>
        [.. DocumentSegmenter.Segment(document)
            .Select(segment => string.Concat(segment.Inlines.OfType<TextRun>().Select(run => run.Text)))];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TranslateAsync_TranslatesEverySegmentInOneBatch()
    {
        FakeProvider provider = new(Translations);

        TranslationResult result = await Orchestrator(new MemoryTranslationCache())
            .TranslateAsync(Request(Doc(Returns, Gets)), provider, Token);

        Texts(result.Document).Should().Equal("Возвращает количество элементов.", "Получает текущее значение.");
        result.TranslatedCount.Should().Be(2);
        result.CachedCount.Should().Be(0);
        result.UnchangedCount.Should().Be(0);
        provider.Calls.Should().ContainSingle().Which.Should().Equal(Returns, Gets);
    }

    [Fact]
    public async Task TranslateAsync_SecondRun_IsServedFromTheCache()
    {
        FakeProvider provider = new(Translations);
        TranslationOrchestrator orchestrator = Orchestrator(new MemoryTranslationCache());
        TranslationRequest request = Request(Doc(Returns, Gets));

        await orchestrator.TranslateAsync(request, provider, Token);
        TranslationResult second = await orchestrator.TranslateAsync(request, provider, Token);

        provider.Calls.Should().ContainSingle();
        second.CachedCount.Should().Be(2);
        second.TranslatedCount.Should().Be(0);
        Texts(second.Document).Should().Equal("Возвращает количество элементов.", "Получает текущее значение.");
    }

    [Fact]
    public async Task TranslateAsync_IdenticalSegments_AreTranslatedOnce()
    {
        FakeProvider provider = new(Translations);

        TranslationResult result = await Orchestrator(new MemoryTranslationCache())
            .TranslateAsync(Request(Doc(Returns, Returns)), provider, Token);

        provider.Calls.Should().ContainSingle().Which.Should().Equal(Returns);
        result.TranslatedCount.Should().Be(2);
        Texts(result.Document).Should().Equal("Возвращает количество элементов.", "Возвращает количество элементов.");
    }

    [Fact]
    public async Task TranslateAsync_CodeSpan_IsRestoredIntoTheTranslation()
    {
        DocumentModel document = new()
        {
            Summary = new Section
            {
                Blocks =
                [
                    new Paragraph
                    {
                        Inlines =
                        [
                            new TextRun { Text = "Returns the number of items in " },
                            new CodeSpan { Text = "List<T>" },
                            new TextRun { Text = "." },
                        ],
                    },
                ],
            },
        };

        TranslationResult result = await Orchestrator(new MemoryTranslationCache())
            .TranslateAsync(Request(document), new FakeProvider(Translations), Token);

        Segment translated = DocumentSegmenter.Segment(result.Document).Single();
        translated.Inlines.OfType<CodeSpan>().Single().Text.Should().Be("List<T>");
        Texts(result.Document).Single().Should().Be("Возвращает количество элементов в .");
    }

    [Fact]
    public async Task TranslateAsync_CodeSpan_IsSentWithTheCodeItStandsFor()
    {
        DocumentModel document = new()
        {
            Summary = new Section
            {
                Blocks =
                [
                    new Paragraph
                    {
                        Inlines =
                        [
                            new TextRun { Text = "Returns the number of items in " },
                            new CodeSpan { Text = "List<T>" },
                            new TextRun { Text = "." },
                        ],
                    },
                ],
            },
        };
        FakeProvider provider = new(Translations);

        await Orchestrator(new MemoryTranslationCache()).TranslateAsync(Request(document), provider, Token);

        SourceText sent = provider.Sent.Single().Single();
        sent.Codes.Should().ContainSingle().Which.Should().Be(new KeyValuePair<int, string>(0, "List<T>"));
        sent.Context.Should().BeNull();
    }

    [Fact]
    public async Task TranslateAsync_Segments_AreSentWithTheParagraphsAroundThem()
    {
        FakeProvider provider = new(Translations);

        await Orchestrator(new MemoryTranslationCache()).TranslateAsync(Request(Doc(Returns, Gets, Sets)), provider, Token);

        IReadOnlyList<SourceText> sent = provider.Sent.Single();
        sent[0].Context.Should().Be(Gets);
        sent[1].Context.Should().Be(Returns + "\n\n" + Sets);
        sent[2].Context.Should().Be(Gets);
    }

    [Fact]
    public async Task TranslateAsync_StrayBracketAfterAPlaceholder_IsRemovedBeforeTheTranslationIsUsed()
    {
        DocumentModel document = new()
        {
            Summary = new Section
            {
                Blocks =
                [
                    new Paragraph
                    {
                        Inlines =
                        [
                            new TextRun { Text = "Removes the " },
                            new CodeSpan { Text = "x" },
                            new TextRun { Text = " item from the list." },
                        ],
                    },
                ],
            },
        };

        TranslationResult result = await Orchestrator(new MemoryTranslationCache())
            .TranslateAsync(Request(document), new FakeProvider(Translations), Token);

        // Without the cleanup this would read "Удаляет элемент " + " ] из списка.".
        Texts(result.Document).Single().Should().Be("Удаляет элемент  из списка.");
    }

    // "Gets the <c>provider</c> of the better provider.": the code and the word share a name.
    private static DocumentModel CodeAndWordAlike() => new()
    {
        Summary = new Section
        {
            Blocks =
            [
                new Paragraph
                {
                    Inlines =
                    [
                        new TextRun { Text = "Gets the " },
                        new CodeSpan { Text = "provider" },
                        new TextRun { Text = " of the better provider." },
                    ],
                },
            ],
        },
    };

    private const string CodeAndWordAlikeText = "Gets the ⟦0⟧ of the better provider.";

    [Fact]
    public async Task TranslateAsync_TagWrittenTwiceWithTheCodeKnown_IsAskedForAgainWithoutTheCode()
    {
        FakeProvider provider = new(new Dictionary<string, string> { [CodeAndWordAlikeText] = "Получает ⟦0⟧ лучшего поставщика." })
        {
            WithCodes = new Dictionary<string, string> { [CodeAndWordAlikeText] = "Получает ⟦0⟧ лучшего ⟦0⟧." },
        };

        TranslationResult result = await Orchestrator(new MemoryTranslationCache())
            .TranslateAsync(Request(CodeAndWordAlike()), provider, Token);

        Texts(result.Document).Single().Should().Be("Получает  лучшего поставщика.");
        provider.Sent.Should().HaveCount(2);
        provider.Sent[0].Single().Codes.Should().ContainKey(0);
        provider.Sent[1].Single().Codes.Should().BeEmpty();
    }

    [Fact]
    public async Task TranslateAsync_TagWrittenTwiceAgain_IsRejectedAfterOneMoreTry()
    {
        FakeProvider provider = new(new Dictionary<string, string> { [CodeAndWordAlikeText] = "Получает ⟦0⟧ лучшего ⟦0⟧." });
        TranslationOrchestrator orchestrator = Orchestrator(new MemoryTranslationCache());

        TranslationResult first = await orchestrator.TranslateAsync(Request(CodeAndWordAlike()), provider, Token);
        await orchestrator.TranslateAsync(Request(CodeAndWordAlike()), provider, Token);

        first.TranslatedCount.Should().Be(0);
        provider.Calls.Should().HaveCount(2);
    }

    [Fact]
    public async Task TranslateAsync_TranslationBegunInLowerCase_IsUsedAndCachedWithTheCapital()
    {
        FakeProvider provider = new(new Dictionary<string, string> { [Gets] = "получает текущее значение." });
        TranslationOrchestrator orchestrator = Orchestrator(new MemoryTranslationCache());

        TranslationResult first = await orchestrator.TranslateAsync(Request(Doc(Gets)), provider, Token);
        TranslationResult again = await orchestrator.TranslateAsync(Request(Doc(Gets)), provider, Token);

        Texts(first.Document).Single().Should().Be("Получает текущее значение.");
        Texts(again.Document).Single().Should().Be("Получает текущее значение.");
        provider.Calls.Should().ContainSingle();
    }

    [Fact]
    public async Task TranslateAsync_GlossaryTerm_IsKeptAndPartOfTheCacheKey()
    {
        FakeProvider provider = new(Translations);
        MemoryTranslationCache cache = new();
        TranslationOrchestrator orchestrator = Orchestrator(cache);
        DocumentModel document = Doc("Gets the Roslyn instance now.");

        Glossary keepRoslyn = new() { Entries = [Keep("Roslyn")] };
        Glossary keepMore = new() { Entries = [Keep("Roslyn"), Keep("Unrelated")] };

        TranslationResult first = await orchestrator.TranslateAsync(
            Request(document) with { Glossary = keepRoslyn }, provider, Token);

        // Same protected text, different glossary: it must not be served from the cache.
        await orchestrator.TranslateAsync(Request(document) with { Glossary = keepMore }, provider, Token);

        Texts(first.Document).Single().Should().Be("Получает Roslyn экземпляр сейчас.");
        provider.Calls.Should().HaveCount(2);
    }

    [Fact]
    public async Task TranslateAsync_SegmentsWithoutLetters_AreNotSent()
    {
        DocumentModel document = new()
        {
            Summary = new Section
            {
                Blocks =
                [
                    new Paragraph { Inlines = [new TextRun { Text = "42" }] },
                    new Paragraph { Inlines = [new CodeSpan { Text = "x" }] },
                    new Paragraph { Inlines = [new TextRun { Text = Gets }] },
                ],
            },
        };
        FakeProvider provider = new(Translations);

        TranslationResult result = await Orchestrator(new MemoryTranslationCache())
            .TranslateAsync(Request(document), provider, Token);

        provider.Calls.Should().ContainSingle().Which.Should().Equal(Gets);
        result.TranslatedCount.Should().Be(1);
        result.UnchangedCount.Should().Be(2);
        result.SegmentCount.Should().Be(3);
    }

    // --- Batching ---

    [Fact]
    public async Task TranslateAsync_RespectsTheSegmentLimitPerRequest()
    {
        FakeProvider provider = new(Translations) { MaxSegmentsPerRequest = 2 };

        TranslationResult result = await Orchestrator(new MemoryTranslationCache())
            .TranslateAsync(Request(Doc(Returns, Gets, Sets, Creates, Removes)), provider, Token);

        provider.Calls.Select(call => call.Count).Should().Equal(2, 2, 1);
        result.TranslatedCount.Should().Be(5);
    }

    [Fact]
    public async Task TranslateAsync_RespectsTheCharacterLimitPerRequest()
    {
        // 28, 23 and 18 characters: the first cannot share a request with the second (51 > 45),
        // but the second and third fit together (41).
        FakeProvider provider = new(Translations) { MaxCharactersPerRequest = 45 };

        await Orchestrator(new MemoryTranslationCache())
            .TranslateAsync(Request(Doc(Returns, Gets, Sets)), provider, Token);

        provider.Calls.Select(call => call.Count).Should().Equal(1, 2);
    }

    [Fact]
    public async Task TranslateAsync_SegmentOverTheCharacterLimit_IsLeftUntranslated()
    {
        FakeProvider provider = new(Translations) { MaxCharactersPerRequest = 20 };

        TranslationResult result = await Orchestrator(new MemoryTranslationCache())
            .TranslateAsync(Request(Doc(Returns, Gets, Sets)), provider, Token);

        provider.Calls.Should().ContainSingle().Which.Should().Equal(Sets);
        result.TranslatedCount.Should().Be(1);
        result.UnchangedCount.Should().Be(2);
        Texts(result.Document).Should().Equal(Returns, Gets, "Задаёт новое имя.");
    }

    // --- Failures never reach the caller ---

    [Fact]
    public async Task TranslateAsync_RecognizedProviderFailure_KeepsTheOriginalAndStopsAskingTheProvider()
    {
        FakeProvider provider = new(Translations)
        {
            MaxSegmentsPerRequest = 1,
            Throws = new TranslationProviderException(ProviderFailureKind.Unauthorized, "bad key"),
        };

        TranslationResult result = await Orchestrator(new MemoryTranslationCache())
            .TranslateAsync(Request(Doc(Returns, Gets, Sets)), provider, Token);

        Texts(result.Document).Should().Equal(Returns, Gets, Sets);
        result.ProviderFailure.Should().Be(ProviderFailureKind.Unauthorized);
        result.UnchangedCount.Should().Be(3);
        provider.Calls.Should().ContainSingle(); // the later batches were not attempted
    }

    [Fact]
    public async Task TranslateAsync_UnexpectedProviderException_DoesNotEscape()
    {
        FakeProvider provider = new(Translations) { Throws = new InvalidOperationException("boom") };

        TranslationResult result = await Orchestrator(new MemoryTranslationCache())
            .TranslateAsync(Request(Doc(Returns)), provider, Token);

        Texts(result.Document).Should().Equal(Returns);
        result.ProviderFailure.Should().BeNull();
        result.UnchangedCount.Should().Be(1);
    }

    [Fact]
    public async Task TranslateAsync_WrongNumberOfResults_IsAnInvalidResponse()
    {
        FakeProvider provider = new(Translations) { ReturnWrongCount = true };

        TranslationResult result = await Orchestrator(new MemoryTranslationCache())
            .TranslateAsync(Request(Doc(Returns, Gets)), provider, Token);

        Texts(result.Document).Should().Equal(Returns, Gets);
        result.ProviderFailure.Should().Be(ProviderFailureKind.InvalidResponse);
    }

    [Fact]
    public async Task TranslateAsync_ResultThatFailsValidation_KeepsTheOriginalAndIsNotCached()
    {
        DocumentModel document = new()
        {
            Summary = new Section
            {
                Blocks =
                [
                    new Paragraph
                    {
                        Inlines =
                        [
                            new TextRun { Text = "Returns the number of items in " },
                            new CodeSpan { Text = "List<T>" },
                            new TextRun { Text = "." },
                        ],
                    },
                ],
            },
        };

        // The provider drops the placeholder, which would silently lose the code span.
        FakeProvider provider = new(new Dictionary<string, string>
        {
            ["Returns the number of items in ⟦0⟧."] = "Возвращает количество элементов в.",
        });
        MemoryTranslationCache cache = new();

        TranslationResult result = await Orchestrator(cache).TranslateAsync(Request(document), provider, Token);

        Texts(result.Document).Single().Should().Be("Returns the number of items in .");
        DocumentSegmenter.Segment(result.Document).Single().Inlines.OfType<CodeSpan>().Should().ContainSingle();
        result.UnchangedCount.Should().Be(1);
        cache.Count.Should().Be(0);
    }

    [Fact]
    public async Task TranslateAsync_SegmentAlreadyInTheTargetLanguage_IsKeptWithoutAskingTheProvider()
    {
        FakeProvider provider = new(Translations);

        TranslationResult result = await Orchestrator(new MemoryTranslationCache())
            .TranslateAsync(Request(Doc("Возвращает количество элементов.", Gets), AnyToRussian), provider, Token);

        provider.Calls.Should().ContainSingle().Which.Should().Equal(Gets);
        result.TranslatedCount.Should().Be(1);
        result.UnchangedCount.Should().Be(1);
    }

    [Fact]
    public async Task TranslateAsync_SourceUnknown_TextGivenBackUnchanged_IsKeptAndNotAskedAgain()
    {
        // A German comment for a German target: the writing cannot tell, so the model is asked and gives it back.
        const string German = "Gibt die Anzahl der Elemente zurück.";
        FakeProvider provider = new(new Dictionary<string, string> { [German] = German });
        TranslationOrchestrator orchestrator = Orchestrator(new MemoryTranslationCache());
        LanguagePair anyToGerman = LanguagePair.Create(LanguageTag.Undetermined, "de")!;

        TranslationResult first = await orchestrator.TranslateAsync(Request(Doc(German), anyToGerman), provider, Token);
        await orchestrator.TranslateAsync(Request(Doc(German), anyToGerman), provider, Token);

        first.UnchangedCount.Should().Be(1);
        provider.Calls.Should().ContainSingle();
    }

    [Fact]
    public async Task TranslateAsync_SourceUnknown_TranslatesFromAnyLanguage()
    {
        FakeProvider provider = new(Translations);

        TranslationResult result = await Orchestrator(new MemoryTranslationCache())
            .TranslateAsync(Request(Doc(Returns), AnyToRussian), provider, Token);

        result.TranslatedCount.Should().Be(1);
    }

    [Fact]
    public async Task TranslateAsync_RejectedSegment_IsNotSentToTheSameProviderAgain()
    {
        FakeProvider provider = new(Rejected);
        TranslationOrchestrator orchestrator = Orchestrator(new MemoryTranslationCache());

        await orchestrator.TranslateAsync(Request(Doc(Returns)), provider, Token);
        TranslationResult second = await orchestrator.TranslateAsync(Request(Doc(Returns)), provider, Token);

        provider.Calls.Should().ContainSingle();
        second.UnchangedCount.Should().Be(1);
    }

    [Fact]
    public async Task TranslateAsync_RejectedSegment_DoesNotHoldBackTheOthers()
    {
        FakeProvider provider = new(new Dictionary<string, string>(Translations) { [Returns] = "Returns." });
        TranslationOrchestrator orchestrator = Orchestrator(new MemoryTranslationCache());

        await orchestrator.TranslateAsync(Request(Doc(Returns)), provider, Token);
        TranslationResult second = await orchestrator.TranslateAsync(Request(Doc(Returns, Gets)), provider, Token);

        provider.Calls[^1].Should().Equal(Gets);
        second.TranslatedCount.Should().Be(1);
    }

    [Fact]
    public async Task TranslateAsync_RejectedSegment_IsAskedForAgainOnceTheRejectionHasExpired()
    {
        FakeTimeProvider time = new();
        FakeProvider provider = new(Rejected);
        TranslationOrchestrator orchestrator = Orchestrator(new MemoryTranslationCache(), new RejectedTranslations(time));

        await orchestrator.TranslateAsync(Request(Doc(Returns)), provider, Token);
        time.Advance(RejectedTranslations.Retention);
        await orchestrator.TranslateAsync(Request(Doc(Returns)), provider, Token);

        provider.Calls.Should().HaveCount(2);
    }

    [Fact]
    public async Task TranslateAsync_RejectedSegment_IsAskedForAgainFromANewRevisionOfTheProvider()
    {
        TranslationOrchestrator orchestrator = Orchestrator(new MemoryTranslationCache());
        FakeProvider updated = new(Translations) { Revision = "2" };

        await orchestrator.TranslateAsync(Request(Doc(Returns)), new FakeProvider(Rejected), Token);
        TranslationResult result = await orchestrator.TranslateAsync(Request(Doc(Returns)), updated, Token);

        updated.Calls.Should().ContainSingle();
        result.TranslatedCount.Should().Be(1);
    }

    [Fact]
    public async Task TranslateAsync_ProviderFailure_IsNotRememberedAsARejection()
    {
        TranslationOrchestrator orchestrator = Orchestrator(new MemoryTranslationCache());
        FakeProvider failing = new(Translations)
        {
            Throws = new TranslationProviderException(ProviderFailureKind.Unavailable, "down"),
        };
        FakeProvider working = new(Translations);

        await orchestrator.TranslateAsync(Request(Doc(Returns)), failing, Token);
        TranslationResult result = await orchestrator.TranslateAsync(Request(Doc(Returns)), working, Token);

        working.Calls.Should().ContainSingle();
        result.TranslatedCount.Should().Be(1);
    }

    [Fact]
    public async Task TranslateAsync_CacheThatThrows_DoesNotBreakTheTranslation()
    {
        TranslationResult result = await Orchestrator(new ThrowingCache())
            .TranslateAsync(Request(Doc(Returns)), new FakeProvider(Translations), Token);

        Texts(result.Document).Should().Equal("Возвращает количество элементов.");
        result.TranslatedCount.Should().Be(1);
    }

    [Fact]
    public async Task TranslateAsync_CancelledToken_PropagatesTheCancellation()
    {
        using CancellationTokenSource cts = new();
        await cts.CancelAsync();

        Func<Task> act = () => Orchestrator(new MemoryTranslationCache())
            .TranslateAsync(Request(Doc(Returns)), new FakeProvider(Translations), cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    // --- Refusing to send ---

    [Fact]
    public async Task TranslateAsync_SameSourceAndTarget_ReturnsTheDocumentWithoutCallingTheProvider()
    {
        FakeProvider provider = new(Translations);
        TranslationRequest request = Request(Doc(Returns)) with { Languages = LanguagePair.Create("en", "en")! };

        TranslationResult result = await Orchestrator(new MemoryTranslationCache()).TranslateAsync(request, provider, Token);

        provider.Calls.Should().BeEmpty();
        result.UnchangedCount.Should().Be(1);
    }

    [Fact]
    public async Task TranslateAsync_CloudProviderWithoutConsent_SendsNothing()
    {
        FakeProvider provider = new(Translations) { Kind = ProviderKind.Cloud };

        TranslationResult result = await Orchestrator(new MemoryTranslationCache())
            .TranslateAsync(Request(Doc(Returns)), provider, Token);

        provider.Calls.Should().BeEmpty();
        result.BlockedByCloudConsent.Should().BeTrue();
        Texts(result.Document).Should().Equal(Returns);
    }

    [Fact]
    public async Task TranslateAsync_CloudProviderWithConsent_Translates()
    {
        FakeProvider provider = new(Translations) { Kind = ProviderKind.Cloud };

        TranslationResult result = await Orchestrator(new MemoryTranslationCache())
            .TranslateAsync(Request(Doc(Returns)) with { AllowCloudProvider = true }, provider, Token);

        result.BlockedByCloudConsent.Should().BeFalse();
        result.TranslatedCount.Should().Be(1);
    }

    [Fact]
    public async Task TranslateAsync_UnsupportedLanguagePair_ReportsItWithoutCallingTheProvider()
    {
        FakeProvider provider = new(Translations) { SupportsPairs = false };

        TranslationResult result = await Orchestrator(new MemoryTranslationCache())
            .TranslateAsync(Request(Doc(Returns)), provider, Token);

        provider.Calls.Should().BeEmpty();
        result.ProviderFailure.Should().Be(ProviderFailureKind.UnsupportedLanguagePair);
    }

    [Fact]
    public async Task TranslateAsync_CloudTranslation_ReplacesTheLocalOneInTheCacheForEveryoneAfterwards()
    {
        MemoryTranslationCache cache = new();
        TranslationOrchestrator orchestrator = Orchestrator(cache);
        TranslationRequest localRequest = Request(Doc(Returns));
        TranslationRequest cloudRequest = localRequest with { AllowCloudProvider = true };

        FakeProvider local = new(Translations);
        FakeProvider cloud = new(new Dictionary<string, string> { [Returns] = "Возвращает число элементов." })
        {
            Id = "cloud",
            Kind = ProviderKind.Cloud,
        };

        // 1. The local engine translates first, and its result is cached.
        TranslationResult first = await orchestrator.TranslateAsync(localRequest, local, Token);
        Texts(first.Document).Single().Should().Be("Возвращает количество элементов.");

        // 2. The user turns the cloud on. The cached local translation is not good enough,
        //    so the cloud is asked, and its translation takes the place of the local one.
        TranslationResult upgraded = await orchestrator.TranslateAsync(cloudRequest, cloud, Token);
        Texts(upgraded.Document).Single().Should().Be("Возвращает число элементов.");
        upgraded.TranslatedCount.Should().Be(1);
        cloud.Calls.Should().ContainSingle();

        // 3. Afterwards, even with the cloud out of the picture, the better translation is what is
        //    served, and the local engine is not asked again.
        local.Calls.Clear();
        TranslationResult afterwards = await orchestrator.TranslateAsync(localRequest, local, Token);
        Texts(afterwards.Document).Single().Should().Be("Возвращает число элементов.");
        afterwards.CachedCount.Should().Be(1);
        local.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task TranslateAsync_SecondRunWithTheSameCloudProvider_IsServedFromTheCache()
    {
        MemoryTranslationCache cache = new();
        TranslationOrchestrator orchestrator = Orchestrator(cache);
        TranslationRequest request = Request(Doc(Returns)) with { AllowCloudProvider = true };
        FakeProvider cloud = new(Translations) { Id = "cloud", Kind = ProviderKind.Cloud };

        await orchestrator.TranslateAsync(request, cloud, Token);
        TranslationResult second = await orchestrator.TranslateAsync(request, cloud, Token);

        cloud.Calls.Should().ContainSingle();
        second.CachedCount.Should().Be(1);
    }

    [Fact]
    public async Task TranslateAsync_AnotherCloudProviderOfTheSameTier_IsAskedAgainAndReplacesTheEntry()
    {
        MemoryTranslationCache cache = new();
        TranslationOrchestrator orchestrator = Orchestrator(cache);
        TranslationRequest request = Request(Doc(Returns)) with { AllowCloudProvider = true };

        FakeProvider first = new(Translations) { Id = "first-cloud", Kind = ProviderKind.Cloud };
        FakeProvider second = new(new Dictionary<string, string> { [Returns] = "Возвращает число элементов." })
        {
            Id = "second-cloud",
            Kind = ProviderKind.Cloud,
        };

        await orchestrator.TranslateAsync(request, first, Token);
        TranslationResult result = await orchestrator.TranslateAsync(request, second, Token);

        // The user chose the second provider, so it is asked rather than served the first one's work.
        second.Calls.Should().ContainSingle();
        Texts(result.Document).Single().Should().Be("Возвращает число элементов.");
    }

    private static GlossaryEntry Keep(string term) => new() { Term = term, Kind = GlossaryEntryKind.DoNotTranslate };

    private sealed class FakeProvider(IReadOnlyDictionary<string, string> translations) : ITranslationProvider
    {
        public ProviderKind Kind { get; init; } = ProviderKind.Local;

        public int MaxSegmentsPerRequest { get; init; } = 100;

        public int MaxCharactersPerRequest { get; init; } = 10_000;

        public bool SupportsPairs { get; init; } = true;

        public Exception? Throws { get; init; }

        public bool ReturnWrongCount { get; init; }

        /// <summary>What comes back for a text sent with the code behind its tags, where it differs.</summary>
        public IReadOnlyDictionary<string, string>? WithCodes { get; init; }

        public List<IReadOnlyList<string>> Calls { get; } = [];

        public List<IReadOnlyList<SourceText>> Sent { get; } = [];

        public string Id { get; init; } = "fake";

        public string Revision { get; init; } = "1";

        public ProviderInfo Info => new()
        {
            Id = Id,
            DisplayName = Id,
            Revision = Revision,
            Kind = Kind,
            QualityTier = Kind == ProviderKind.Cloud ? QualityTiers.Cloud : QualityTiers.Compact,
        };

        public ProviderCapabilities Capabilities => new()
        {
            Markup = MarkupSupport.None,
            MaxSegmentsPerRequest = MaxSegmentsPerRequest,
            MaxCharactersPerRequest = MaxCharactersPerRequest,
        };

        public bool Supports(LanguagePair pair) => SupportsPairs;

        public Task<IReadOnlyList<string>> TranslateAsync(
            LanguagePair pair, IReadOnlyList<SourceText> texts, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls.Add([.. texts.Select(text => text.Text)]);
            Sent.Add(texts);

            if (Throws is not null)
            {
                throw Throws;
            }

            if (ReturnWrongCount)
            {
                return Task.FromResult<IReadOnlyList<string>>([]);
            }

            return Task.FromResult<IReadOnlyList<string>>([.. texts.Select(Translate)]);
        }

        private string Translate(SourceText text) =>
            text.Codes.Count > 0 && WithCodes is not null && WithCodes.TryGetValue(text.Text, out string? withCodes)
                ? withCodes
                : translations.TryGetValue(text.Text, out string? translated)
                    ? translated
                    : throw new InvalidOperationException($"No fake translation was set up for: {text.Text}");
    }

    private sealed class ThrowingCache : ITranslationCache
    {
        public Task<CachedTranslation?> TryGetAsync(TranslationCacheKey key, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("boom");

        public Task SetAsync(TranslationCacheKey key, CachedTranslation translation, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("boom");
    }
}