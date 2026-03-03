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
    private readonly ILogger<FlyersController> _logger;

    public FlyersController(IFlyerParserService parser, ILogger<FlyersController> logger)
    {
        _parser = parser;
        _logger = logger;
    }

    [HttpPost("parse")]
    [RequestSizeLimit(MaxBytes)]
    [Consumes("multipart/form-data")]
    [ProducesResponseType(typeof(FlyerParseResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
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

        try
        {
            var result = await _parser.ParseAsync(ms.ToArray(), request.Image.ContentType, ct);
            return Ok(result);
        }
        catch (OpenAiApiException ex)
        {
            // Map upstream errors to a sane HTTP response for clients.
            // 400: schema/payload issue (developer action)
            // 401/403: auth/billing/action needed
            // 429: rate-limit/quota
            // 5xx: upstream issues -> 503
            var status = ex.StatusCode switch
            {
                400 => StatusCodes.Status400BadRequest,
                401 => StatusCodes.Status401Unauthorized,
                403 => StatusCodes.Status403Forbidden,
                404 => StatusCodes.Status502BadGateway,
                408 => StatusCodes.Status503ServiceUnavailable,
                409 => StatusCodes.Status503ServiceUnavailable,
                429 => StatusCodes.Status429TooManyRequests,
                >= 500 and < 600 => StatusCodes.Status503ServiceUnavailable,
                _ => StatusCodes.Status503ServiceUnavailable
            };

            _logger.LogError(ex, "OpenAI request failed. Status={Status} RequestId={RequestId}", ex.StatusCode, ex.RequestId);

            var details = new ProblemDetails
            {
                Title = "OpenAI request failed",
                Status = status,
                Detail = BuildDetail(ex)
            };

            return StatusCode(status, details);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "Network error while calling OpenAI.");
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new ProblemDetails
            {
                Title = "OpenAI upstream unavailable",
                Status = StatusCodes.Status503ServiceUnavailable,
                Detail = ex.Message
            });
        }
    }

    private static string BuildDetail(OpenAiApiException ex)
    {
        // Keep the response body short in the client response (avoid flooding logs/UI).
        var body = ex.ResponseBody ?? "";
        if (body.Length > 4000)
            body = body[..4000] + "…(truncated)";

        var ridPart = string.IsNullOrWhiteSpace(ex.RequestId) ? "" : $" (requestId={ex.RequestId})";
        if (string.IsNullOrWhiteSpace(body))
            return ex.Message + ridPart;

        return ex.Message + ridPart + "\n\nOpenAI response body:\n" + body;
    }
}
