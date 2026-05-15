using ArPlatform.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace ArPlatform.Api.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> opts) : base(opts) { }

    public DbSet<Product> Products => Set<Product>();
    public DbSet<Asset> Assets => Set<Asset>();
    public DbSet<ProductImage> ProductImages => Set<ProductImage>();
    public DbSet<Merchant> Merchants => Set<Merchant>();


    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Product>()
            .HasOne(p => p.Asset)
            .WithOne(a => a.Product)
            .HasForeignKey<Asset>(a => a.ProductId);

        modelBuilder.Entity<Merchant>()
            .HasIndex(m => m.Username)
            .IsUnique();

        modelBuilder.Entity<Product>()
            .HasOne(p => p.Merchant)
            .WithMany(m => m.Products)
            .HasForeignKey(p => p.MerchantId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
