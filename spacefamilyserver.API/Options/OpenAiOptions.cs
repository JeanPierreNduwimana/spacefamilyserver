namespace SpaceFamilyServer.Api.Options;

public sealed class OpenAiOptions
{
    public const string SectionName = "OpenAI";

    public string ApiKey { get; init; } = "";
    public string Model { get; init; } = "gpt-4o-mini";
    public string BaseUrl { get; init; } = "https://api.openai.com/v1/";
    public int RequestTimeoutSeconds { get; init; } = 60;
}
