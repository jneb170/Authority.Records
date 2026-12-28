using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Domain.Common;
using Npgsql;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Postgres;

/// <summary>
/// The migration of roadmap 3.11 PR 4b-2, which deletes the region's eight old setting columns and the old table of people's own
/// shortcuts, on a real PostgreSQL. Deleting is for good, so what matters most is when it refuses: wherever a value was not copied
/// to where it is kept now it stops, deletes nothing and says what to do, and doing that lets it through.
/// </summary>
public sealed class DropRegionSettingColumnsTests(DropRegionSettingColumnsTests.BeforeTheDrop before)
    : IClassFixture<DropRegionSettingColumnsTests.BeforeTheDrop>
{
    private const string RegionCopy = "3.11/region-settings-copy";
    private const string ShortcutsCopy = "3.11/own-shortcuts-copy";
    private const string TheMigration = "DropRegionSettingColumnsAndUserHotkeyOverrides";

    /// <summary>One version, by its full revision: "the version before" is another one in each later release, and has no copy step.</summary>
    private const string TheVersionWithTheCopies =
        "Install the version of 23 December 2026, revision 567c9fc338370b4c1c7f3fae52023eba7939c2db, and start it once";

    private static readonly Guid Region = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid Other = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002");
    private static readonly Guid Officer = Guid.NewGuid();
    private static readonly Guid Sergeant = Guid.NewGuid();

    /// <summary>When the copies ran.</summary>
    private static readonly DateTime Copied = new(2026, 12, 23, 2, 15, 0, DateTimeKind.Utc);

    /// <summary>The seven columns whose values moved, with one a region could have chosen, and the setting's title on the page.</summary>
    private static readonly (string Column, string Chosen, string Title)[] Moved =
    [
        ("HotkeyNew", "'Ctrl+N'", "Shortcut: New"),
        ("HotkeyModify", "'alt + m'", "Shortcut: Modify"),
        ("HotkeySave", "'Ctrl+Shift+S'", "Shortcut: Save"),
        ("HotkeyRelease", "'F9'", "Shortcut: Release"),
        ("AutoLinkNamesOnDefinitiveIdentifier", "true", "Link a new person with a matching FBI number"),
        ("MustCloseAllArrests", "true", "Arrests closed before the incident"),
        ("MustCloseAllCitations", "true", "Citation close rule"),
    ];

    private readonly PostgresTestDatabase? _records = before.Fresh();

    private PostgresTestDatabase Records => _records!;

    // ---- What was copied goes ----

    [PostgresFact]
    public async Task Once_everything_was_copied_the_columns_and_the_table_go_and_nothing_else()
    {
        MarkCopied(RegionCopy, ShortcutsCopy);
        foreach (var (column, chosen, _) in Moved)
        {
            Choose(Region, column, chosen);
            Keep(Region, column);
        }
        Choose(Region, "GoogleMapsApiKey", "'maps-key-of-the-region'");
        Shortcut(Officer, "save", Copied.AddDays(-1));
        Own(Officer, "HotkeySave", "Alt+P");
        var kept = Kept();

        await MigrateAsync();

        Assert.Equal(["GoogleMapsApiKey", "Id", "JurisdictionId"], Columns("JurisdictionConfigurations"));
        Assert.Empty(Columns("UserHotkeyOverrides"));
        Assert.Equal(kept, Kept());
        // The application starts on it, with the migrations made since, and reads and changes the Maps key.
        await using var db = Records.CreateAppContext();
        await db.Database.MigrateAsync();
        await PostgresDatabaseStartup.RequireTheModelsTablesAsync(db, Records.Name);
        var config = await db.JurisdictionConfigurations.IgnoreQueryFilters().SingleAsync();
        Assert.Equal("maps-key-of-the-region", config.GoogleMapsApiKey);
        config.UpdateGoogleMapsApiKey("a-new-key");
        db.JurisdictionConfigurations.Add(new JurisdictionConfiguration(Other));
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// A new installation and the demo's nightly reset have no mark when the migrations run and nothing to lose. Neither has a region
    /// that never chose: its columns are empty, or hold the product's own keys. The column nothing ever read is not asked about.
    /// </summary>
    [PostgresFact]
    public async Task With_nothing_chosen_it_needs_no_copy()
    {
        Choose(Region, "HotkeyNew", "'Alt+N'");
        Choose(Region, "HotkeyModify", "'F2'");
        Choose(Region, "HotkeySave", "'Alt+S'");
        Choose(Region, "HotkeyRelease", "'Escape'");
        Choose(Other, "HotkeySave", "'  '");
        Choose(Other, "MustCloseArrestsBeforeIncidentClose", "true");

        await MigrateAsync();

        Assert.Equal(["GoogleMapsApiKey", "Id", "JurisdictionId"], Columns("JurisdictionConfigurations"));
    }

    // ---- What was not copied stops it ----

    /// <summary>An installation that skips the versions with the copies: migrations run before start-up steps, so nothing has copied yet.</summary>
    [PostgresFact]
    public async Task Any_of_the_regions_seven_values_stops_it_where_the_copy_never_ran()
    {
        foreach (var (column, chosen, title) in Moved)
        {
            Run("DELETE FROM \"JurisdictionConfigurations\"");
            Choose(Region, column, chosen);

            var message = await RefusedAsync();

            Assert.Contains($"Region settings never copied (region {Region}: {title}).", message, StringComparison.Ordinal);
            Assert.EndsWith($"\nWhat to do: {TheVersionWithTheCopies}: it copies what was never copied. Then install this version again.", message, StringComparison.Ordinal);
            Assert.DoesNotContain(chosen.Trim('\''), message.Replace(title, "", StringComparison.Ordinal), StringComparison.Ordinal);
        }

        // The version before copies it and leaves its mark.
        MarkCopied(RegionCopy);
        Keep(Region, Moved[^1].Column);
        await MigrateAsync();
    }

    /// <summary>
    /// The copy ran and left something behind: a shortcut too long to be a setting, or a change made afterwards on a version from
    /// before it. The way out is the region's page: a value there, and a reset if it is not wanted, leave a row.
    /// </summary>
    [PostgresFact]
    public async Task A_value_the_copy_left_behind_stops_it_until_the_region_has_chosen()
    {
        MarkCopied(RegionCopy, ShortcutsCopy);
        Choose(Region, "HotkeySave", $"'{new string('x', 501)}'");
        Choose(Region, "MustCloseAllArrests", "true");
        Choose(Region, "HotkeyNew", "'Alt+B'");
        Keep(Region, "HotkeyNew");
        Choose(Other, "AutoLinkNamesOnDefinitiveIdentifier", "true");
        // Another region's row is not this one's.
        Keep(Other, "MustCloseAllArrests");

        var message = await RefusedAsync();

        Assert.Contains(
            $"(region {Region}: Shortcut: Save, Arrests closed before the incident; region {Other}: Link a new person with a matching FBI number)",
            message, StringComparison.Ordinal);
        Assert.EndsWith(
            $"\nWhat to do: {TheVersionWithTheCopies}. There, as the region's administrator (the Super user can add one, under Jurisdictions), open Region settings, "
            + "change each setting named above and save, and then set it as the region wants it. Then install this version again.",
            message, StringComparison.Ordinal);
        Assert.DoesNotContain("xxx", message, StringComparison.Ordinal);

        Keep(Region, "HotkeySave");
        Keep(Region, "MustCloseAllArrests", reset: true);
        Assert.Contains($"(region {Other}: ", await RefusedAsync(), StringComparison.Ordinal);
        Keep(Other, "AutoLinkNamesOnDefinitiveIdentifier");
        await MigrateAsync();
    }

    /// <summary>
    /// A version from before the copy, put back, changed a value the copy had made a row of: the row nobody has touched since says what the
    /// region had before. Once somebody has changed the row, or made it, the region has chosen since, and the column is not asked about.
    /// </summary>
    [PostgresFact]
    public async Task A_value_changed_after_it_was_copied_stops_it_until_the_region_has_chosen()
    {
        MarkCopied(RegionCopy, ShortcutsCopy);
        // As they were copied.
        Choose(Region, "HotkeyNew", "'alt + m'");
        Keep(Region, "HotkeyNew", "alt + m", byTheCopy: true);
        Choose(Region, "MustCloseAllArrests", "true");
        Keep(Region, "MustCloseAllArrests", "On", byTheCopy: true);
        // Changed since: to another value, and back to the product's own.
        Choose(Region, "HotkeySave", "'Alt+Q'");
        Keep(Region, "HotkeySave", "Alt+G", byTheCopy: true);
        Choose(Region, "HotkeyRelease", "NULL");
        Keep(Region, "HotkeyRelease", "F9", byTheCopy: true);
        Choose(Region, "AutoLinkNamesOnDefinitiveIdentifier", "false");
        Keep(Region, "AutoLinkNamesOnDefinitiveIdentifier", "On", byTheCopy: true);
        // A row the region made or changed itself says otherwise for a reason.
        Choose(Other, "HotkeySave", "'Alt+Q'");
        Keep(Other, "HotkeySave", "Alt+G");

        Assert.Contains(
            $"after it (region {Region}: Shortcut: Save, Shortcut: Release, Link a new person with a matching FBI number).",
            await RefusedAsync(), StringComparison.Ordinal);

        // Changed on the page, and changed back or reset.
        Run("UPDATE \"JurisdictionSettings\" SET \"ModifiedAt\" = now(), \"IsDeleted\" = \"Key\" = 'HotkeyRelease' WHERE \"Key\" IN ('HotkeySave', 'HotkeyRelease', 'AutoLinkNamesOnDefinitiveIdentifier')");
        await MigrateAsync();
    }

    /// <summary>No page can switch the citation rule on, so there would be no way out; no version ever wrote its column either.</summary>
    [PostgresFact]
    public async Task The_citation_rule_switched_on_by_hand_after_the_copy_does_not_stop_it()
    {
        MarkCopied(RegionCopy);
        Choose(Region, "MustCloseAllCitations", "true");

        await MigrateAsync();
    }

    [PostgresFact]
    public async Task Peoples_own_shortcuts_stop_it_where_the_copy_never_ran()
    {
        MarkCopied(RegionCopy);
        Shortcut(Officer, "save", Copied);
        Shortcut(Officer, "new", Copied);
        Shortcut(Sergeant, "save", Copied);

        var message = await RefusedAsync();

        Assert.Contains("Keyboard shortcuts people chose for themselves, never copied (shortcuts: 3; people: 2).", message, StringComparison.Ordinal);
        Assert.DoesNotContain(Officer.ToString(), message, StringComparison.Ordinal);
        Assert.EndsWith($"\nWhat to do: {TheVersionWithTheCopies}: it copies what was never copied. Then install this version again.", message, StringComparison.Ordinal);

        MarkCopied(ShortcutsCopy);
        await MigrateAsync();
    }

    /// <summary>
    /// A version from before the copy, put back for a while, writes its own table, which nothing has read since. Copying again would
    /// pass over whoever has a row for that action, and bring back what somebody has given up, so the message asks for neither: the
    /// statement in it, run as it stands, deletes those shortcuts and no other, and leaves what people press today.
    /// </summary>
    [PostgresFact]
    public async Task A_shortcut_set_after_the_copy_stops_it_until_the_administrator_deletes_it()
    {
        MarkCopied(RegionCopy, ShortcutsCopy);
        Shortcut(Officer, "save", Copied);
        Shortcut(Officer, "new", Copied.AddDays(3));
        Shortcut(Sergeant, "new", Copied.AddDays(3));
        Own(Officer, "HotkeyNew", "Alt+K");
        var kept = Kept();

        var message = await RefusedAsync();

        Assert.Contains("set on an older version after the copy (shortcuts: 2; people: 2)", message, StringComparison.Ordinal);
        Assert.DoesNotContain("Install the version of", message, StringComparison.Ordinal);

        var statement = message[message.IndexOf("DELETE FROM", StringComparison.Ordinal)..];
        Run(statement[..(statement.IndexOf(';', StringComparison.Ordinal) + 1)]);
        Assert.Equal(["save"], Records.Query("SELECT \"Action\" FROM \"UserHotkeyOverrides\""));
        await MigrateAsync();
        Assert.Equal(kept, Kept());
    }

    [PostgresFact]
    public async Task Everything_that_is_wrong_is_said_at_once()
    {
        MarkCopied(RegionCopy);
        Choose(Region, "HotkeySave", "'Alt+G'");
        Shortcut(Officer, "save", Copied);

        Assert.Equal(
            $"""
            This version deletes the old places of the region's settings and of people's own keyboard shortcuts, and some of what they hold is nowhere else. It has not started, and nothing was deleted (roadmap 3.11 PR 4b-2).
            - Region settings left out of the copy, as too long or as changed on an older version after it (region {Region}: Shortcut: Save).
            - Keyboard shortcuts people chose for themselves, never copied (shortcuts: 1; people: 1).
            What to do: Install the version of 23 December 2026, revision 567c9fc338370b4c1c7f3fae52023eba7939c2db, and start it once: it copies what was never copied. There, as the region's administrator (the Super user can add one, under Jurisdictions), open Region settings, change each setting named above and save, and then set it as the region wants it. Then install this version again.
            """.ReplaceLineEndings("\n"),
            await RefusedAsync());
    }

    // ---- Undone ----

    [PostgresFact]
    public async Task Undone_the_columns_and_the_table_are_as_they_were_and_empty()
    {
        var was = Schema();
        Choose(Region, "GoogleMapsApiKey", "'maps-key-of-the-region'");
        await MigrateAsync();
        Assert.NotEqual(was, Schema());

        await MigrateAsync(before.Previous);

        Assert.Equal(was, Schema());
        Assert.Equal(["maps-key-of-the-region"], Records.Query("SELECT \"GoogleMapsApiKey\" FROM \"JurisdictionConfigurations\" WHERE \"HotkeySave\" IS NULL AND NOT \"MustCloseAllArrests\""));
    }

    // ---- Support ----

    /// <summary>The records database as the migrations before this one build it, once for the class; each test gets a copy.</summary>
    public sealed class BeforeTheDrop : IDisposable
    {
        private readonly PostgresTestDatabase? _database;

        public BeforeTheDrop()
        {
            if (!PostgresTestServer.IsConfigured)
                return;
            _database = new PostgresTestDatabase();
            using var db = _database.CreateAppContext();
            var all = db.Database.GetMigrations().ToList();
            Previous = all[all.FindIndex(m => m.EndsWith(TheMigration, StringComparison.Ordinal)) - 1];
            db.GetInfrastructure().GetRequiredService<IMigrator>().Migrate(Previous);
            _database.BackUp();
        }

        /// <summary>The migration before this one, whichever that is.</summary>
        public string Previous { get; } = "";

        public PostgresTestDatabase? Fresh()
        {
            _database?.Restore();
            return _database;
        }

        public void Dispose() => _database?.Dispose();
    }

    private async Task MigrateAsync(string? to = null)
    {
        await using var db = Records.CreateAppContext();
        await db.GetInfrastructure().GetRequiredService<IMigrator>().MigrateAsync(to ?? TheMigration);
    }

    /// <summary>The migration stops: every row, column and table it asks about is as it was, and it is not recorded as applied. Returns what it says.</summary>
    private async Task<string> RefusedAsync()
    {
        var (schema, rows) = (Schema(), Old());

        var refused = await Assert.ThrowsAsync<PostgresException>(() => MigrateAsync());

        // Not one Npgsql takes for a passing fault, which EF would wrap in advice to try again.
        Assert.Equal(PostgresErrorCodes.RaiseException, refused.SqlState);
        Assert.Equal(schema, Schema());
        Assert.Equal(rows, Old());
        Assert.Equal([before.Previous], Records.Query("SELECT max(\"MigrationId\") FROM \"__EFMigrationsHistory\""));
        return refused.MessageText;
    }

    private void Run(string sql) => Records.Query(sql);

    private void MarkCopied(params string[] steps)
    {
        foreach (var step in steps)
            Run($"""INSERT INTO "CompletedDataSteps" ("Key", "CompletedAtUtc") VALUES ('{step}', '{Copied:O}')""");
    }

    /// <summary>What a region has in a column of the old table, as a version that used it stored it.</summary>
    private void Choose(Guid region, string column, string value)
    {
        Run($"""INSERT INTO "JurisdictionConfigurations" ("Id", "JurisdictionId", "AutoLinkNamesOnDefinitiveIdentifier", "MustCloseAllArrests", "MustCloseAllCitations", "MustCloseArrestsBeforeIncidentClose") VALUES (gen_random_uuid(), '{region}', false, false, false, false) ON CONFLICT DO NOTHING""");
        Run($"""UPDATE "JurisdictionConfigurations" SET "{column}" = {value} WHERE "JurisdictionId" = '{region}'""");
    }

    /// <summary>
    /// A region's row of a setting where it is kept now, whatever its value has become since: made by an administrator or, by the copy,
    /// by nobody and with one time for both dates.
    /// </summary>
    private void Keep(Guid region, string key, string value = "changed since", bool reset = false, bool byTheCopy = false) =>
        Run($"""INSERT INTO "JurisdictionSettings" ("Id", "JurisdictionId", "Key", "Value", "Locked", "Version", "CreatedAt", "CreatedBy", "ModifiedAt", "IsDeleted", "RowVersion") VALUES (gen_random_uuid(), '{region}', '{key}', '{value}', false, 1, '{Copied:O}', '{(byTheCopy ? Guid.Empty : Guid.NewGuid())}', '{Copied:O}', {reset}, '\x00')""");

    private void Shortcut(Guid person, string action, DateTime at) =>
        Run($"""INSERT INTO "UserHotkeyOverrides" ("Id", "JurisdictionId", "AgencyId", "UserId", "Action", "Binding", "UpdatedAtUtc") VALUES (gen_random_uuid(), '{Region}', gen_random_uuid(), '{person}', '{action}', 'Alt+P', '{at:O}')""");

    /// <summary>A person's own shortcut where it is kept now.</summary>
    private void Own(Guid person, string key, string value) =>
        Run($"""INSERT INTO "UserSettings" ("Id", "JurisdictionId", "UserId", "Key", "Value", "UpdatedAtUtc") VALUES (gen_random_uuid(), '{Region}', '{person}', '{key}', '{value}', now())""");

    private List<string?> Kept() =>
        Records.Query("SELECT s::text FROM \"JurisdictionSettings\" s UNION ALL SELECT s::text FROM \"UserSettings\" s UNION ALL SELECT s::text FROM \"CompletedDataSteps\" s ORDER BY 1");

    private List<string?> Old() =>
        Records.Query("SELECT s::text FROM \"JurisdictionConfigurations\" s UNION ALL SELECT s::text FROM \"UserHotkeyOverrides\" s ORDER BY 1");

    private List<string?> Columns(string table) =>
        Records.Query($"SELECT column_name FROM information_schema.columns WHERE table_name = '{table}' ORDER BY column_name COLLATE \"C\"");

    /// <summary>Every column and index of both tables, as the database describes them.</summary>
    private List<string?> Schema() =>
        Records.Query("""
            SELECT concat_ws(' ', table_name, column_name, data_type, character_maximum_length, is_nullable, column_default) FROM information_schema.columns
            WHERE table_name IN ('JurisdictionConfigurations', 'UserHotkeyOverrides')
            UNION ALL SELECT indexdef FROM pg_indexes WHERE tablename IN ('JurisdictionConfigurations', 'UserHotkeyOverrides') ORDER BY 1
            """);
}
