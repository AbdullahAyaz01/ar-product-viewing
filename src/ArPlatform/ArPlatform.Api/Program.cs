using ArPlatform.Api.Data;
using ArPlatform.Api.Models;
using ArPlatform.Api.Security;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.EntityFrameworkCore;
using QRCoder;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

// QuestPDF license for community usage
QuestPDF.Settings.License = LicenseType.Community;

var builder = WebApplication.CreateBuilder(args);

// ---- Upload size limits (server-side) ----
// Limit multipart uploads (GLB/USDZ can be big; adjust as needed)
builder.Services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(o =>
{
    o.MultipartBodyLengthLimit = 50L * 1024 * 1024; // 50 MB
});

builder.WebHost.ConfigureKestrel(o =>
{
    o.Limits.MaxRequestBodySize = 50L * 1024 * 1024; // 50 MB
});

builder.Services.AddDbContext<AppDbContext>(opt =>
    opt.UseNpgsql(builder.Configuration.GetConnectionString("pg")));

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

var app = builder.Build();

// Ensure DB is up-to-date
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await db.Database.MigrateAsync();
}

// Swagger should not be public in production
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

// ---- Static files + content types (.glb/.usdz) ----
app.UseDefaultFiles();

var provider = new FileExtensionContentTypeProvider();
provider.Mappings[".glb"] = "model/gltf-binary";
provider.Mappings[".gltf"] = "model/gltf+json";
provider.Mappings[".usdz"] = "model/vnd.usdz+zip";

app.UseStaticFiles(new StaticFileOptions { ContentTypeProvider = provider });

// ------------------- Cookie auth helpers (signed) -------------------

const string AdminCookieName = "ar_admin";
const string MerchantCookieName = "ar_merchant";

static string GetAdminSecret(IConfiguration cfg)
    => cfg["Admin:CookieSecret"]
       ?? throw new InvalidOperationException("Admin:CookieSecret is not configured. Set a long random value via environment variable Admin__CookieSecret.");

static string Sign(string payload, string secret)
{
    var key = Encoding.UTF8.GetBytes(secret);
    using var h = new HMACSHA256(key);
    var sig = h.ComputeHash(Encoding.UTF8.GetBytes(payload));
    return Convert.ToBase64String(sig);
}

static string CreateAdminToken(string secret)
{
    // token format: v1.<guid>.<expiryUnix>.<sig>
    var nonce = Guid.NewGuid().ToString("N");
    var exp = DateTimeOffset.UtcNow.AddDays(7).ToUnixTimeSeconds().ToString();
    var payload = $"v1.{nonce}.{exp}";
    var sig = Sign(payload, secret);
    return $"{payload}.{sig}";
}

static bool ValidateAdminToken(string token, string secret)
{
    if (string.IsNullOrWhiteSpace(token)) return false;
    var parts = token.Split('.', StringSplitOptions.RemoveEmptyEntries);
    if (parts.Length != 4) return false;
    if (!string.Equals(parts[0], "v1", StringComparison.Ordinal)) return false;

    var payload = $"{parts[0]}.{parts[1]}.{parts[2]}";
    var expectedSig = Sign(payload, secret);

    // constant time compare
    var a = Encoding.UTF8.GetBytes(expectedSig);
    var b = Encoding.UTF8.GetBytes(parts[3]);
    if (a.Length != b.Length) return false;
    if (!CryptographicOperations.FixedTimeEquals(a, b)) return false;

    if (!long.TryParse(parts[2], out var expUnix)) return false;
    var exp = DateTimeOffset.FromUnixTimeSeconds(expUnix);
    if (DateTimeOffset.UtcNow > exp) return false;

    return true;
}

static Guid? ReadGuidCookie(HttpRequest req, string name)
    => Guid.TryParse(req.Cookies[name], out var g) ? g : null;

static async Task<(Merchant? Merchant, IResult? Error)> RequireActiveMerchantAsync(AppDbContext db, HttpRequest req)
{
    var merchantId = ReadGuidCookie(req, MerchantCookieName);
    if (merchantId is null) return (null, Results.Unauthorized());

    var merchant = await db.Merchants.AsNoTracking().FirstOrDefaultAsync(m => m.Id == merchantId.Value);
    if (merchant is null) return (null, Results.Unauthorized());
    if (!merchant.IsActive) return (null, Results.Forbid());

    return (merchant, null);
}

static bool IsAdmin(HttpRequest req, IConfiguration cfg)
{
    var token = req.Cookies[AdminCookieName];
    return ValidateAdminToken(token ?? string.Empty, GetAdminSecret(cfg));
}

