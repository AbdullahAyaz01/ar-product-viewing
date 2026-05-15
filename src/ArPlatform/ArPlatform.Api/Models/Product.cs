namespace ArPlatform.Api.Models;
using System.Text.Json.Serialization;


public class Merchant
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>
    /// Unique login name for the merchant.
    /// </summary>
    public string Username { get; set; } = default!;

    /// <summary>
    /// Password hash (PBKDF2) in a custom encoded format.
    /// </summary>
    public string PasswordHash { get; set; } = default!;

    /// <summary>
    /// When false, merchant cannot log in or use merchant-only endpoints.
    /// </summary>
    public bool IsActive { get; set; } = true;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    [JsonIgnore]
    public List<Product> Products { get; set; } = new();
}

public class Product
{
    public Guid Id { get; set; } = Guid.NewGuid();

    // NEW: ownership
    public Guid MerchantId { get; set; }

    [JsonIgnore]
    public Merchant Merchant { get; set; } = default!;

    public string Title { get; set; } = default!;
    public string? Description { get; set; }
    public decimal Price { get; set; }
    public string Currency { get; set; } = "PKR";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public Asset? Asset { get; set; }
    public List<ProductImage> Images { get; set; } = new();
    public string? ImageUrl { get; set; }

}

public class Asset
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ProductId { get; set; }

    [JsonIgnore]
    public Product Product { get; set; } = default!;

    public string GlbUrl { get; set; } = default!;
    public string? UsdzUrl { get; set; }

    /// <summary>
    /// Optional scale multiplier to apply in the viewer (e.g. 0.01 for cm->m issues).
    /// </summary>
    public decimal? Scale { get; set; }

}

