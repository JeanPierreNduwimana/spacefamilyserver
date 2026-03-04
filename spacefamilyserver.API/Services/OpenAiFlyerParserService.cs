using System.Linq;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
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
        // Convert image to a data URL for the Responses API image input.
        var base64 = Convert.ToBase64String(imageBytes);
        var dataUrl = $"data:{contentType};base64,{base64}";

        // Structured Outputs (strict) JSON Schema.
        // IMPORTANT: With strict schemas, OpenAI requires:
        // - each object includes "required"
        // - "required" contains every key in "properties"
        // Optional fields are still "required" but allow null via anyOf.
        static Dictionary<string, object> AnyOf(params object[] schemas) => new() { ["anyOf"] = schemas };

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

        static Dictionary<string, object> NullableInteger(int? min, int? max, string? description = null)
        {
            var intSchema = new Dictionary<string, object> { ["type"] = "integer" };
            if (min != null) intSchema["minimum"] = min.Value;
            if (max != null) intSchema["maximum"] = max.Value;

            var dict = AnyOf(intSchema, new Dictionary<string, object> { ["type"] = "null" });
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
                    ["required"] = new object[] { "store", "region", "validFrom", "validTo", "language", "currency" },
                    ["properties"] = new Dictionary<string, object>
                    {
                        ["store"] = NullableString("Store/brand if visible, otherwise null"),
                        ["region"] = NullableString("Region if visible (e.g., QC), otherwise null"),
                        ["validFrom"] = NullableString("YYYY-MM-DD or null"),
                        ["validTo"] = NullableString("YYYY-MM-DD or null"),
                        ["language"] = NullableString("fr|en|mixed|null"),
                        ["currency"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "Currency code, e.g., CAD" }
                    }
                },
                ["items"] = new Dictionary<string, object>
                {
                    ["type"] = "array",
                    ["items"] = new Dictionary<string, object>
                    {
                        ["type"] = "object",
                        ["additionalProperties"] = false,
                        ["required"] = new object[] { "title", "brand", "nameFr", "nameEn", "synonymsFr", "synonymsEn", "price", "priceText", "unit", "size", "promoType", "notes", "confidence" },
                        ["properties"] = new Dictionary<string, object>
                        {
                            ["title"] = new Dictionary<string, object> { ["type"] = "string" },
                            ["brand"] = NullableString(),
                            ["price"] = NullableNumber("Single clear price amount, otherwise null"),
                            ["priceText"] = NullableString("Raw price text for multi-buy or ambiguous prices (e.g., 2/5$, 97¢/lb)"),
                            ["unit"] = AnyOf( new Dictionary<string, object>
                            {
                                ["type"] = "string",
                                ["enum"] = new object[] { "ea", "lb", "kg", "g", "l", "ml"},
                                ["description"] = "Canonical unit: ea, lb, kg, g, l, ml"
                            }, new Dictionary<string, object> { ["type"] = "null" }),
                            ["size"] = AnyOf(new Dictionary<string, object>
                                {
                                    ["type"] = "string",
                                    ["description"] = "Item size/format such as '300 g', '2 L', '12 x 355 mL'"
                                },new Dictionary<string, object> { ["type"] = "null" }),
                            ["promoType"] = NullableString("deal|multi-buy|member|non-member|selection|other"),
                            ["notes"] = NullableString("Fine print/caveats. Do not include +tx here."),
                            ["nameFr"] = AnyOf(new Dictionary<string, object> { ["type"] = "string" }, new Dictionary<string, object> { ["type"] = "null" }),
                            ["nameEn"] = AnyOf(new Dictionary<string, object> { ["type"] = "string" }, new Dictionary<string, object> { ["type"] = "null" }),
                            ["synonymsFr"] = AnyOf( new Dictionary<string, object> {
                                ["type"] = "array",
                                ["items"] = new Dictionary<string, object> { ["type"] = "string" }},new Dictionary<string, object> { ["type"] = "null" }),
                            ["synonymsEn"] = AnyOf(new Dictionary<string, object> {
                                ["type"] = "array",
                                ["items"] = new Dictionary<string, object> { ["type"] = "string" }},new Dictionary<string, object> { ["type"] = "null" }),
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

        var instructionText =
@"You are extracting structured data from a grocery flyer image.
Return JSON that matches the provided schema EXACTLY.

Rules:
- Extract ALL distinct offers/items visible on the page. Do not return only a subset.
- If an item is hard to read, DO NOT omit it: include it with confidence < 50 and use nulls for unclear fields.
- Prefer numeric price in 'price' when it is a single clear amount (e.g., 3.99).
- If price is multi-buy or ambiguous (e.g., '2/5$' or '99¢/lb'), set price=null and put the raw in priceText.
- Use ISO dates (YYYY-MM-DD) if you can infer the flyer validity range, otherwise null.
- Currency: assume CAD unless clearly stated otherwise.
- Ignore tax markers like '+tx', '+tax', '+ taxes' in any price text; they mean '+taxes' and should not be returned.
- unit MUST be one of: ea, lb, kg, g, l, ml(or null if unknown).
- size is the product size/weight/volume/format (e.g., ""300 g"", ""2 L"", ""12 x 355 mL"") or null if not found.
- Do NOT put sizes like ""300 g"" into unit.
- Put uncertainty or missing sections into warnings.
- For each item, provide nameFr and nameEn if you can infer them. If not sure, set them to null.
- Provide synonymsFr and synonymsEn as arrays of related common names (2-6 items) when possible; otherwise null.
- Do not invent brand-new products: synonyms must clearly match the item.";

        var payload = new
        {
            model = _options.Model,
            temperature = _options.Temperature,
            max_output_tokens = _options.MaxOutputTokens,
            store = false,
            input = new object[]
            {
                new
                {
                    role = "user",
                    content = new object[]
                    {
                        new { type = "input_text", text = instructionText },
                        new { type = "input_image", image_url = dataUrl, detail = "high" }
                    }
                }
            },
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
            _logger.LogError(ex, "OpenAI response stream ended prematurely while reading body. Status={Status} RequestId={RequestId}",
                (int)resp.StatusCode, rid);
            throw;
        }

        if (!resp.IsSuccessStatusCode)
        {
            var rid = TryGetRequestId(resp);
            var bodySnippet = respBody.Length > 4000 ? respBody[..4000] + "…(truncated)" : respBody;

            _logger.LogError("OpenAI Responses API error. Status={Status} RequestId={RequestId} Body={Body}",
                (int)resp.StatusCode, rid, bodySnippet);

            throw new OpenAiApiException((int)resp.StatusCode, rid, respBody,
                $"OpenAI API call failed with status {(int)resp.StatusCode}.");
        }

        using var doc = JsonDocument.Parse(respBody);
        var root = doc.RootElement;

        var jsonText = TryExtractOutputText(root);
        if (string.IsNullOrWhiteSpace(jsonText))
            throw new InvalidOperationException("OpenAI response did not contain parsable output text.");

        var parsed = JsonSerializer.Deserialize<FlyerParseResponse>(jsonText, JsonOpts);
        if (parsed is null)
            throw new InvalidOperationException("Failed to deserialize OpenAI JSON response.");

        NormalizeInPlace(parsed);
        return parsed;
    }

    private static void NormalizeInPlace(FlyerParseResponse response)
    {
        foreach (var item in response.Items)
        {
            item.PriceText = CleanTaxMarkers(item.PriceText);
            item.Notes = CleanTaxMarkers(item.Notes);
            item.Unit = NormalizeUnit(item.Unit);
        }
    }

    private static string? CleanTaxMarkers(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return s;

        var cleaned = s
            .Replace("+tx", "", StringComparison.OrdinalIgnoreCase)
            .Replace("+tax", "", StringComparison.OrdinalIgnoreCase)
            .Replace("+ taxes", "", StringComparison.OrdinalIgnoreCase)
            .Replace("+taxes", "", StringComparison.OrdinalIgnoreCase)
            .Trim();

        return string.IsNullOrWhiteSpace(cleaned) ? null : cleaned;
    }

    private static string? NormalizeUnit(string? unit)
    {
        if (string.IsNullOrWhiteSpace(unit)) return null;

        var u = unit.Trim().ToLowerInvariant();

        return u switch
        {
            "ea" or "each" or "unité" or "unite" or "unit" => "ea",
            "lb" or "lbs" or "livre" or "livres" => "lb",
            "kg" or "kgs" => "kg",
            "g" or "gr" or "gram" or "grams" => "g",
            "l" or "lt" or "litre" or "litres" => "l",
            "ml" => "ml",
            "pack" or "paquet" => "pack",
            _ => null // strict: unknown -> null
        };
    }

    private static string? TryGetRequestId(HttpResponseMessage resp)
    {
        if (resp.Headers.TryGetValues("x-request-id", out var v1))
            return v1.FirstOrDefault();

        if (resp.Headers.TryGetValues("request-id", out var v2))
            return v2.FirstOrDefault();

        return null;
    }

    private static string? TryExtractOutputText(JsonElement root)
    {
        // Typical shape:
        // { "output": [ { "content": [ { "type":"output_text", "text":"{...json...}" } ] } ] }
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

        if (root.TryGetProperty("output_text", out var ot) && ot.ValueKind == JsonValueKind.String)
            return ot.GetString();

        return null;
    }
}