// ------------------- Auth endpoints -------------------

app.MapPost("/api/admin/login", (HttpContext ctx, AdminLoginDto dto, IConfiguration cfg) =>
{
    var u = cfg["Admin:Username"];
    var p = cfg["Admin:Password"];

    if (string.IsNullOrWhiteSpace(u) || string.IsNullOrWhiteSpace(p))
        return Results.Problem("Admin credentials are not configured. Set Admin:Username and Admin:Password in configuration.", statusCode: 500);

    if (!string.Equals(dto.Username, u, StringComparison.Ordinal) || !string.Equals(dto.Password, p, StringComparison.Ordinal))
        return Results.Unauthorized();

    var secret = GetAdminSecret(cfg);
    var token = CreateAdminToken(secret);

    ctx.Response.Cookies.Append(AdminCookieName, token, new CookieOptions
    {
        HttpOnly = true,
        SameSite = SameSiteMode.Lax,
        Secure = ctx.Request.IsHttps,
        Expires = DateTimeOffset.UtcNow.AddDays(7)
    });

    return Results.Ok(new { ok = true });
});

app.MapPost("/api/admin/logout", (HttpContext ctx) =>
{
    ctx.Response.Cookies.Delete(AdminCookieName);
    return Results.Ok();
});

app.MapPost("/api/merchant/login", async (HttpContext ctx, AppDbContext db, MerchantLoginDto dto) =>
{
    var m = await db.Merchants.FirstOrDefaultAsync(x => x.Username == dto.Username);
    if (m is null) return Results.Unauthorized();
    if (!m.IsActive) return Results.Forbid();
    if (!PasswordHasher.Verify(dto.Password, m.PasswordHash)) return Results.Unauthorized();

    ctx.Response.Cookies.Append(MerchantCookieName, m.Id.ToString("D"), new CookieOptions
    {
        HttpOnly = true,
        SameSite = SameSiteMode.Lax,
        Secure = ctx.Request.IsHttps,
        Expires = DateTimeOffset.UtcNow.AddDays(7)
    });

    return Results.Ok(new { id = m.Id, username = m.Username, isActive = m.IsActive });
});

app.MapPost("/api/merchant/logout", (HttpContext ctx) =>
{
    ctx.Response.Cookies.Delete(MerchantCookieName);
    return Results.Ok();
});

// ------------------- Admin merchant management -------------------

app.MapGet("/api/admin/merchants", async (HttpRequest req, AppDbContext db, IConfiguration cfg) =>
{
    if (!IsAdmin(req, cfg)) return Results.Unauthorized();

    var list = await db.Merchants
        .OrderByDescending(m => m.CreatedAt)
        .Select(m => new { id = m.Id, username = m.Username, isActive = m.IsActive, createdAt = m.CreatedAt })
        .ToListAsync();

    return Results.Ok(list);
});

app.MapPost("/api/admin/merchants", async (HttpRequest req, AppDbContext db, IConfiguration cfg, MerchantCreateDto dto) =>
{
    if (!IsAdmin(req, cfg)) return Results.Unauthorized();

    if (string.IsNullOrWhiteSpace(dto.Username)) return Results.BadRequest("Username is required.");
    if (string.IsNullOrWhiteSpace(dto.Password) || dto.Password.Length < 6) return Results.BadRequest("Password must be at least 6 characters.");

    var username = dto.Username.Trim();

    var exists = await db.Merchants.AnyAsync(m => m.Username == username);
    if (exists) return Results.Conflict("Username already exists.");

    var m = new Merchant
    {
        Username = username,
        PasswordHash = PasswordHasher.Hash(dto.Password),
        IsActive = dto.IsActive
    };

    db.Merchants.Add(m);
    await db.SaveChangesAsync();

    return Results.Created($"/api/admin/merchants/{m.Id}", new { id = m.Id, username = m.Username, isActive = m.IsActive, createdAt = m.CreatedAt });
});

app.MapPatch("/api/admin/merchants/{id:guid}/status", async (HttpRequest req, AppDbContext db, IConfiguration cfg, Guid id, MerchantStatusDto dto) =>
{
    if (!IsAdmin(req, cfg)) return Results.Unauthorized();

    var m = await db.Merchants.FirstOrDefaultAsync(x => x.Id == id);
    if (m is null) return Results.NotFound();

    m.IsActive = dto.IsActive;
    await db.SaveChangesAsync();

    return Results.Ok(new { id = m.Id, m.Username, isActive = m.IsActive });
});

