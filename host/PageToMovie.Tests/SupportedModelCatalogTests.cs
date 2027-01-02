using PageToMovie.Adaptation.Conversion;
using AdaptationFountain = PageToMovie.Adaptation.Conversion.BookToFountainConverter;
using PageToMovie.Core.Models;
using Xunit;

namespace PageToMovie.Tests;

/// <summary>
/// Serializes every test that mutates or depends on SupportedModelCatalog's shared static state
/// (TryLoadFromJson/ReloadCatalog swap the process-wide loaded catalog). Without this, xUnit's
/// default cross-class parallelism lets a test loading a reduced synthetic catalog (e.g.
/// CostReportServiceTests, SupportedModelCatalogSelfTest) race with a test that reads the real
/// embedded catalog (e.g. task_rankings) on another thread — the reader sees a fully-valid-but-wrong
/// catalog, not a torn read (EnsureLoaded/Entries already lock CatalogSync), so the race isn't
/// visible from the code, only from occasional full-suite-only failures in unrelated tests.
/// </summary>
[CollectionDefinition("catalog-serial", DisableParallelization = true)]
public sealed class CatalogSerialCollection { }

[Collection("catalog-serial")]
public class SupportedModelCatalogTests
{
    public SupportedModelCatalogTests()
    {
        SupportedModelCatalog.ReloadCatalog();
    }

