namespace SpaceFamilyServer.Api.Services;

public sealed class FlyerScraperException : Exception
{
    public int StatusCode { get; }

    public FlyerScraperException(string message, int statusCode = 500, Exception? innerException = null)
        : base(message, innerException)
    {
        StatusCode = statusCode;
    }
}