// ------------------- Admin products -------------------

app.MapGet("/api/admin/products", async (HttpRequest req, AppDbContext db) =>
{
    if (!IsAdmin(req, app.Configuration)) return Results.Unauthorized();

    var list = await db.Products
        .Include(p => p.Merchant)
        .OrderByDescending(p => p.CreatedAt)
        .Select(p => new
        {
            id = p.Id,
            title = p.Title,
            price = p.Price,
            currency = p.Currency,
            createdAt = p.CreatedAt,
            merchantId = p.MerchantId,
            merchantUsername = p.Merchant.Username,
            merchantActive = p.Merchant.IsActive
        })
        .ToListAsync();

    return Results.Ok(list);
});

app.MapGet("/api/admin/products/{id:guid}", async (HttpRequest req, AppDbContext db, Guid id) =>
{
    if (!IsAdmin(req, app.Configuration)) return Results.Unauthorized();

    var p = await db.Products
        .Include(x => x.Asset)
        .Include(x => x.Merchant)
        .AsNoTracking()
        .FirstOrDefaultAsync(x => x.Id == id);

    if (p is null) return Results.NotFound();

    return Results.Ok(new
    {
        id = p.Id,
        title = p.Title,
        description = p.Description,
        price = p.Price,
        currency = p.Currency,
        createdAt = p.CreatedAt,
        imageUrl = p.ImageUrl,
        merchant = new { id = p.MerchantId, username = p.Merchant.Username, isActive = p.Merchant.IsActive },
        asset = p.Asset is null ? null : new { glbUrl = p.Asset.GlbUrl, usdzUrl = p.Asset.UsdzUrl, scale = p.Asset.Scale }
    });
});

// Admin bulk delete products
app.MapPost("/api/admin/products/bulk-delete", async (HttpRequest req, AppDbContext db, BulkIdsDto dto) =>
{
    if (!IsAdmin(req, app.Configuration)) return Results.Unauthorized();
    if (dto.Ids.Count == 0) return Results.BadRequest("No ids provided.");

    var products = await db.Products.Where(p => dto.Ids.Contains(p.Id)).ToListAsync();
    db.Products.RemoveRange(products);
    await db.SaveChangesAsync();

    return Results.Ok(new { deleted = products.Count });
});

// Admin bulk set merchant active status (disable/enable merchants owning selected products)
app.MapPost("/api/admin/merchants/bulk-status", async (HttpRequest req, AppDbContext db, AdminBulkMerchantStatusDto dto) =>
{
    if (!IsAdmin(req, app.Configuration)) return Results.Unauthorized();

    if (dto.MerchantIds.Count == 0) return Results.BadRequest("No merchantIds provided.");

    var merchants = await db.Merchants.Where(m => dto.MerchantIds.Contains(m.Id)).ToListAsync();
    foreach (var m in merchants) m.IsActive = dto.IsActive;

    await db.SaveChangesAsync();
    return Results.Ok(new { updated = merchants.Count, isActive = dto.IsActive });
});

// ------------------- Merchant product details / edit -------------------

app.MapGet("/api/merchant/products/{id:guid}", async (HttpRequest req, AppDbContext db, Guid id) =>
{
    var (merchant, err) = await RequireActiveMerchantAsync(db, req);
    if (err is not null) return err;

    var p = await db.Products
        .Include(x => x.Asset)
        .AsNoTracking()
        .FirstOrDefaultAsync(x => x.Id == id && x.MerchantId == merchant!.Id);

    if (p is null) return Results.NotFound();

    return Results.Ok(new
    {
        id = p.Id,
        title = p.Title,
        description = p.Description,
        price = p.Price,
        currency = p.Currency,
        createdAt = p.CreatedAt,
        imageUrl = p.ImageUrl,
        asset = p.Asset is null ? null : new { glbUrl = p.Asset.GlbUrl, usdzUrl = p.Asset.UsdzUrl, scale = p.Asset.Scale }
    });
});

