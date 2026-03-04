namespace SpaceFamilyServer.Api.Dtos;

public sealed class FlyerImagesResponse
{
    public required string StoreSlug { get; init; }
    public required string VersionImageUrl { get; init; }
    public required List<string> ImageUrls { get; init; }
    public required int PagesVisited { get; init; }
}
