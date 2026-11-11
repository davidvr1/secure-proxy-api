using Microsoft.EntityFrameworkCore;
using SecureProxy.Api.Domain;

namespace SecureProxy.Api.Data;

public class ProxyDbContext(DbContextOptions<ProxyDbContext> options) : DbContext(options)
{
    public DbSet<Destination> Destinations => Set<Destination>();
    public DbSet<Operation> Operations => Set<Operation>();
    public DbSet<ParameterRule> ParameterRules => Set<ParameterRule>();
    public DbSet<HeaderRule> HeaderRules => Set<HeaderRule>();
    public DbSet<EncryptionProfile> EncryptionProfiles => Set<EncryptionProfile>();
    public DbSet<RequestLog> RequestLogs => Set<RequestLog>();
    public DbSet<ConfigurationChange> ConfigurationHistory => Set<ConfigurationChange>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Destination>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(100).IsRequired();
            e.Property(x => x.BaseUrl).HasMaxLength(500).IsRequired();
            e.HasIndex(x => x.Name).IsUnique();
            e.Property(x => x.ConcurrencyToken).IsConcurrencyToken();
        });

        b.Entity<EncryptionProfile>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(100).IsRequired();
            e.Property(x => x.KeyReference).HasMaxLength(100).IsRequired();
            e.Property(x => x.Algorithm).HasMaxLength(30).IsRequired();
            e.HasIndex(x => x.Name).IsUnique();
        });

        b.Entity<Operation>(e =>
        {
            e.Property(x => x.Key).HasMaxLength(100).IsRequired();
            e.Property(x => x.Method).HasMaxLength(10).IsRequired();
            e.Property(x => x.PathTemplate).HasMaxLength(500).IsRequired();
            e.HasIndex(x => x.Key).IsUnique();
            e.Property(x => x.ConcurrencyToken).IsConcurrencyToken();
            e.HasOne(x => x.Destination).WithMany(d => d.Operations)
                .HasForeignKey(x => x.DestinationId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.EncryptionProfile).WithMany()
                .HasForeignKey(x => x.EncryptionProfileId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<ParameterRule>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(100).IsRequired();
            e.Property(x => x.Pattern).HasMaxLength(500);
            e.Property(x => x.Location).HasConversion<string>().HasMaxLength(10);
            e.Property(x => x.Type).HasConversion<string>().HasMaxLength(10);
            e.HasIndex(x => new { x.OperationId, x.Name }).IsUnique();
            e.HasOne<Operation>().WithMany(o => o.ParameterRules)
                .HasForeignKey(x => x.OperationId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<HeaderRule>(e =>
        {
            e.Property(x => x.HeaderName).HasMaxLength(100).IsRequired();
            e.HasIndex(x => new { x.OperationId, x.HeaderName }).IsUnique();
            e.HasOne<Operation>().WithMany(o => o.HeaderRules)
                .HasForeignKey(x => x.OperationId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<RequestLog>(e =>
        {
            e.Property(x => x.CorrelationId).HasMaxLength(64).IsRequired();
            e.Property(x => x.OperationKey).HasMaxLength(100).IsRequired();
            e.Property(x => x.Outcome).HasMaxLength(30).IsRequired();
            e.Property(x => x.Reason).HasMaxLength(100).IsRequired();
            e.HasIndex(x => x.StartedAtUtc);
            e.HasIndex(x => x.CorrelationId);
        });

        b.Entity<ConfigurationChange>(e =>
        {
            e.Property(x => x.EntityType).HasMaxLength(50).IsRequired();
            e.Property(x => x.EntityKey).HasMaxLength(100).IsRequired();
            e.Property(x => x.ChangedBy).HasMaxLength(100).IsRequired();
            e.Property(x => x.Summary).HasMaxLength(500).IsRequired();
            e.HasIndex(x => new { x.EntityType, x.EntityKey, x.ChangedAtUtc });
        });
    }
}