    [Theory]
    [InlineData("""{"models":[{"id":"x","capability":"Chat"}]}""")]
    [InlineData("""[{"id":"x","capability":"Chat"}]""")]
    public void IsUsableCatalogJson_accepts_object_or_array_with_entries(string json)
    {
        Assert.True(SupportedModelCatalog.IsUsableCatalogJson(json));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"models":[]}""")]
    [InlineData("[]")]
    [InlineData("""{"models":"not an array"}""")]
    [InlineData("null")]
    [InlineData("not json at all")]
    [InlineData("")]
    public void IsUsableCatalogJson_rejects_empty_or_structurally_invalid(string json)
    {
        Assert.False(SupportedModelCatalog.IsUsableCatalogJson(json));
    }

    [Theory]
    [InlineData("grok-imagine-video", 7)]   // multi-plate identity conditioning
    [InlineData("hunyuan-video", 0)]        // text-to-video schema has no image input; i2v OpenAPI 404
    [InlineData("fal-ai/wan-2.1", 1)]       // single init/reference image only (true i2v)
    [InlineData("veo-3.1", 3)] // Gemini API Veo 3.1: up to 3 asset reference images
    public void MaxReferenceImages_MatchesRealPerModelCapability(string modelId, int expectedMax)
    {
        var entry = SupportedModelCatalog.ResolveOrDefault(modelId, ModelCapability.Video);
        Assert.Equal(expectedMax, entry.MaxReferenceImages);
    }

    [Theory]
    [InlineData("grok-imagine-image-2.0", 5)]      // docs.x.ai Imagine Overview / Image Editing: up to 5 source images
    [InlineData("grok-imagine-image-quality", 5)]  // same Imagine multi-image edit hard cap
    [InlineData("grok-imagine-image", 5)]          // same Imagine multi-image edit hard cap
    [InlineData("gemini-2.5-pro-image", 14)]         // documented soft max for Gemini 3 image family
    public void MaxReferenceImages_MatchesRealPerModelCapability_ForImageModels(string modelId, int expectedMax)
    {
        var entry = SupportedModelCatalog.ResolveOrDefault(modelId, ModelCapability.Image);
        Assert.Equal(expectedMax, entry.MaxReferenceImages);
    }

    [Theory]
    [InlineData("hunyuan-video", 30)]
    [InlineData("fal-ai/wan-2.1", 30)]
    public void NumInferenceSteps_MatchesRealPerModelFalDefault(string modelId, int expectedSteps)
    {
        var entry = SupportedModelCatalog.ResolveOrDefault(modelId, ModelCapability.Video);
        Assert.Equal(expectedSteps, entry.NumInferenceSteps);
    }

    [Fact]
    public void HunyuanVideo_HasRealFrameCountLadder()
    {
        // HunyuanVideo's real fal.ai num_frames parameter is a discrete enum: 85 or 129 (default 129).
        var entry = SupportedModelCatalog.ResolveOrDefault("hunyuan-video", ModelCapability.Video);
        Assert.Equal(85, entry.ShortClipFrameCount);
        Assert.Equal(129, entry.LongClipFrameCount);
    }

    [Fact]
    public void Wan21_IsDurationNative_NotFrameCountNative()
    {
        // Wan-2.1 stays duration-native (min/max/absMaxClipDurationSeconds) — it does not get a
        // short/long frame-count ladder like Hunyuan since FalVideoClient doesn't send an explicit
        // num_frames override for it today.
        var entry = SupportedModelCatalog.ResolveOrDefault("fal-ai/wan-2.1", ModelCapability.Video);
        Assert.Null(entry.ShortClipFrameCount);
        Assert.Null(entry.LongClipFrameCount);
        Assert.Equal(5, entry.MinClipDurationSeconds);
        Assert.Equal(6, entry.MaxClipDurationSeconds);
    }

    [Fact]
    public void NumInferenceSteps_And_FrameCount_FallBackToNull_ForUnknownModel()
    {
        // A model with no catalog entry (or one that predates these fields) must resolve to null
        // so callers (FalVideoClient) know to fall back to their own hardcoded defaults.
        var entry = SupportedModelCatalog.ResolveOrDefault("veo-3.1", ModelCapability.Video);
        Assert.Null(entry.NumInferenceSteps);
        Assert.Null(entry.ShortClipFrameCount);
        Assert.Null(entry.LongClipFrameCount);
    }

    [Fact]
    public void SaveCatalogJson_is_unsupported_because_catalog_is_embedded()
    {
        // The catalog is the single source of truth, embedded at build time — runtime edits are gone.
        var before = SupportedModelCatalog.Entries.Count;
        Assert.Throws<NotSupportedException>(() => SupportedModelCatalog.SaveCatalogJson("""{"models":[]}"""));
        SupportedModelCatalog.ReloadCatalog();
        Assert.Equal(before, SupportedModelCatalog.Entries.Count);
    }

    [Fact]
    public void Video_empty_model_throws_instead_of_inventing_default()
    {
        var ex = Assert.Throws<InvalidOperationException>(
            () => SupportedModelCatalog.ResolveOrDefault(null, ModelCapability.Video));
        Assert.Contains("not in models_catalog.json", ex.Message);
        // Explicit catalog id still resolves.
        var m = SupportedModelCatalog.Find("grok-imagine-video", ModelCapability.Video);
        Assert.NotNull(m);
        Assert.Equal("grok-imagine-video", m!.Id);
        Assert.Equal(ModelProviderFamily.Xai, m.Provider);
    }

    [Fact]
    public void Model_id_implies_provider_without_service_dropdown()
    {
        Assert.Equal("grok", SupportedModelCatalog.ProviderIdFor(
            "grok-imagine-image-quality", ModelCapability.Image));
        Assert.Equal("grok", SupportedModelCatalog.ProviderIdFor(
            "grok-4.5", ModelCapability.Chat));
        Assert.Equal("grok", SupportedModelCatalog.ProviderIdFor(
            "grok-4.6", ModelCapability.Chat));
    }

    [Fact]
    public void ProviderIdForApiBase_matches_models_that_use_that_api()
    {
        var xai = SupportedModelCatalog.ProviderIdForApiBase(SupportedModelCatalog.XaiApiBase);
        Assert.False(string.IsNullOrWhiteSpace(xai));
        var fromModel = SupportedModelCatalog.ForCapability(ModelCapability.Video)
            .First(m => string.Equals(
                m.ApiBase.TrimEnd('/'),
                SupportedModelCatalog.XaiApiBase.TrimEnd('/'),
                StringComparison.OrdinalIgnoreCase));
        Assert.Equal(
            SupportedModelCatalog.NormalizeProviderId(fromModel.ProviderId),
            SupportedModelCatalog.NormalizeProviderId(xai));

        var otherApi = SupportedModelCatalog.ForCapability(ModelCapability.Video)
            .First(m => !string.Equals(
                m.ApiBase.TrimEnd('/'),
                SupportedModelCatalog.XaiApiBase.TrimEnd('/'),
                StringComparison.OrdinalIgnoreCase)).ApiBase;
        var other = SupportedModelCatalog.ProviderIdForApiBase(otherApi);
        Assert.False(string.IsNullOrWhiteSpace(other));
        Assert.NotEqual(
            SupportedModelCatalog.NormalizeProviderId(xai),
            SupportedModelCatalog.NormalizeProviderId(other));
    }

    [Fact]
    public void Chat_and_vision_defaults_match_catalog_json()
    {
        // Do not assert a literal model id here — that is the same bug as hardcoding grok-4.6
        // in product code. When the on-disk catalog moves to the next chat/vision default,
        // this test must still pass without a C# edit.
        using var doc = ModelsCatalogJsonFile.Parse();
        var chatDefault = ModelsCatalogJsonFile.DefaultModelIdForCapability(doc, "chat");
        var visionDefault = ModelsCatalogJsonFile.DefaultModelIdForCapability(doc, "vision");
        Assert.False(string.IsNullOrWhiteSpace(chatDefault), "capabilities[chat].defaultModelId missing on disk");
        Assert.False(string.IsNullOrWhiteSpace(visionDefault), "capabilities[vision].defaultModelId missing on disk");
        Assert.Equal(chatDefault, SupportedModelCatalog.DefaultModelIdForCapability(ModelCapability.Chat));
        Assert.Equal(visionDefault, SupportedModelCatalog.DefaultModelIdForCapability(ModelCapability.Vision));
        Assert.Equal(
            SupportedModelCatalog.DefaultModelIdForCapability(ModelCapability.Chat),
            SupportedModelCatalog.RequireDefaultModelIdForCapability(ModelCapability.Chat));
    }

    [Fact]
    public void FirstEnabledSpeakModel_is_enabled_voice_tts_not_a_clone_step()
    {
        var any = SupportedModelCatalog.FirstEnabledSpeakModel();
        Assert.NotNull(any);
        Assert.Equal(ModelCapability.Voice, any!.Capability);
        Assert.True(any.Enabled);
        Assert.False(any.IsVoiceCloneStep);
        Assert.Equal(any.Id, SupportedModelCatalog.RequireFirstEnabledSpeakModelId());

        var eleven = SupportedModelCatalog.FirstEnabledSpeakModel("elevenlabs");
        Assert.NotNull(eleven);
        Assert.False(eleven!.IsVoiceCloneStep);
        Assert.Equal("elevenlabs", SupportedModelCatalog.NormalizeProviderId(eleven.ProviderId));
    }

    [Fact]
    public void Enabled_video_models_are_nonempty()
    {
        var list = SupportedModelCatalog.ForCapability(ModelCapability.Video);
        Assert.NotEmpty(list);
        Assert.All(list, e => Assert.True(e.Enabled));
    }

    [Fact]
    public void Find_is_case_insensitive()
    {
        var m = SupportedModelCatalog.Find("Grok-Imagine-Video", ModelCapability.Video);
        Assert.NotNull(m);
        Assert.Equal("grok-imagine-video", m!.Id);
    }

    [Theory]
    [InlineData("veo-3.1")]
    [InlineData("veo-3.1-fast-generate-preview")]
    public void Gemini_veo_31_rows_stay_resolvable_but_are_disabled(string id)
    {
        // Google shutdown 2026-10-22. Ids stay so old projects resolve; pickers hide them.
        var m = SupportedModelCatalog.Find(id, ModelCapability.Video);
        Assert.NotNull(m);
        Assert.False(m!.Enabled);
        Assert.True(m.Deprecated);
        Assert.Contains("2026-10-22", m.Notes);
        Assert.Equal(ModelProviderFamily.Google, m.Provider);
        Assert.Equal("gemini", m.ProviderId);
        Assert.Contains("GEMINI_API_KEY", m.RequiredEnvKeys);
        Assert.False(m.SupportsVideoContinue);
        Assert.True(m.SupportsReferenceImages);
        Assert.Equal(3, m.MaxReferenceImages);
        Assert.Equal(
            "imagine-video-1.5-extend",
            SupportedModelCatalog.DefaultModelIdForCapability(ModelCapability.Video));
        Assert.DoesNotContain(
            SupportedModelCatalog.ForCapability(ModelCapability.Video),
            e => e.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(ModelCapability.Chat)]
    [InlineData(ModelCapability.Vision)]
    public void Claude_haiku_55_is_enabled_for_chat_and_vision(ModelCapability capability)
    {
        var m = SupportedModelCatalog.Find("claude-haiku-5-5", capability);
        Assert.NotNull(m);
        Assert.True(m!.Enabled);
        Assert.False(m.Deprecated);
        Assert.Equal(ModelProviderFamily.Anthropic, m.Provider);
        Assert.Equal("anthropic", m.ProviderId);
        Assert.Equal(1_000_000, m.MaxInputTokens);
        Assert.Equal(128_000, m.MaxOutputTokens);
        Assert.Equal(0.10, m.InputCostPerMillionTokens);
        Assert.Equal(0.50, m.OutputCostPerMillionTokens);
        Assert.Contains("100K", m.PricingNotes, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("2.50", m.PricingNotes, StringComparison.Ordinal);

        var previous = SupportedModelCatalog.Find("claude-haiku-4-5", capability);
        Assert.NotNull(previous);
        Assert.True(previous!.Enabled);
        Assert.Contains("October 15, 2026", previous.Notes, StringComparison.Ordinal);

        Assert.NotEqual("claude-haiku-4-5", SupportedModelCatalog.DefaultModelIdForCapability(ModelCapability.Chat));
        Assert.NotEqual("claude-haiku-4-5", SupportedModelCatalog.DefaultModelIdForCapability(ModelCapability.Vision));
    }

    [Fact]
    public void Grok_video_supports_continue_and_reference_images()
    {
        var m = SupportedModelCatalog.Find("grok-imagine-video", ModelCapability.Video);
        Assert.NotNull(m);
        Assert.True(m!.SupportsVideoContinue);
        Assert.True(m.SupportsReferenceImages);
    }

    [Fact]
    public void Gemini_image_is_selectable_as_a_portrait_model()
    {
        var m = SupportedModelCatalog.Find("gemini-2.5-pro-image", ModelCapability.Image);
        Assert.NotNull(m);
        Assert.True(m!.Enabled);
        Assert.Equal("gemini", m.ProviderId);
    }

    [Fact]
    public void Claude_and_gemini_are_selectable_as_chat_models()
    {
        var claude = SupportedModelCatalog.Find("claude-sonnet-5", ModelCapability.Chat);
        var gemini = SupportedModelCatalog.Find("gemini-3.8-flash", ModelCapability.Chat);
        Assert.NotNull(claude);
        Assert.NotNull(gemini);
        Assert.True(claude!.Enabled);
        Assert.True(gemini!.Enabled);
        Assert.Equal("anthropic", claude.ProviderId);
        Assert.Equal("gemini", gemini.ProviderId);
        Assert.Contains("ANTHROPIC_API_KEY", claude.RequiredEnvKeys);
    }

    [Fact]
    public void Video_review_default_is_gemini_3_8_flash_and_prior_flash_stays_disabled()
    {
        Assert.Equal("gemini-3.8-flash", SupportedModelCatalog.DefaultModelIdForCapability("video-review"));
        var next = SupportedModelCatalog.Find("gemini-3.8-flash", ModelCapability.Chat);
        Assert.NotNull(next);
        Assert.True(next!.Enabled);
        Assert.False(next.Deprecated);

        var chat37 = SupportedModelCatalog.Find("gemini-3.7-flash", ModelCapability.Chat);
        var vision37 = SupportedModelCatalog.Find("gemini-3.7-flash", ModelCapability.Vision);
        Assert.NotNull(chat37);
        Assert.NotNull(vision37);
        Assert.False(chat37!.Enabled);
        Assert.False(vision37!.Enabled);
        Assert.True(chat37.Deprecated);
        Assert.True(vision37.Deprecated);

        var chat25 = SupportedModelCatalog.Find("gemini-2.5-flash", ModelCapability.Chat);
        var vision25 = SupportedModelCatalog.Find("gemini-2.5-flash", ModelCapability.Vision);
        Assert.NotNull(chat25);
        Assert.NotNull(vision25);
        Assert.False(chat25!.Enabled);
        Assert.False(vision25!.Enabled);
        Assert.True(chat25.Deprecated);
        Assert.True(vision25.Deprecated);
        Assert.DoesNotContain(
            SupportedModelCatalog.ForCapability(ModelCapability.Chat),
            e => e.Id.Equals("gemini-3.7-flash", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(
            SupportedModelCatalog.ForCapability(ModelCapability.Chat),
            e => e.Id.Equals("gemini-2.5-flash", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("gemini-3.8-flash", SupportedModelCatalog.TaskRankings["video_review"][0]);
        Assert.Contains("gemini-3.7-flash", SupportedModelCatalog.TaskRankings["video_review"]);
        Assert.Contains("gemini-2.5-flash", SupportedModelCatalog.TaskRankings["video_review"]);
    }

    [Fact]
    public void Image_default_is_grok_imagine_image_2_0_and_prior_imagine_rows_are_disabled()
    {
        Assert.Equal("grok-imagine-image-2.0", SupportedModelCatalog.DefaultModelIdForCapability("image"));
        var quality = SupportedModelCatalog.Find("grok-imagine-image-quality", ModelCapability.Image);
        var fast = SupportedModelCatalog.Find("grok-imagine-image", ModelCapability.Image);
        var two = SupportedModelCatalog.Find("grok-imagine-image-2.0", ModelCapability.Image);
        Assert.NotNull(quality);
        Assert.NotNull(fast);
        Assert.NotNull(two);
        Assert.False(quality!.Enabled);
        Assert.True(quality.Deprecated);
        Assert.False(fast!.Enabled);
        Assert.True(fast.Deprecated);
        Assert.True(two!.Enabled);
        var enabledImage = SupportedModelCatalog.ForCapability(ModelCapability.Image);
        Assert.DoesNotContain(enabledImage, e => e.Id.Equals("grok-imagine-image-quality", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(enabledImage, e => e.Id.Equals("grok-imagine-image", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void No_anthropic_image_model_exists()
    {
        // Anthropic has no image-generation API — there should never be a Claude entry
        // under the Image capability, regardless of what future entries get added.
        var images = SupportedModelCatalog.ForCapability(ModelCapability.Image, enabledOnly: false);
        Assert.DoesNotContain(images, e => e.Provider == ModelProviderFamily.Anthropic);
    }

    [Fact]
    public void Chat_image_and_video_non_grok_models_disclose_wiring_in_notes()
    {
        // These route through a real MultiProvider dispatcher (see Program.cs) — the
        // operator-facing hint text should say so, not describe them as unwired.
        foreach (var (id, cap) in new[]
        {
            ("veo-3.1", ModelCapability.Video),
            ("gemini-2.5-pro-image", ModelCapability.Image),
            ("claude-sonnet-5", ModelCapability.Chat),
            ("gemini-2.5-flash", ModelCapability.Chat),
        })
        {
            var e = SupportedModelCatalog.Find(id, cap);
            Assert.NotNull(e);
            Assert.Contains("wired", e!.Notes ?? "", StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("not wired", (e.Notes ?? "").ToLowerInvariant());
            Assert.DoesNotContain("no anthropic client is wired", (e.Notes ?? "").ToLowerInvariant());
            Assert.DoesNotContain("no gemini", (e.Notes ?? "").ToLowerInvariant());
        }
    }

    [Fact]
    public void Vision_non_grok_models_disclose_partial_wiring_in_notes()
    {
        // CompleteWithImagesAsync (clip/frame review) is wired for these; the OCR / cast-classify
        // vision methods are not — notes must not claim full parity with Grok's vision client.
        foreach (var id in new[] { "claude-sonnet-5", "gemini-2.5-flash" })
        {
            var e = SupportedModelCatalog.Find(id, ModelCapability.Vision);
            Assert.NotNull(e);
            var notes = (e!.Notes ?? "").ToLowerInvariant();
            Assert.Contains("wired", notes);
            Assert.Contains("ocr", notes);
        }
    }

    [Theory]
    [InlineData("grok-4.6", ModelCapability.Chat, 500_000)]
    [InlineData("grok-4.5", ModelCapability.Chat, 500_000)]
    [InlineData("grok-4", ModelCapability.Chat, 256_000)]
    [InlineData("claude-sonnet-5", ModelCapability.Chat, 1_000_000)]
    [InlineData("gemini-2.5-flash", ModelCapability.Chat, 1_048_576)]
    public void Chat_models_carry_real_context_window(string id, ModelCapability cap, int expectedMaxInputTokens)
    {
        // Provider-documented context windows (2026-07) — BookToFountainConverter.
        // ResolvePromptBudget reads this instead of assuming every model is 128k.
        var e = SupportedModelCatalog.Find(id, cap);
        Assert.NotNull(e);
        Assert.Equal(expectedMaxInputTokens, e!.MaxInputTokens);
    }

    [Fact]
    public void Video_and_image_models_leave_context_window_unset()
    {
        // Not a meaningful concept for these capabilities — should stay null, not a guessed value.
        foreach (var cap in new[] { ModelCapability.Video, ModelCapability.Image })
        {
            foreach (var e in SupportedModelCatalog.ForCapability(cap, enabledOnly: false))
                Assert.Null(e.MaxInputTokens);
        }
    }

    [Theory]
    [InlineData("grok-4.6", ModelCapability.Chat, 2.00, 6.00)]
    [InlineData("grok-4.5", ModelCapability.Chat, 2.00, 6.00)]
    [InlineData("grok-4", ModelCapability.Chat, 3.00, 15.00)]
    [InlineData("claude-sonnet-5", ModelCapability.Chat, 2.00, 10.00)]
    [InlineData("gemini-2.5-flash", ModelCapability.Chat, 0.30, 2.50)]
    public void Chat_models_carry_real_token_pricing(
        string id, ModelCapability cap, double expectedInput, double expectedOutput)
    {
        // Provider-documented base-tier USD/1M-token pricing (2026-07).
        var e = SupportedModelCatalog.Find(id, cap);
        Assert.NotNull(e);
        Assert.Equal(expectedInput, e!.InputCostPerMillionTokens);
        Assert.Equal(expectedOutput, e.OutputCostPerMillionTokens);
    }

    [Fact]
    public void Video_models_carry_per_resolution_pricing()
    {
        // Grok's numbers also match Configuration.razor's default $/sec fields (480p/720p/1080p)
        // exactly — same underlying xAI pricing, sourced independently; should never drift apart
        // silently.
        var grok = SupportedModelCatalog.Find("grok-imagine-video", ModelCapability.Video);
        Assert.NotNull(grok?.VideoCostPerSecondByResolution);
        Assert.Equal(0.05, grok!.VideoCostPerSecondByResolution!["480p"]);
        Assert.Equal(0.07, grok.VideoCostPerSecondByResolution["720p"]);
        Assert.False(grok.VideoCostPerSecondByResolution.ContainsKey("1080p"),
            "1080p $0.25 is not official for grok-imagine-video (native 1080p is grok-imagine-video-1.5)");

        var veo = SupportedModelCatalog.Find("veo-3.1", ModelCapability.Video);
        Assert.NotNull(veo?.VideoCostPerSecondByResolution);
        Assert.Equal(0.40, veo!.VideoCostPerSecondByResolution!["720p"]);
        Assert.Equal(0.40, veo.VideoCostPerSecondByResolution["1080p"]);
    }

    [Fact]
    public void Image_models_carry_per_image_pricing()
    {
        Assert.Equal(0.05, SupportedModelCatalog.Find("grok-imagine-image-quality", ModelCapability.Image)?.ImageCostPerImage);
        Assert.Equal(0.02, SupportedModelCatalog.Find("grok-imagine-image", ModelCapability.Image)?.ImageCostPerImage);
        Assert.Equal(0.134, SupportedModelCatalog.Find("gemini-2.5-pro-image", ModelCapability.Image)?.ImageCostPerImage);
    }

    [Fact]
    public void Chat_models_leave_video_and_image_pricing_unset()
    {
        foreach (var e in SupportedModelCatalog.ForCapability(ModelCapability.Chat, enabledOnly: false))
        {
            Assert.Null(e.VideoCostPerSecondByResolution);
            Assert.Null(e.ImageCostPerImage);
        }
    }

    [Fact]
    public void Video_and_image_models_leave_token_pricing_unset()
    {
        foreach (var cap in new[] { ModelCapability.Video, ModelCapability.Image })
        {
            foreach (var e in SupportedModelCatalog.ForCapability(cap, enabledOnly: false))
            {
                Assert.Null(e.InputCostPerMillionTokens);
                Assert.Null(e.OutputCostPerMillionTokens);
            }
        }
    }

    [Theory]
    [InlineData("claude-sonnet-5", ModelCapability.Chat, 128_000)]
    [InlineData("claude-opus-5", ModelCapability.Chat, 128_000)]
    [InlineData("grok-4.6", ModelCapability.Chat, 128_000)]
    [InlineData("grok-4.5", ModelCapability.Chat, 128_000)]
    [InlineData("grok-4", ModelCapability.Chat, 128_000)]
    [InlineData("grok-4.20-reasoning", ModelCapability.Chat, 128_000)]
    public void Chat_models_carry_real_max_output_tokens(string id, ModelCapability cap, int expectedMaxOutputTokens)
    {
        // Provider-documented (platform.claude.com/docs/en/about-claude/models/overview, 2026-08):
        // Claude Sonnet 5 and Claude Opus 5 both cap at 128k output tokens on the synchronous
        // Messages API. AnthropicChatClient.ResolveMaxTokens reads this instead of always sending
        // the DefaultMaxTokens fallback.
        //
        // xAI Grok chat models (docs.x.ai/developers/rest-api-reference/inference/chat, 2026-08):
        // xAI does not publish a distinct per-model output ceiling the way Anthropic does — its
        // chat/completions `max_completion_tokens` parameter "Defaults to 128,000 when unset" as a
        // single platform-wide figure that applies identically to grok-4, grok-4.5, and
        // grok-4.20-reasoning (the doc explicitly notes it excludes reasoning/tool-call tokens, so it
        // governs visible output even for the reasoning variant). Real and sourced, just not
        // model-differentiated the way Claude's figures are.
        var e = SupportedModelCatalog.Find(id, cap);
        Assert.NotNull(e);
        Assert.Equal(expectedMaxOutputTokens, e!.MaxOutputTokens);
    }

    [Fact]
    public void MaxOutputTokens_round_trips_through_ToDto_and_FromDto()
    {
        var entry = new SupportedModelEntry
        {
            Id = "test-max-output-tokens",
            DisplayName = "Test Model",
            Capability = ModelCapability.Chat,
            Provider = ModelProviderFamily.Anthropic,
            ApiBase = SupportedModelCatalog.AnthropicApiBase,
            EndpointPath = "messages",
            RequiredEnvKeys = new List<string> { SupportedModelCatalog.AnthropicApiKeyEnv },
            MaxOutputTokens = 128_000,
        };

        var dto = SupportedModelCatalog.ToDto(entry);
        Assert.Equal(128_000, dto.MaxOutputTokens);

        var roundTripped = SupportedModelCatalog.FromDto(dto);
        Assert.Equal(128_000, roundTripped.MaxOutputTokens);
    }

    [Fact]
    public void MaxOutputTokens_defaults_to_null_when_unset()
    {
        var entry = new SupportedModelEntry
        {
            Id = "test-max-output-tokens-unset",
            DisplayName = "Test Model",
            Capability = ModelCapability.Chat,
            Provider = ModelProviderFamily.Xai,
            ApiBase = SupportedModelCatalog.XaiApiBase,
            EndpointPath = "chat/completions",
            RequiredEnvKeys = new List<string> { SupportedModelCatalog.XaiApiKeyEnv },
        };

        var dto = SupportedModelCatalog.ToDto(entry);
        Assert.Null(dto.MaxOutputTokens);

        var roundTripped = SupportedModelCatalog.FromDto(dto);
        Assert.Null(roundTripped.MaxOutputTokens);
    }

    [Theory]
    // xAI Grok Imagine video generation (docs.x.ai/developers/model-capabilities/video/generation):
    // aspect_ratio accepts 1:1, 16:9, 9:16, 4:3, 3:4, 3:2, 2:3, 21:9, 5:2, default 16:9.
    [InlineData("grok-imagine-video", ModelCapability.Video,
        new[] { "1:1", "16:9", "9:16", "4:3", "3:4", "3:2", "2:3", "21:9", "5:2" }, "16:9")]
    [InlineData("grok-imagine-video-1.5", ModelCapability.Video,
        new[] { "1:1", "16:9", "9:16", "4:3", "3:4", "3:2", "2:3", "21:9", "5:2" }, "16:9")]
    [InlineData("grok-imagine-video-1.5-lite", ModelCapability.Video,
        new[] { "1:1", "16:9", "9:16", "4:3", "3:4", "3:2", "2:3", "21:9", "5:2" }, "16:9")]
    // Google Veo 3.1 via Gemini API (ai.google.dev/gemini-api/docs/veo): landscape 16:9 (default)
    // or portrait 9:16 only.
    [InlineData("veo-3.1", ModelCapability.Video, new[] { "16:9", "9:16" }, "16:9")]
    // Fal.ai HunyuanVideo (fal.ai/models/fal-ai/hunyuan-video/api): aspect_ratio 16:9 or 9:16,
    // default 16:9.
    [InlineData("hunyuan-video", ModelCapability.Video, new[] { "16:9", "9:16" }, "16:9")]
    // Fal.ai Wan 2.1 image-to-video (fal.ai/models/fal-ai/wan-i2v/api): auto (infer from input
    // image, default), 16:9, 9:16, or 1:1.
    [InlineData("fal-ai/wan-2.1", ModelCapability.Video,
        new[] { "auto", "16:9", "9:16", "1:1" }, "auto")]
    public void Video_models_carry_real_per_model_aspect_ratios(
        string id, ModelCapability cap, string[] expectedSupported, string expectedDefault)
    {
        var e = SupportedModelCatalog.Find(id, cap);
        Assert.NotNull(e);
        Assert.NotNull(e!.SupportedAspectRatios);
        Assert.Equal(expectedSupported, e.SupportedAspectRatios);
        Assert.Equal(expectedDefault, e.DefaultAspectRatio);
        // Default should always be a member of the model's own supported list.
        Assert.Contains(e.DefaultAspectRatio, e.SupportedAspectRatios!);
    }

    [Fact]
    public void Unknown_video_model_throws_instead_of_synthetic_entry()
    {
        var ex = Assert.Throws<InvalidOperationException>(
            () => SupportedModelCatalog.ResolveOrDefault("totally-unknown-video-model-xyz", ModelCapability.Video));
        Assert.Contains("totally-unknown-video-model-xyz", ex.Message);
        Assert.Contains("models_catalog.json", ex.Message);
    }

    [Fact]
    public void Chat_models_leave_aspect_ratio_catalog_fields_unset()
    {
        foreach (var e in SupportedModelCatalog.ForCapability(ModelCapability.Chat, enabledOnly: false))
        {
            Assert.Null(e.SupportedAspectRatios);
            Assert.Null(e.DefaultAspectRatio);
        }
    }

    [Fact]
    public void Image_aspect_ratio_lists_keep_the_default_inside_the_list()
    {
        // Image clients do not read these fields. When docs publish a discrete enum, the
        // catalog stores it; a default must be one of the listed values.
        foreach (var e in SupportedModelCatalog.ForCapability(ModelCapability.Image, enabledOnly: false))
        {
            if (e.SupportedAspectRatios is null && e.DefaultAspectRatio is null)
                continue;
            Assert.NotNull(e.SupportedAspectRatios);
            Assert.Contains(e.DefaultAspectRatio, e.SupportedAspectRatios!);
        }
    }

    [Fact]
    public void NanoBanana21_includes_panoramic_aspect_ratios()
    {
        var e = SupportedModelCatalog.Find("gemini-nano-banana-2.1", ModelCapability.Image);
        Assert.NotNull(e);
        foreach (var ratio in new[] { "1:4", "4:1", "1:8", "8:1" })
            Assert.Contains(ratio, e!.SupportedAspectRatios!);
        Assert.Equal("1:1", e.DefaultAspectRatio);
    }

    [Fact]
    public void TaskRankings_load_from_models_catalog_json_not_csharp_defaults()
    {
        // snake_case task_rankings key in models_catalog.json must populate TaskRankings.
        Assert.True(SupportedModelCatalog.TaskRankings.Count >= 6,
            "expected task_rankings from models_catalog.json");
        Assert.True(SupportedModelCatalog.TaskRankings.ContainsKey("script_import"));
        Assert.True(SupportedModelCatalog.TaskRankings.ContainsKey("video_review"));
    }

    [Fact]
    public void ImagineVideo15_loads_reference_audio_roster()
    {
        var m = SupportedModelCatalog.Find("grok-imagine-video-1.5", ModelCapability.Video);
        Assert.NotNull(m);
        Assert.True(m!.SupportsReferenceAudios);
        Assert.Equal(3, m.MaxReferenceAudios);
        Assert.Equal(3, m.MaxSpeakersPerClip);
        Assert.Equal("720p", m.MaxResolutionWithReferences);
        Assert.Equal(0.08, m.VideoCostPerSecondByResolution!["480p"]);
        Assert.Equal(0.14, m.VideoCostPerSecondByResolution["720p"]);
        Assert.Equal(0.25, m.VideoCostPerSecondByResolution["1080p"]);
        Assert.NotNull(m.PresetVoices);
        Assert.Equal(28, m.PresetVoices!.Count);
        Assert.Equal(28, m.PresetVoices.Select(v => v.Id).Distinct(StringComparer.Ordinal).Count());

        var aurora = Assert.Single(m.PresetVoices, v => v.Id == "aurora");
        Assert.Equal("Aurora", aurora.DisplayName);
        Assert.Equal("female", aurora.Gender);
        Assert.Equal("adult", aurora.Age);
        Assert.Equal("calm", aurora.Temperament);
        Assert.Contains("composed", aurora.Tags);
        Assert.Equal("Smooth, balanced, and composed.", aurora.Description);

        var liora = Assert.Single(m.PresetVoices, v => v.Id == "liora");
        Assert.Equal("Liora", liora.DisplayName);
        Assert.Equal("female", liora.Gender);
        Assert.Equal("adult", liora.Age);
        Assert.Equal("gentle", liora.Temperament);
        Assert.Contains("soothing", liora.Tags);
        Assert.Equal("Soft, calm, and soothing.", liora.Description);
    }

    [Fact]
    public void ImagineVideo15Lite_prices_by_resolution_without_voice_lock()
    {
        // docs.x.ai/developers/pricing and /developers/models/grok-imagine-video-1.5-lite
        // (reviewed 2026-10-05): 480p $0.02/s, 720p $0.03/s, 1080p $0.14/s, input image $0.01.
        // No voice lock / reference_audios. supportsReferenceImages stays false: the catalog
        // flag is multi-plate reference conditioning, not a single start-frame image.
        var m = SupportedModelCatalog.Find("grok-imagine-video-1.5-lite", ModelCapability.Video);
        Assert.NotNull(m);
        Assert.True(m!.Enabled);
        Assert.Equal("grok", m.ProviderId);
        Assert.Equal("xAI", m.ProviderLabel);
        Assert.Equal(0.02, m.VideoCostPerSecondByResolution!["480p"]);
        Assert.Equal(0.03, m.VideoCostPerSecondByResolution["720p"]);
        Assert.Equal(0.14, m.VideoCostPerSecondByResolution["1080p"]);
        Assert.Equal(0.01, m.VideoReferenceImageCost);
        Assert.False(m.SupportsReferenceAudios);
        Assert.Null(m.MaxReferenceAudios);
        Assert.True(m.PresetVoices is null || m.PresetVoices.Count == 0);
        Assert.False(m.SupportsReferenceImages);
        Assert.Equal(0, m.MaxReferenceImages);
        Assert.False(m.SupportsVideoContinue);
        Assert.Null(m.VideoExtendCostPerSecond);
        Assert.Equal(1, m.MinClipDurationSeconds);
        Assert.Equal(15, m.MaxClipDurationSeconds);
        Assert.Equal(15, m.AbsMaxClipDurationSeconds);
        Assert.Contains("voice lock", m.Notes, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("imagine-video-1.5-extend", SupportedModelCatalog.DefaultModelIdForCapability(ModelCapability.Video));
    }

    [Fact]
    public void Other_video_models_do_not_claim_reference_audios()
    {
        // grok-imagine-video-1.5 has its own roster test. MiniMax H3 rows and PixVerse V7
        // opt into reference-audio voice lock without a preset roster.
        var referenceAudioIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "grok-imagine-video-1.5",
            "MiniMax-H3",
            "MiniMax-H3-Highspeed",
            "MiniMax-H3-Lite",
            "MiniMax-H3-Max",
            "pixverse-v7",
        };
        foreach (var e in SupportedModelCatalog.ForCapability(ModelCapability.Video, enabledOnly: false))
        {
            if (referenceAudioIds.Contains(e.Id))
                continue;
            Assert.False(e.SupportsReferenceAudios, e.Id);
            Assert.Null(e.MaxReferenceAudios);
            Assert.True(e.PresetVoices is null || e.PresetVoices.Count == 0, e.Id);
        }
    }

    // platform.minimax.io/docs/guides/video-generation (reviewed 2026-12-17):
    // prompt length ≤ 50,000 for MiniMax-H3-Max, ≤ 7,000 for the other rows.
    // platform.minimax.io/docs/pricing/overview H3 Series Extended Models:
    // MiniMax-H3-Max 1080P $0.16/s; MiniMax-H3 480P is RunningHub at $0.038/s
    // (request model=MiniMax-H3 and resolution=480P; no separate catalog row).
    // platform.minimax.io/docs/api-reference/video-generation-v2-create:
    // H3-Max 480P/768P/1080P; H3 480P/768P/2K.
    [Theory]
    [InlineData("MiniMax-H3-Max", 5, 50000, 0.074, "adaptive", "480p", 0.05, "768p", 0.08, "1080p", 0.16)]
    [InlineData("MiniMax-H3", 4, 7000, 0.04, "adaptive", "480p", 0.038, "768p", 0.08, "2k", 0.13)]
    [InlineData("MiniMax-H3-Highspeed", 4, 7000, 0.03, "adaptive", "480p", 0.04, "768p", 0.06, null, 0.0)]
    [InlineData("MiniMax-H3-Lite", 4, 7000, 0.02, "16:9", "480p", 0.025, "768p", 0.04, null, 0.0)]
    public void MiniMax_video_rows_are_disabled_opt_ins(
        string id,
        int minSeconds,
        int maxPromptLength,
        double extraImageRate,
        string defaultAspectRatio,
        string firstResolution,
        double firstRate,
        string secondResolution,
        double secondRate,
        string? thirdResolution,
        double thirdRate)
    {
        var m = SupportedModelCatalog.Find(id, ModelCapability.Video);
        Assert.NotNull(m);
        Assert.False(m!.Enabled);
        Assert.Equal("minimax", m.ProviderId);
        Assert.Equal("MiniMax", m.ProviderLabel);
        Assert.Contains("MINIMAX_API_KEY", m.RequiredEnvKeys);
        Assert.False(m.SupportsVideoContinue);
        Assert.True(m.SupportsReferenceImages);
        Assert.Equal(9, m.MaxReferenceImages);
        Assert.True(m.SupportsReferenceAudios);
        Assert.Equal(3, m.MaxReferenceAudios);
        Assert.True(m.PresetVoices is null || m.PresetVoices.Count == 0);
        Assert.Equal(3, m.MaxSpeakersPerClip);
        Assert.Equal(minSeconds, m.MinClipDurationSeconds);
        Assert.Equal(15, m.MaxClipDurationSeconds);
        Assert.Equal(15, m.AbsMaxClipDurationSeconds);
        Assert.Equal(maxPromptLength, m.MaxPromptLength);
        Assert.Equal(extraImageRate, m.VideoReferenceImageCost);
        var rates = m.VideoCostPerSecondByResolution!;
        Assert.Equal(firstRate, rates[firstResolution]);
        Assert.Equal(secondRate, rates[secondResolution]);
        if (thirdResolution is null)
        {
            Assert.Equal(2, rates.Count);
        }
        else
        {
            Assert.Equal(thirdRate, rates[thirdResolution]);
            Assert.Equal(3, rates.Count);
        }
        Assert.Contains(defaultAspectRatio, m.SupportedAspectRatios!);
        Assert.Equal(defaultAspectRatio, m.DefaultAspectRatio);
        if (defaultAspectRatio != "adaptive")
            Assert.DoesNotContain("adaptive", m.SupportedAspectRatios!);
        Assert.False(string.IsNullOrWhiteSpace(m.Notes));
        Assert.Contains("MINIMAX_API_KEY", m.Notes, StringComparison.Ordinal);

        Assert.Equal("imagine-video-1.5-extend", SupportedModelCatalog.DefaultModelIdForCapability(ModelCapability.Video));
        Assert.DoesNotContain(
            SupportedModelCatalog.ForCapability(ModelCapability.Video),
            e => e.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void PixVerse_v7_row_is_a_disabled_opt_in()
    {
        // docs.platform.pixverse.ai pricing + Fusion / text / image / extend, reviewed 2026-12-16.
        // Disabled until an IVideoClient exists for providerId pixverse. Provider family falls
        // back to Xai because ModelProviderFamily has no PixVerse member.
        var m = SupportedModelCatalog.Find("pixverse-v7", ModelCapability.Video);
        Assert.NotNull(m);
        Assert.False(m!.Enabled);
        Assert.Equal("PixVerse", m.ProviderName);
        Assert.Equal(ModelProviderFamily.Xai, m.Provider);
        Assert.Equal("pixverse", m.ProviderId);
        Assert.Equal("PixVerse", m.ProviderLabel);
        Assert.Equal("https://app-api.pixverse.ai", m.ApiBase);
        Assert.Equal("openapi/v2/video/fusion/generate", m.EndpointPath);
        Assert.Contains("PIXVERSE_API_KEY", m.RequiredEnvKeys);
        Assert.False(m.SupportsVideoContinue);
        Assert.Null(m.VideoExtendCostPerSecond);
        Assert.True(m.SupportsReferenceImages);
        Assert.Equal(30, m.MaxReferenceImages);
        Assert.True(m.SupportsReferenceAudios);
        Assert.Equal(5, m.MaxReferenceAudios);
        Assert.True(m.PresetVoices is null || m.PresetVoices.Count == 0);
        Assert.Null(m.MaxSpeakersPerClip);
        Assert.Null(m.MaxPromptLength);
        Assert.Equal(3, m.MinClipDurationSeconds);
        Assert.Equal(60, m.MaxClipDurationSeconds);
        Assert.Equal(60, m.AbsMaxClipDurationSeconds);
        Assert.Equal(0.0, m.VideoReferenceImageCost);
        Assert.Equal(0.036, m.VideoCostPerSecondByResolution!["480p"]);
        Assert.Equal(0.071, m.VideoCostPerSecondByResolution["720p"]);
        Assert.Equal(0.142, m.VideoCostPerSecondByResolution["1080p"]);
        Assert.Equal(0.267, m.VideoCostPerSecondByResolution["2k"]);
        Assert.Equal(4, m.VideoCostPerSecondByResolution.Count);
        Assert.Equal("16:9", m.DefaultAspectRatio);
        Assert.Contains("auto", m.SupportedAspectRatios!);
        Assert.Contains("21:9", m.SupportedAspectRatios!);
        Assert.Contains("model v7", m.Notes, StringComparison.Ordinal);
        Assert.Contains("no IVideoClient", m.Notes, StringComparison.Ordinal);
        Assert.Contains("PIXVERSE_API_KEY", m.Notes, StringComparison.Ordinal);
        Assert.True(SupportedModelCatalog.IsKnownProviderId("pixverse"));
        Assert.Equal("PixVerse", SupportedModelCatalog.ProviderLabelFor("pixverse"));

        Assert.Equal("imagine-video-1.5-extend", SupportedModelCatalog.DefaultModelIdForCapability(ModelCapability.Video));
        Assert.DoesNotContain(
            SupportedModelCatalog.ForCapability(ModelCapability.Video),
            e => e.Id.Equals("pixverse-v7", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Reference_audios_round_trip_through_ToDto_and_FromDto()
    {
        var entry = SupportedModelCatalog.Find("grok-imagine-video-1.5", ModelCapability.Video);
        Assert.NotNull(entry);
        Assert.False(new SupportedModelEntry
        {
            Id = "unset-reference-audios",
            DisplayName = "Unset",
            Capability = ModelCapability.Video,
            Provider = ModelProviderFamily.Xai,
            ApiBase = SupportedModelCatalog.XaiApiBase,
            EndpointPath = "videos/generations",
            RequiredEnvKeys = Array.Empty<string>(),
        }.SupportsReferenceAudios);
        Assert.False(new SupportedModelDto().SupportsReferenceAudios);

        var dto = SupportedModelCatalog.ToDto(entry!);
        Assert.True(dto.SupportsReferenceAudios);
        Assert.Equal(3, dto.MaxReferenceAudios);
        Assert.Equal(28, dto.PresetVoices!.Count);
        Assert.Contains(dto.PresetVoices, v => v.Id == "aurora");
        Assert.Contains(dto.PresetVoices, v => v.Id == "liora");

        var back = SupportedModelCatalog.FromDto(dto);
        Assert.True(back.SupportsReferenceAudios);
        Assert.Equal(3, back.MaxReferenceAudios);
        Assert.Equal(3, dto.MaxSpeakersPerClip);
        Assert.Equal("720p", dto.MaxResolutionWithReferences);
        Assert.Equal(28, back.PresetVoices!.Count);
        Assert.Equal(entry.PresetVoices!.Select(v => v.Id), back.PresetVoices.Select(v => v.Id));
        var aurora = Assert.Single(back.PresetVoices, v => v.Id == "aurora");
        Assert.Equal("Aurora", aurora.DisplayName);
        Assert.Equal(entry.PresetVoices!.Single(v => v.Id == "aurora").Tags, aurora.Tags);
    }
}