app.MapPatch("/api/merchant/products/{id:guid}", async (HttpRequest req, AppDbContext db, Guid id, MerchantProductUpdateDto dto) =>
{
    var (merchant, err) = await RequireActiveMerchantAsync(db, req);
    if (err is not null) return err;

    var p = await db.Products.Include(x => x.Asset).FirstOrDefaultAsync(x => x.Id == id && x.MerchantId == merchant!.Id);
    if (p is null) return Results.NotFound();

    if (dto.Title is not null) p.Title = dto.Title;
    if (dto.Description is not null) p.Description = dto.Description;
    if (dto.Price is not null) p.Price = dto.Price.Value;
    if (dto.Currency is not null) p.Currency = string.IsNullOrWhiteSpace(dto.Currency) ? p.Currency : dto.Currency;
    if (dto.ImageUrlSet)
        p.ImageUrl = string.IsNullOrWhiteSpace(dto.ImageUrl) ? null : dto.ImageUrl;

    if (dto.Asset is not null)
    {
        if (p.Asset is null)
        {
            if (string.IsNullOrWhiteSpace(dto.Asset.GlbUrl))
                return Results.BadRequest("Asset.glbUrl is required to create asset.");

            p.Asset = new Asset
            {
                ProductId = p.Id,
                GlbUrl = dto.Asset.GlbUrl!,
                UsdzUrl = string.IsNullOrWhiteSpace(dto.Asset.UsdzUrl) ? null : dto.Asset.UsdzUrl,
                Scale = dto.Asset.Scale
            };
            db.Assets.Add(p.Asset);
        }
        else
        {
            if (dto.Asset.GlbUrl is not null) p.Asset.GlbUrl = dto.Asset.GlbUrl;
            if (dto.Asset.UsdzUrlSet) p.Asset.UsdzUrl = string.IsNullOrWhiteSpace(dto.Asset.UsdzUrl) ? null : dto.Asset.UsdzUrl;
            if (dto.Asset.ScaleSet) p.Asset.Scale = dto.Asset.Scale;
        }
    }

    await db.SaveChangesAsync();
    return Results.Ok(new { ok = true });
});

app.MapDelete("/api/merchant/products/{id:guid}", async (HttpRequest req, AppDbContext db, Guid id) =>
{
    var (merchant, err) = await RequireActiveMerchantAsync(db, req);
    if (err is not null) return err;

    var p = await db.Products.FirstOrDefaultAsync(x => x.Id == id && x.MerchantId == merchant!.Id);
    if (p is null) return Results.NotFound();

    db.Products.Remove(p);
    await db.SaveChangesAsync();

    return Results.Ok(new { deleted = 1 });
});

// ------------------- API (merchant-scoped) -------------------

// Create Product (includes ImageUrl optional)
app.MapPost("/api/products", async (HttpRequest req, AppDbContext db, ProductCreateDto dto) =>
{
    var (merchant, err) = await RequireActiveMerchantAsync(db, req);
    if (err is not null) return err;

    var p = new Product
    {
        MerchantId = merchant!.Id,
        Title = dto.Title,
        Description = dto.Description,
        Price = dto.Price,
        Currency = string.IsNullOrWhiteSpace(dto.Currency) ? "PKR" : dto.Currency!,
        ImageUrl = string.IsNullOrWhiteSpace(dto.ImageUrl) ? null : dto.ImageUrl
    };

    db.Products.Add(p);
    await db.SaveChangesAsync();
    return Results.Created($"/api/products/{p.Id}", new { id = p.Id });
});

// List merchant products
app.MapGet("/api/merchant/products", async (HttpRequest req, AppDbContext db) =>
{
    var (merchant, err) = await RequireActiveMerchantAsync(db, req);
    if (err is not null) return err;

    var list = await db.Products
        .Where(p => p.MerchantId == merchant!.Id)
        .OrderByDescending(p => p.CreatedAt)
        .Select(p => new { id = p.Id, title = p.Title, price = p.Price, currency = p.Currency, createdAt = p.CreatedAt })
        .ToListAsync();

    return Results.Ok(list);
});

// Bulk delete merchant products
app.MapPost("/api/merchant/products/bulk-delete", async (HttpRequest req, AppDbContext db, BulkIdsDto dto) =>
{
    var (merchant, err) = await RequireActiveMerchantAsync(db, req);
    if (err is not null) return err;

    if (dto.Ids.Count == 0) return Results.BadRequest("No ids provided.");

    var products = await db.Products
        .Where(p => p.MerchantId == merchant!.Id && dto.Ids.Contains(p.Id))
        .ToListAsync();

    db.Products.RemoveRange(products);
    await db.SaveChangesAsync();

    return Results.Ok(new { deleted = products.Count });
});

