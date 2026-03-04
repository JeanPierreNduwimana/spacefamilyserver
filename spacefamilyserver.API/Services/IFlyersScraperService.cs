using SpaceFamilyServer.Api.Dtos;

namespace SpaceFamilyServer.API.Services;

public interface IFlyersScraperService
{
    /// <summary>
    /// Collects all page image URLs for the current flyer of the given store.
    /// </summary>
    Task<FlyerImagesResponse> GetCurrentFlyerImageUrlsAsync(string storeSlug, CancellationToken ct);
}
