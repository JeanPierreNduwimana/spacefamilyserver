using SpaceFamilyServer.Api.Dtos;
using SpaceFamilyServer.Api.Services;
using Microsoft.AspNetCore.Mvc;
using SpaceFamilyServer.API.Services;
using Google.Cloud.Firestore;

namespace SpaceFamilyServer.Api.Controllers;

[ApiController]
[Route("api/flyers")]
public sealed class FlyersController : ControllerBase
{
    private static readonly HashSet<string> AllowedTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "image/jpeg",
        "image/png",
        "image/webp"
    };

    private const long MaxBytes = 15L * 1024 * 1024;

    private readonly IFlyerParserService _parser;
    private readonly IFlyersScraperService _scraper;


    public FlyersController(IFlyerParserService parser, IFlyersScraperService scraper)
    {
        _parser = parser;
        _scraper = scraper;
    }

    [HttpPost("parse")]
    [RequestSizeLimit(MaxBytes)]
    [Consumes("multipart/form-data")]
    [ProducesResponseType(typeof(FlyerParseResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<FlyerParseResponse>> Parse([FromForm] FlyerParseRequest request, CancellationToken ct)
    {
        if (request.Image is null || request.Image.Length == 0)
            return ValidationProblem("Image is required.");

        if (request.Image.Length > MaxBytes)
            return ValidationProblem($"Image is too large. Max is {MaxBytes / (1024 * 1024)} MB.");

        if (!AllowedTypes.Contains(request.Image.ContentType))
            return ValidationProblem($"Unsupported image type '{request.Image.ContentType}'. Allowed: jpeg, png, webp.");

        await using var stream = request.Image.OpenReadStream();
        using var ms = new MemoryStream();
        await stream.CopyToAsync(ms, ct);

        var bytes = ms.ToArray();
        try
        {
            var result = await _parser.ParseAsync(bytes, request.Image.ContentType, ct);
            return Ok(result);
        }
        catch (OpenAiApiException ex)
        {
            // Map upstream errors to appropriate HTTP status codes
            var status = ex.StatusCode >= 500
                ? StatusCodes.Status503ServiceUnavailable
                : ex.StatusCode;

            var detail =
                $"{ex.Message} (requestId={ex.RequestId})\n\n" +
                "OpenAI response body:\n" +
                (string.IsNullOrWhiteSpace(ex.ResponseBody) ? "<empty>" : ex.ResponseBody);

            return StatusCode(status, Problem(
                title: "OpenAI request failed",
                detail: detail,
                statusCode: status
            ));
        }
        catch (HttpRequestException ex)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, Problem(
                title: "OpenAI request failed",
                detail: ex.Message,
                statusCode: StatusCodes.Status503ServiceUnavailable
            ));
        }
    }

    /// <summary>
    /// Returns the list of image URLs (one per flyer page) for the store's current flyer.
    /// Example: GET /api/flyers/maxi/flyer-images
    /// </summary>
    [HttpGet("{storeSlug}/flyer-images")]
    [ProducesResponseType(typeof(FlyerImagesResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status502BadGateway)]
    public async Task<ActionResult<FlyerImagesResponse>> GetFlyerImages(string storeSlug, CancellationToken ct)
    {
        try
        {
            var result = await _scraper.GetCurrentFlyerImageUrlsAsync(storeSlug, ct);
            return Ok(result);
        }
        catch (FlyerScraperException ex)
        {
            var status = ex.StatusCode is >= 400 and <= 599 ? ex.StatusCode : StatusCodes.Status502BadGateway;
            return StatusCode(status, Problem(
                title: "scraping failed",
                detail: ex.Message,
                statusCode: status
            ));
        }
        catch (HttpRequestException ex)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, Problem(
                title: "request failed",
                detail: ex.Message,
                statusCode: StatusCodes.Status503ServiceUnavailable
            ));
        }
    }

    [HttpGet("firestore-test")]
    public async Task<IActionResult> FirestoreTest([FromServices] FirestoreDb db)
    {
        var doc = db.Collection("test").Document("connection");

        await doc.SetAsync(new
        {
            message = "Firestore connection OK",
            timestamp = Timestamp.GetCurrentTimestamp()
        });

        return Ok("Firestore write success");
    }

}
