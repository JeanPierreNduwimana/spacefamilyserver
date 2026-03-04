using SpaceFamilyServer.Api.Dtos;
using SpaceFamilyServer.Api.Services;
using Microsoft.AspNetCore.Mvc;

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

    public FlyersController(IFlyerParserService parser)
    {
        _parser = parser;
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
}
