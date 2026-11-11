using Microsoft.EntityFrameworkCore;
using SecureProxy.Api.Domain;

namespace SecureProxy.Api.Data;

/// <summary>Development-only demo data. Never runs outside Development.</summary>
public static class DevSeeder
{
    public static async Task SeedAsync(ProxyDbContext db)
    {
        if (db.Database.GetMigrations().Any()) await db.Database.MigrateAsync();
        else await db.Database.EnsureCreatedAsync();

        if (await db.Destinations.AnyAsync()) return;

        var dest = new Destination { Name = "JsonPlaceholder", BaseUrl = "https://jsonplaceholder.typicode.com/", TimeoutMs = 5000 };
        var profile = new EncryptionProfile { Name = "DemoProfile", KeyReference = "DemoKey" };

        var get = new Operation { Key = "customer.get", Destination = dest, Method = "GET", PathTemplate = "users/{urlId}" };
        get.ParameterRules.Add(new ParameterRule { Name = "urlId", Location = ParameterLocation.Path, Type = ParameterType.Integer, Required = true, Min = 1, Max = 100000 });
        get.HeaderRules.Add(new HeaderRule { HeaderName = "X-Tenant-Id", Required = false });

        var create = new Operation
        {
            Key = "note.create", Destination = dest, Method = "POST", PathTemplate = "posts",
            EncryptionRequired = true, EncryptionProfile = profile
        };
        create.ParameterRules.Add(new ParameterRule { Name = "urlId", Location = ParameterLocation.Body, Type = ParameterType.Integer, Required = true, Min = 1, Max = 100000 });
        create.ParameterRules.Add(new ParameterRule { Name = "title", Location = ParameterLocation.Body, Type = ParameterType.String, Required = true, MaxLength = 100 });
        create.HeaderRules.Add(new HeaderRule { HeaderName = "Idempotency-Key", Required = false });

        db.Operations.AddRange(get, create);
        await db.SaveChangesAsync();
    }
}
