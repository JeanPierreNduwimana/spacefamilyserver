using SpaceFamilyServer.Api.Dtos;

namespace SpaceFamilyServer.Api.Services;

public interface IFlyerParserService
{
    Task<FlyerParseResponse> ParseAsync(byte[] imageBytes, string contentType, CancellationToken ct);
}
