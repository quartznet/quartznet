using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Quartz.Documentation.Samples.Stores;

// Samples for docs/_content/docs/4.x/stores/ef-core.md.

#region sample_efcore_dbcontext

public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // your own entities, then Quartz's tables: the dialect follows the context's provider
        modelBuilder.AddQuartzTables(Database.ProviderName);
    }
}

#endregion

public sealed class SchemaDbContext(DbContextOptions<SchemaDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        #region sample_efcore_schema

        modelBuilder.AddQuartzTables(Database.ProviderName, tables =>
        {
            tables.Schema = "quartz";      // PostgreSQL and SQL Server; unset: the model's default schema
            tables.TablePrefix = "QRTZ_";  // the default
        });

        #endregion
    }
}

#region sample_efcore_first_migration

public partial class AddQuartz : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // ... the CreateTable and CreateIndex calls dotnet ef wrote ...

        // what the model cannot say: SQLite's delete triggers, MySQL's descending index column
        migrationBuilder.CompleteQuartzSchema();
    }
}

#endregion

#region sample_efcore_move

public partial class MoveToQuartzEntityFrameworkCore : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // replaces everything dotnet ef wrote here; the options are AddQuartzTables's,
        // and Schema is for PostgreSQL and SQL Server only
        migrationBuilder.MoveQuartzTablesFromAppAny(tables => tables.Schema = "quartz");
    }

    // one-way: what dotnet ef wrote here would undo the repairs, and rebuild every table on SQLite
    protected override void Down(MigrationBuilder migrationBuilder)
    {
    }
}

#endregion
