using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace TripCloud;

public sealed class Account : IdentityUser
{
    public long Capacity { get; set; } = 1_000_000_000;
    public long Used { get; set; }
    public long Revision { get; set; }
    public bool Disabled { get; set; }
}

public sealed class Device
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required string Owner { get; set; }
    public required string Name { get; set; }
    public required string TokenHash { get; set; }
    public long Created { get; set; }
    public long LastSeen { get; set; }
    public long Expires { get; set; }
}

public sealed class Document
{
    public required string Owner { get; set; }
    public required string Kind { get; set; }
    public required string Key { get; set; }
    public long Revision { get; set; }
    public Guid Operation { get; set; }
    public long Length { get; set; }
    public long? Expires { get; set; }
    public long? EditedAt { get; set; }
    public byte[]? Payload { get; set; }
}

public sealed class Store(DbContextOptions<Store> options) : IdentityUserContext<Account>(options)
{
    public DbSet<RegistrationPolicy> Registration => Set<RegistrationPolicy>();
    public DbSet<Device> Devices => Set<Device>();
    public DbSet<Document> Documents => Set<Document>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.Entity<Account>().HasIndex(u => u.NormalizedEmail).IsUnique();
        builder.Entity<Device>().HasIndex(d => d.TokenHash).IsUnique();
        builder.Entity<Device>().HasOne<Account>().WithMany().HasForeignKey(d => d.Owner).OnDelete(DeleteBehavior.Cascade);
        builder.Entity<Document>().HasKey(d => new { d.Owner, d.Kind, d.Key });
        builder.Entity<Document>().HasIndex(d => new { d.Owner, d.Revision }).IsUnique();
        builder.Entity<Document>().HasIndex(d => d.Expires);
        builder.Entity<Document>().HasOne<Account>().WithMany().HasForeignKey(d => d.Owner).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class RegistrationPolicy
{
    public int Id { get; set; } = 1;
    public bool Open { get; set; } = true;
}
