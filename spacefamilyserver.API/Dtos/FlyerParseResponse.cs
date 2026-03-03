namespace SpaceFamilyServer.Api.Dtos;

public sealed class FlyerParseResponse
{
    public required FlyerMetadata Metadata { get; init; }
    public required List<FlyerItem> Items { get; init; }
    public required List<string> Warnings { get; init; }
}

public sealed class FlyerMetadata
{
    public string? Store { get; init; }
    public string? Region { get; init; } // e.g., QC
    public DateOnly? ValidFrom { get; init; }
    public DateOnly? ValidTo { get; init; }
    public string? Language { get; init; } // fr/en/mixed
    public string? Currency { get; init; } // CAD, USD...
}

public sealed class FlyerItem
{
    public required string Title { get; init; }           // Product title as shown
    public string? Brand { get; init; }                   // Optional
    public decimal? Price { get; init; }                  // Numeric price if detected
    public string? PriceText { get; init; }               // Raw price text if ambiguous (e.g., "2/5$")
    public string? Unit { get; init; }                    // e.g., "lb", "kg", "ea", "pack"
    public string? Size { get; init; }                    // e.g., "454 g", "2 L"
    public string? PromoType { get; init; }               // e.g., "deal", "multi-buy", "member"
    public string? Notes { get; init; }                   // Any extra fine print or caveats
    public int? Confidence { get; init; }                 // 0-100
}
