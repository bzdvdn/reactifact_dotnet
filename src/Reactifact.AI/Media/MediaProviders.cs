namespace Reactifact.AI;

/// <summary>Environment factories for optional image, speech and transcription providers.</summary>
public static class MediaProviders
{
    /// <summary>Builds an image provider from <c>IMAGE_*</c>/<c>OPENROUTER_*</c>, or returns null without a key.</summary>
    public static OpenAICompatibleImageProvider? ImageFromEnvironment(
        string? apiKey = null,
        string? baseUrl = null,
        string? model = null)
    {
        var key = FirstNonEmpty(apiKey, Environment.GetEnvironmentVariable("IMAGE_API_KEY"),
            Environment.GetEnvironmentVariable("OPENROUTER_API_KEY"));
        if (key is null)
        {
            return null;
        }
        return new OpenAICompatibleImageProvider(
            baseUrl: FirstNonEmpty(baseUrl, Environment.GetEnvironmentVariable("IMAGE_BASE_URL")) ?? "https://openrouter.ai/api/v1",
            apiKey: key,
            model: FirstNonEmpty(model, Environment.GetEnvironmentVariable("IMAGE_MODEL")) ?? "google/gemini-3-pro-create-image-plus");
    }

    /// <summary>Builds a TTS provider from <c>SPEECH_*</c>/<c>OPENAI_API_KEY</c>, or returns null without a key.</summary>
    public static OpenAICompatibleSpeechProvider? SpeechFromEnvironment(
        string? apiKey = null,
        string? baseUrl = null,
        string? model = null,
        string? voice = null)
    {
        var key = FirstNonEmpty(apiKey, Environment.GetEnvironmentVariable("SPEECH_API_KEY"),
            Environment.GetEnvironmentVariable("OPENAI_API_KEY"));
        if (key is null)
        {
            return null;
        }
        return new OpenAICompatibleSpeechProvider(
            baseUrl: FirstNonEmpty(baseUrl, Environment.GetEnvironmentVariable("SPEECH_BASE_URL")) ?? "https://api.openai.com/v1",
            apiKey: key,
            model: FirstNonEmpty(model, Environment.GetEnvironmentVariable("SPEECH_MODEL")) ?? "tts-1",
            voice: FirstNonEmpty(voice, Environment.GetEnvironmentVariable("SPEECH_VOICE")) ?? "alloy");
    }

    /// <summary>Builds an STT provider from <c>TRANSCRIBER_*</c>/<c>OPENAI_API_KEY</c>, or returns null without a key.</summary>
    public static OpenAICompatibleTranscriber? TranscriberFromEnvironment(
        string? apiKey = null,
        string? baseUrl = null,
        string? model = null)
    {
        var key = FirstNonEmpty(apiKey, Environment.GetEnvironmentVariable("TRANSCRIBER_API_KEY"),
            Environment.GetEnvironmentVariable("OPENAI_API_KEY"));
        if (key is null)
        {
            return null;
        }
        return new OpenAICompatibleTranscriber(
            baseUrl: FirstNonEmpty(baseUrl, Environment.GetEnvironmentVariable("TRANSCRIBER_BASE_URL")) ?? "https://api.openai.com/v1",
            apiKey: key,
            model: FirstNonEmpty(model, Environment.GetEnvironmentVariable("TRANSCRIBER_MODEL")) ?? "whisper-1");
    }

    /// <summary>Builds a video provider from <c>VIDEO_PROVIDER</c> (sora/runway/luma/openrouter) and env keys, or returns null without a key.</summary>
    public static VideoProvider? VideoFromEnvironment(
        string? provider = null,
        string? apiKey = null,
        string? baseUrl = null,
        string? model = null)
    {
        var name = (FirstNonEmpty(provider, Environment.GetEnvironmentVariable("VIDEO_PROVIDER")) ?? "sora").ToLowerInvariant();
        var key = FirstNonEmpty(
            apiKey,
            Environment.GetEnvironmentVariable("VIDEO_API_KEY"),
            Environment.GetEnvironmentVariable($"{name.ToUpperInvariant()}_API_KEY"),
            name == "openrouter" ? Environment.GetEnvironmentVariable("OPENROUTER_API_KEY") : null,
            Environment.GetEnvironmentVariable("OPENAI_API_KEY"));
        if (key is null)
        {
            return null;
        }
        baseUrl = FirstNonEmpty(baseUrl, Environment.GetEnvironmentVariable("VIDEO_BASE_URL"));
        model = FirstNonEmpty(model, Environment.GetEnvironmentVariable("VIDEO_MODEL"));
        return name switch
        {
            "runway" => new RunwayVideoProvider(key, model ?? "gen3a_turbo", baseUrl ?? "https://api.dev.runwayml.com/v1"),
            "luma" => new LumaVideoProvider(key, model ?? "ray-2", baseUrl ?? "https://api.lumalabs.ai/dream-machine/v1"),
            "openrouter" => new OpenRouterVideoProvider(key, model ?? "openai/sora-2", baseUrl ?? "https://openrouter.ai/api/v1"),
            _ => new SoraVideoProvider(key, model ?? "sora-1", baseUrl ?? "https://api.openai.com/v1"),
        };
    }

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
}
