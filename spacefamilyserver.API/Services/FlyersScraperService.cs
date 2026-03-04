using System.Linq;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using Microsoft.Extensions.Options;
using SpaceFamilyServer.Api.Dtos;
using SpaceFamilyServer.Api.Options;
using SpaceFamilyServer.Api.Services;

namespace SpaceFamilyServer.API.Services;

public sealed class FlyersScraperService : IFlyersScraperService
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly FlyersScraperOptions _options;
    private readonly ILogger<FlyersScraperService> _logger;
    private readonly HtmlParser _parser = new();

    public FlyersScraperService(
        IHttpClientFactory httpClientFactory,
        IOptions<FlyersScraperOptions> options,
        ILogger<FlyersScraperService> logger)
    {
        _httpClientFactory = httpClientFactory;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<FlyerImagesResponse> GetCurrentFlyerImageUrlsAsync(string storeSlug, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(storeSlug))
            throw new FlyerScraperException("storeSlug is required.", 400);

        storeSlug = storeSlug.Trim().Trim('/');

        var baseUri = new Uri(_options.BaseUrl.TrimEnd('/') + "/");
        var storeHome = new Uri(baseUri, storeSlug + "/");

        var storeDoc = await GetHtmlAsync(storeHome, ct);
        var versionImageUrl = FindVersionImageUrl(storeDoc, storeHome);
        if (versionImageUrl is null)
            throw new FlyerScraperException($"Could not find 'Version image' link on {storeHome}.", 502);

        // BFS across flyer HTML pages to collect all image URLs.
        var pagesVisited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<Uri>();
        queue.Enqueue(versionImageUrl);

        var imageUrlSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var imageUrls = new List<string>();

        while (queue.Count > 0 && pagesVisited.Count < Math.Max(1, _options.MaxPagesToVisit))
        {
            ct.ThrowIfCancellationRequested();

            var pageUrl = queue.Dequeue();
            var pageKey = NormalizeKey(pageUrl);
            if (!pagesVisited.Add(pageKey))
                continue;

            IDocument doc;
            try
            {
                doc = await GetHtmlAsync(pageUrl, ct);
            }
            catch (FlyerScraperException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to fetch flyer page: {Url}", pageUrl);
                continue;
            }

            // 1) Collect image links (anchors with visible text "Image")
            foreach (var imgLink in ExtractImageLinks(doc, pageUrl))
            {
                var key = NormalizeKey(imgLink);
                if (imageUrlSet.Add(key))
                    imageUrls.Add(imgLink.ToString());
            }

            // 2) Traverse pagination links to visit all pages
            foreach (var nextPage in ExtractFlyerPageLinks(doc, pageUrl))
            {
                var nextKey = NormalizeKey(nextPage);
                if (!pagesVisited.Contains(nextKey))
                    queue.Enqueue(nextPage);
            }

            if (_options.DelayBetweenRequestsMs > 0)
                await Task.Delay(_options.DelayBetweenRequestsMs, ct);
        }

        return new FlyerImagesResponse
        {
            StoreSlug = storeSlug,
            VersionImageUrl = versionImageUrl.ToString(),
            ImageUrls = imageUrls,
            PagesVisited = pagesVisited.Count
        };
    }

    private async Task<IDocument> GetHtmlAsync(Uri url, CancellationToken ct)
    {
        var client = _httpClientFactory.CreateClient("Flyers");

        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("Accept-Language", "fr-CA,fr;q=0.9,en;q=0.8");

        using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!resp.IsSuccessStatusCode)
        {
            var code = (int)resp.StatusCode;
            throw new FlyerScraperException($"Website returned HTTP {code} for {url}.", code);
        }

        var html = await resp.Content.ReadAsStringAsync(ct);
        return await _parser.ParseDocumentAsync(html, ct);
    }

    private static Uri? FindVersionImageUrl(IDocument storeDoc, Uri storeHome)
    {
        // Typical label examples:
        // - "Circulaire Maxi Version image"
        // - "Circulaire Tigre Géant Version image"
        // We'll match on "Version image" primarily.
        var links = storeDoc.QuerySelectorAll("a")
            .Select(a => new
            {
                Text = (a.TextContent ?? string.Empty).Trim(),
                Href = a.GetAttribute("href")
            })
            .Where(x => !string.IsNullOrWhiteSpace(x.Href));

        var match = links.FirstOrDefault(x => x.Text.Contains("Version image", StringComparison.OrdinalIgnoreCase))
                    ?? links.FirstOrDefault(x => x.Text.Contains("en images", StringComparison.OrdinalIgnoreCase));

        if (match is null)
            return null;

        return ToAbsoluteUri(storeHome, match.Href!);
    }

    private static IEnumerable<Uri> ExtractImageLinks(IDocument doc, Uri baseUrl)
    {
        foreach (var a in doc.QuerySelectorAll("a"))
        {
            var href = a.GetAttribute("href");
            if (string.IsNullOrWhiteSpace(href))
                continue;

            var abs = ToAbsoluteUri(baseUrl, href);

            // Match the actual flyer image endpoints used by circulaires.com
            // Example: /maxi/circulaire/index.do?flyer=...&str=...
            var isFlyerImageEndpoint =
                abs.Host.Contains("circulaires.com", StringComparison.OrdinalIgnoreCase)
                && abs.AbsolutePath.Contains("/circulaire/index.do", StringComparison.OrdinalIgnoreCase)
                && abs.Query.Contains("flyer=", StringComparison.OrdinalIgnoreCase);

            if (isFlyerImageEndpoint)
                yield return abs;
        }
    }

    private static IEnumerable<Uri> ExtractFlyerPageLinks(IDocument doc, Uri baseUrl)
    {
        foreach (var a in doc.QuerySelectorAll("a"))
        {
            var href = a.GetAttribute("href");
            if (string.IsNullOrWhiteSpace(href))
                continue;

            var text = (a.TextContent ?? string.Empty).Trim();

            // Exclude "Image" links (those are the flyer images we want to download).
            if (text.Equals("Image", StringComparison.OrdinalIgnoreCase))
                continue;

            // Only keep obvious navigation anchors (page numbers + prev/next).
            var isNav = IsDigitsOnly(text)
                        || text.Contains("Page", StringComparison.OrdinalIgnoreCase)
                        || text.Contains("<<", StringComparison.OrdinalIgnoreCase)
                        || text.Contains(">>", StringComparison.OrdinalIgnoreCase);

            if (!isNav)
                continue;

            var abs = ToAbsoluteUri(baseUrl, href);

            // Stay within circulaires.com flyer pages.
            if (!abs.Host.Contains("circulaires.com", StringComparison.OrdinalIgnoreCase))
                continue;
            if (!abs.AbsolutePath.Contains("/circulaire/", StringComparison.OrdinalIgnoreCase))
                continue;
            if (abs.Host.StartsWith("archive.", StringComparison.OrdinalIgnoreCase))
                continue;

            // Skip "next week" host (v.circulaires.com) for now; we only want current flyer.
            if (abs.Host.StartsWith("v.", StringComparison.OrdinalIgnoreCase))
                continue;

            yield return abs;
        }
    }

    private static Uri ToAbsoluteUri(Uri baseUrl, string href)
    {
        href = href.Trim();

        if (href.StartsWith("//", StringComparison.Ordinal))
            return new Uri(baseUrl.Scheme + ":" + href);

        if (Uri.TryCreate(href, UriKind.Absolute, out var abs))
            return abs;

        return new Uri(baseUrl, href);
    }

    private static bool IsDigitsOnly(string s)
        => s.Length > 0 && s.All(char.IsDigit);

    private static string NormalizeKey(Uri u)
        => u.GetLeftPart(UriPartial.Path) + (string.IsNullOrWhiteSpace(u.Query) ? "" : u.Query);
}
