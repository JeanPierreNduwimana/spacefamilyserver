namespace SpaceFamilyServer.Api.Services;

public sealed class OpenAiApiException : Exception
{
    public OpenAiApiException(int statusCode, string? requestId, string? responseBody, string message)
        : base(message)
    {
        StatusCode = statusCode;
        RequestId = requestId;
        ResponseBody = responseBody;
    }

    public int StatusCode { get; }
    public string? RequestId { get; }
    public string? ResponseBody { get; }
}