// Bulk QR PDF (merchant)
app.MapPost("/api/merchant/products/bulk-qr-pdf", async (HttpRequest req, AppDbContext db, IConfiguration cfg, BulkIdsDto dto) =>
{
    var (merchant, err) = await RequireActiveMerchantAsync(db, req);
    if (err is not null) return err;

    if (dto.Ids.Count == 0) return Results.BadRequest("No ids provided.");

    var products = await db.Products
        .Where(p => p.MerchantId == merchant!.Id && dto.Ids.Contains(p.Id))
        .OrderBy(p => p.Title)
        .ToListAsync();

    if (products.Count == 0) return Results.BadRequest("No products found.");

    var baseUrl = cfg["PublicBaseUrl"];
    if (string.IsNullOrWhiteSpace(baseUrl))
    {
        // fallback to request host, but QR for phones works best with PublicBaseUrl set
        baseUrl = $"{req.Scheme}://{req.Host}";
    }

    // Pre-generate QR PNG bytes (small)
    var items = products.Select(p =>
    {
        var url = $"{baseUrl}/p/index.html?id={p.Id}";
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(url, QRCodeGenerator.ECCLevel.Q);
        var qr = new PngByteQRCode(data);
        var png = qr.GetGraphic(6); // small, functional
        return (p.Title, Png: png);
    }).ToList();

    var pdf = Document.Create(container =>
    {
        container.Page(page =>
        {
            page.Size(PageSizes.A4);
            page.Margin(20);
            page.DefaultTextStyle(x => x.FontSize(10));

            page.Content().Column(col =>
            {
                col.Item().Text($"QR Codes ({merchant!.Username})").SemiBold().FontSize(14);
                col.Item().PaddingBottom(10).LineHorizontal(1);

                // 16 per page: 4x4 grid
                col.Item().Grid(grid =>
                {
                    grid.Columns(4);
                    grid.Spacing(8);

                    foreach (var it in items)
                    {
                        grid.Item().Border(1).Padding(6).Column(c =>
                        {
                            c.Item().Text(it.Title).SemiBold().ClampLines(2);
                            c.Item().PaddingTop(4).AlignCenter().Image(it.Png);
                        });
                    }
                });
            });
        });
    }).GeneratePdf();

    return Results.File(pdf, "application/pdf", "qrcodes.pdf");
});

// Attach / Update Asset (GLB required, USDZ optional)
app.MapPost("/api/products/{id:guid}/asset", async (HttpRequest req, AppDbContext db, Guid id, AssetCreateDto dto) =>
{
    var (merchant, err) = await RequireActiveMerchantAsync(db, req);
    if (err is not null) return err;

    var product = await db.Products.Include(x => x.Asset).FirstOrDefaultAsync(x => x.Id == id && x.MerchantId == merchant!.Id);
    if (product is null) return Results.NotFound();

    if (string.IsNullOrWhiteSpace(dto.GlbUrl))
        return Results.BadRequest("GlbUrl is required.");

    // Basic guardrails: scale must be positive and reasonable
    if (dto.Scale is not null && (dto.Scale <= 0 || dto.Scale > 1000))
        return Results.BadRequest("Scale must be > 0 and <= 1000.");

    if (product.Asset is null)
    {
        var asset = new Asset
        {
            ProductId = product.Id,
            GlbUrl = dto.GlbUrl,
            UsdzUrl = string.IsNullOrWhiteSpace(dto.UsdzUrl) ? null : dto.UsdzUrl,
            Scale = dto.Scale
        };

        db.Assets.Add(asset);
        product.Asset = asset;
    }
    else
    {
        product.Asset.GlbUrl = dto.GlbUrl;
        product.Asset.UsdzUrl = string.IsNullOrWhiteSpace(dto.UsdzUrl) ? null : dto.UsdzUrl;
        product.Asset.Scale = dto.Scale;
    }

    await db.SaveChangesAsync();
    return Results.Ok(new { ok = true });
});

// Get Product (customer page uses this)
app.MapGet("/api/products/{id:guid}", async (AppDbContext db, Guid id) =>
{
    var p = await db.Products
        .Include(x => x.Asset)
        .Include(x => x.Merchant)
        .AsNoTracking()
        .FirstOrDefaultAsync(x => x.Id == id);

    if (p is null) return Results.NotFound();

    // Only active merchants' products are visible/usable
    if (!p.Merchant.IsActive) return Results.NotFound();

    return Results.Ok(new
    {
        id = p.Id,
        title = p.Title,
        price = p.Price,
        currency = p.Currency,
        description = p.Description,
        imageUrl = p.ImageUrl,

        asset = p.Asset is null ? null : new
        {
            glbUrl = p.Asset.GlbUrl,
            usdzUrl = p.Asset.UsdzUrl,
            scale = p.Asset.Scale
        }
    });
});


