namespace SpaceFamilyServer.Api.Options;

public sealed class FlyersScraperOptions
{
    public const string SectionName = "FlyersScraper";

    /// <summary>
    /// Base URL for circulaires.com.
    /// </summary>
    public string BaseUrl { get; init; } = "https://www.circulaires.com/";

    /// <summary>
    /// A realistic User-Agent helps avoid some basic anti-bot filters.
    /// </summary>
    public string UserAgent { get; init; } =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36";

    /// <summary>
    /// Maximum number of HTML pages to traverse when collecting image links.
    /// </summary>
    public int MaxPagesToVisit { get; init; } = 50;

    /// <summary>
    /// Small delay between HTML requests to be polite.
    /// </summary>
    public int DelayBetweenRequestsMs { get; init; } = 150;
}
