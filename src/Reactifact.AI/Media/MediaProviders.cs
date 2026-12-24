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

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
}