// QR (uses PublicBaseUrl so phone never gets localhost)
app.MapGet("/api/products/{id:guid}/qr", async (AppDbContext db, Guid id, HttpRequest req, IConfiguration cfg) =>
{
    var p = await db.Products.Include(x => x.Merchant).AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
    if (p is null) return Results.NotFound();
    if (!p.Merchant.IsActive) return Results.NotFound();

    var baseUrl = cfg["PublicBaseUrl"] ?? $"{req.Scheme}://{req.Host}";
    var publicUrl = $"{baseUrl}/p/index.html?id={id}";

    using var gen = new QRCodeGenerator();
    using var data = gen.CreateQrCode(publicUrl, QRCodeGenerator.ECCLevel.Q);
    var qr = new PngByteQRCode(data);
    var bytes = qr.GetGraphic(20);

    return Results.File(bytes, "image/png");
});

// Friendly short link
app.MapGet("/p/{id:guid}", (Guid id) =>
    Results.Redirect($"/p/index.html?id={id}"));

// ------------------- Upload helpers (merchant-only) -------------------

static string SafeExt(string fileName) => Path.GetExtension(fileName).ToLowerInvariant();

static async Task<IResult> SaveUploadAsync(
    HttpRequest req,
    IWebHostEnvironment env,
    string formFieldName,
    string subFolder,
    HashSet<string> allowedExts)
{
    if (!req.HasFormContentType) return Results.BadRequest("multipart/form-data required");

    var form = await req.ReadFormAsync();
    var file = form.Files[formFieldName];
    if (file == null || file.Length == 0) return Results.BadRequest($"Missing file field '{formFieldName}'");

    var ext = SafeExt(file.FileName);
    if (!allowedExts.Contains(ext)) return Results.BadRequest($"Invalid file type '{ext}'");

    // extra per-file sanity limit
    const long maxFile = 50L * 1024 * 1024;
    if (file.Length > maxFile) return Results.BadRequest("File too large.");

    Directory.CreateDirectory(Path.Combine(env.WebRootPath, subFolder));

    var fileName = $"{Guid.NewGuid()}{ext}";
    var savePath = Path.Combine(env.WebRootPath, subFolder, fileName);

    await using (var fs = File.Create(savePath))
    {
        await file.CopyToAsync(fs);
    }

    return Results.Ok(new { url = $"/{subFolder}/{fileName}" });
}

app.MapPost("/api/upload/glb", async (HttpRequest req, AppDbContext db, IWebHostEnvironment env) =>
{
    var (_, err) = await RequireActiveMerchantAsync(db, req);
    if (err is not null) return err;

    return await SaveUploadAsync(req, env, "file", "models", new HashSet<string> { ".glb" });
});

app.MapPost("/api/upload/usdz", async (HttpRequest req, AppDbContext db, IWebHostEnvironment env) =>
{
    var (_, err) = await RequireActiveMerchantAsync(db, req);
    if (err is not null) return err;

    return await SaveUploadAsync(req, env, "file", "models", new HashSet<string> { ".usdz" });
});

app.MapPost("/api/upload/image", async (HttpRequest req, AppDbContext db, IWebHostEnvironment env) =>
{
    var (_, err) = await RequireActiveMerchantAsync(db, req);
    if (err is not null) return err;

    return await SaveUploadAsync(req, env, "file", "images", new HashSet<string> { ".png", ".jpg", ".jpeg", ".webp" });
});

// ensure app runs
app.Run();


record ProductCreateDto(string Title, decimal Price, string? Currency, string? Description, string? ImageUrl);
record AssetCreateDto(string GlbUrl, string? UsdzUrl, decimal? Scale);
record MerchantLoginDto(string Username, string Password);
record AdminLoginDto(string Username, string Password);
record MerchantCreateDto(string Username, string Password, bool IsActive = true);
record MerchantStatusDto(bool IsActive);
record BulkIdsDto(List<Guid> Ids);
record AdminBulkMerchantStatusDto(List<Guid> MerchantIds, bool IsActive);
record MerchantProductUpdateDto(
    string? Title,
    string? Description,
    decimal? Price,
    string? Currency,
    string? ImageUrl,
    bool ImageUrlSet,
    MerchantAssetUpdateDto? Asset);
record MerchantAssetUpdateDto(
    string? GlbUrl,
    string? UsdzUrl,
    bool UsdzUrlSet,
    decimal? Scale,
    bool ScaleSet);
