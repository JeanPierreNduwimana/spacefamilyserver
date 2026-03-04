namespace SpaceFamilyServer.Api.Options;

public sealed class OpenAiOptions
{
    public const string SectionName = "OpenAI";

    public string ApiKey { get; init; } = "";
    public string Model { get; init; } = "gpt-4o-mini";

    /// <summary>
    /// Base URL for the OpenAI API. Can be either:
    /// - https://api.openai.com
    /// - https://api.openai.com/v1
    /// - https://api.openai.com/v1/
    /// </summary>
    public string BaseUrl { get; init; } = "https://api.openai.com/v1/";

    public int RequestTimeoutSeconds { get; init; } = 60;

    /// <summary>
    /// Sampling temperature (0..2). Lower = more deterministic.
    /// </summary>
    public double Temperature { get; init; } = 0.0;

    /// <summary>
    /// Max output tokens for the Responses API.
    /// </summary>
    public int MaxOutputTokens { get; init; } = 5000;
}
