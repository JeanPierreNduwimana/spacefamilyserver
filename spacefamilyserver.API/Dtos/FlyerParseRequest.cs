using Microsoft.AspNetCore.Http;

namespace SpaceFamilyServer.Api.Dtos;

public sealed class FlyerParseRequest
{
    /// <summary>
    /// Flyer image to parse (JPEG/PNG/WEBP).
    /// </summary>
    public required IFormFile Image { get; init; }
}
