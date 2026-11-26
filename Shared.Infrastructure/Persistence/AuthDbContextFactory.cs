using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Shared.Infrastructure.Persistence;

public class AuthDbContextFactory : IDesignTimeDbContextFactory<AuthDbContext>
{
    public AuthDbContext CreateDbContext(string[] args)
    {
        var configuration = DesignTimeConfiguration.Build();

        var optionsBuilder = new DbContextOptionsBuilder<AuthDbContext>();

        var provider = DatabaseProviderResolver.Resolve(configuration);
        var connectionString = DatabaseProviderResolver.GetConnectionString(
            configuration, provider, isAuth: true);
        var migrationsAssembly = typeof(AuthDbContext).Assembly.FullName;

        if (provider == DatabaseProvider.SqlServer)
        {
            optionsBuilder.UseSqlServer(connectionString,
                sql => sql.MigrationsAssembly(migrationsAssembly));
            optionsBuilder.ReplaceService<IMigrationsAssembly, SqlServerMigrationsAssembly>();
        }
        else if (provider == DatabaseProvider.Postgres)
        {
            optionsBuilder.UseNpgsql(connectionString,
                npgsql => npgsql.MigrationsAssembly(migrationsAssembly));
            optionsBuilder.ReplaceService<IMigrationsAssembly, PostgresMigrationsAssembly>();
        }
        else
        {
            optionsBuilder.UseSqlite(connectionString,
                sqlite => sqlite.MigrationsAssembly(migrationsAssembly));
            optionsBuilder.ReplaceService<IMigrationsAssembly, SqliteMigrationsAssembly>();
        }

        return new AuthDbContext(optionsBuilder.Options);
    }
}
