using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Linq;
using Microsoft.Extensions.Options;
using SpaceFamilyServer.Api.Dtos;
using SpaceFamilyServer.Api.Options;

namespace SpaceFamilyServer.Api.Services;

public sealed class OpenAiFlyerParserService : IFlyerParserService
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly OpenAiOptions _options;
    private readonly ILogger<OpenAiFlyerParserService> _logger;

    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    public OpenAiFlyerParserService(
        IHttpClientFactory httpClientFactory,
        IOptions<OpenAiOptions> options,
        ILogger<OpenAiFlyerParserService> logger)
    {
        _httpClientFactory = httpClientFactory;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<FlyerParseResponse> ParseAsync(byte[] imageBytes, string contentType, CancellationToken ct)
    {
        // Convert image to data URL for the Responses API vision input.
        var base64 = Convert.ToBase64String(imageBytes);
        var dataUrl = $"data:{contentType};base64,{base64}";

        // Structured Outputs (JSON Schema) in strict mode:
        // - Every object MUST set additionalProperties=false.
        // - Every object MUST include a 'required' array listing EVERY key in 'properties'.
        //   Optional fields are represented as unions with null (anyOf).
        // Docs: Structured outputs + Responses API. See also "all fields must be required" note. 
        // https://developers.openai.com/api/docs/guides/structured-outputs/
        static Dictionary<string, object> AnyOf(params object[] schemas)
            => new() { ["anyOf"] = schemas };

        static Dictionary<string, object> NullableString(string? description = null)
        {
            var dict = AnyOf(
                new Dictionary<string, object> { ["type"] = "string" },
                new Dictionary<string, object> { ["type"] = "null" }
            );
            if (!string.IsNullOrWhiteSpace(description))
                dict["description"] = description!;
            return dict;
        }

        static Dictionary<string, object> NullableNumber(string? description = null)
        {
            var dict = AnyOf(
                new Dictionary<string, object> { ["type"] = "number" },
                new Dictionary<string, object> { ["type"] = "null" }
            );
            if (!string.IsNullOrWhiteSpace(description))
                dict["description"] = description!;
            return dict;
        }

        static Dictionary<string, object> NullableInteger(int min, int max, string? description = null)
        {
            var dict = AnyOf(
                new Dictionary<string, object> { ["type"] = "integer", ["minimum"] = min, ["maximum"] = max },
                new Dictionary<string, object> { ["type"] = "null" }
            );
            if (!string.IsNullOrWhiteSpace(description))
                dict["description"] = description!;
            return dict;
        }

        var schema = new Dictionary<string, object>
        {
            ["type"] = "object",
            ["additionalProperties"] = false,
            ["required"] = new object[] { "metadata", "items", "warnings" },
            ["properties"] = new Dictionary<string, object>
            {
                ["metadata"] = new Dictionary<string, object>
                {
                    ["type"] = "object",
                    ["additionalProperties"] = false,
                    // required must list EVERY property key (strict mode)
                    ["required"] = new object[] { "store", "region", "validFrom", "validTo", "language", "currency" },
                    ["properties"] = new Dictionary<string, object>
                    {
                        ["store"] = NullableString("Store/brand if visible, otherwise null"),
                        ["region"] = NullableString("Region if visible, otherwise null (e.g., QC)"),
                        ["validFrom"] = NullableString("YYYY-MM-DD or null"),
                        ["validTo"] = NullableString("YYYY-MM-DD or null"),
                        ["language"] = NullableString("fr|en|mixed|null"),
                        ["currency"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "e.g., CAD" }
                    }
                },
                ["items"] = new Dictionary<string, object>
                {
                    ["type"] = "array",
                    ["items"] = new Dictionary<string, object>
                    {
                        ["type"] = "object",
                        ["additionalProperties"] = false,
                        // required must list EVERY property key (strict mode)
                        ["required"] = new object[] { "title", "brand", "price", "priceText", "unit", "size", "promoType", "notes", "confidence" },
                        ["properties"] = new Dictionary<string, object>
                        {
                            ["title"] = new Dictionary<string, object> { ["type"] = "string" },
                            ["brand"] = NullableString(),
                            ["price"] = NullableNumber("Single clear price amount, otherwise null"),
                            ["priceText"] = NullableString("Raw price text for multi-buy/ambiguous prices"),
                            ["unit"] = NullableString("lb|kg|ea|pack|..."),
                            ["size"] = NullableString("e.g., 454 g, 2 L"),
                            ["promoType"] = NullableString("deal|multi-buy|member|..."),
                            ["notes"] = NullableString("Any fine print/caveats"),
                            ["confidence"] = NullableInteger(0, 100, "0-100 confidence")
                        }
                    }
                },
                ["warnings"] = new Dictionary<string, object>
                {
                    ["type"] = "array",
                    ["items"] = new Dictionary<string, object> { ["type"] = "string" }
                }
            }
        };

        var payload = new
        {
            model = _options.Model,
            store = false,
            input = new object[]
            {
                new
                {
                    role = "user",
                    content = new object[]
                    {
                        new
                        {
                            type = "input_text",
                            text =
@"You are extracting structured data from a grocery flyer image.
Return JSON that matches the provided schema EXACTLY.

Rules:
- Prefer numeric price in 'price' when it is a single clear amount (e.g., 3.99).
- If price is multi-buy or ambiguous (e.g., '2/5$' or '99¢/lb'), keep price=null and put the raw in priceText.
- Use ISO dates (YYYY-MM-DD) if you can infer the flyer validity range, otherwise null.
- Currency: assume CAD unless clearly stated otherwise.
- Confidence: 0-100 based on how clear the item/price is.
- Put any uncertainty or missing sections into warnings."
                        },
                        new
                        {
                            type = "input_image",
                            image_url = dataUrl,
                            detail = "high"
                        }
                    }
                }
            },
            // Responses API structured outputs: use text.format (NOT response_format).
            text = new
            {
                format = new
                {
                    type = "json_schema",
                    name = "flyer_parse",
                    strict = true,
                    schema
                }
            }
        };

        var client = _httpClientFactory.CreateClient("OpenAI");

        using var req = new HttpRequestMessage(HttpMethod.Post, "responses")
        {
            Content = JsonContent.Create(payload)
        };

        using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);

        string respBody = "";
        try
        {
            respBody = await resp.Content.ReadAsStringAsync(ct);
        }
        catch (HttpRequestException ex)
        {
            var rid = TryGetRequestId(resp);
            _logger.LogError(ex,
                "OpenAI response stream ended prematurely while reading body. Status={Status} RequestId={RequestId}",
                (int)resp.StatusCode, rid);
            throw;
        }

        if (!resp.IsSuccessStatusCode)
        {
            var rid = TryGetRequestId(resp);
            var bodySnippet = respBody.Length > 8000 ? respBody[..8000] + "…(truncated)" : respBody;

            _logger.LogError("OpenAI Responses API error. Status={Status} RequestId={RequestId} Body={Body}",
                (int)resp.StatusCode, rid, bodySnippet);

            throw new OpenAiApiException((int)resp.StatusCode,
                $"OpenAI API call failed with status {(int)resp.StatusCode}.",
                rid,
                respBody);
        }

        var jsonText = TryExtractOutputText(respBody);

        if (string.IsNullOrWhiteSpace(jsonText))
        {
            _logger.LogError("Could not extract output text from OpenAI response. Raw: {Body}", respBody);
            throw new OpenAiApiException(500, "OpenAI response did not contain parsable output text.", TryGetRequestId(resp), respBody);
        }

        var parsed = JsonSerializer.Deserialize<FlyerParseResponse>(jsonText, JsonOpts);
        if (parsed is null)
            throw new OpenAiApiException(500, "Failed to deserialize OpenAI JSON response.", TryGetRequestId(resp), jsonText);

        return parsed;
    }

    private static string? TryGetRequestId(HttpResponseMessage resp)
    {
        if (resp.Headers.TryGetValues("x-request-id", out var v1))
            return v1.FirstOrDefault();

        if (resp.Headers.TryGetValues("request-id", out var v2))
            return v2.FirstOrDefault();

        return null;
    }

    private static string? TryExtractOutputText(string rawResponseJson)
    {
        // Responses API typical shapes:
        // - root.output_text (string)
        // - root.output[].content[].(type=output_text).text
        using var doc = JsonDocument.Parse(rawResponseJson);
        var root = doc.RootElement;

        if (root.TryGetProperty("output_text", out var ot) && ot.ValueKind == JsonValueKind.String)
            return ot.GetString();

        if (root.TryGetProperty("output", out var output) && output.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in output.EnumerateArray())
            {
                if (!item.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array)
                    continue;

                foreach (var c in content.EnumerateArray())
                {
                    if (c.TryGetProperty("type", out var typeEl) && typeEl.GetString() == "output_text")
                    {
                        if (c.TryGetProperty("text", out var textEl))
                            return textEl.GetString();
                    }

                    if (c.TryGetProperty("type", out var typeEl2) && typeEl2.GetString() == "output_json")
                    {
                        if (c.TryGetProperty("json", out var jsonEl))
                            return jsonEl.GetRawText();
                    }
                }
            }
        }

        return null;
    }
}
