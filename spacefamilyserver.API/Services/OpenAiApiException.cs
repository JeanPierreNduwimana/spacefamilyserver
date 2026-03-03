namespace SpaceFamilyServer.Api.Services;

public sealed class OpenAiApiException : Exception
{
    public int StatusCode { get; }
    public string? RequestId { get; }
    public string? ResponseBody { get; }

    public OpenAiApiException(int statusCode, string message, string? requestId = null, string? responseBody = null, Exception? inner = null)
        : base(message, inner)
    {
        StatusCode = statusCode;
        RequestId = requestId;
        ResponseBody = responseBody;
    }
}
