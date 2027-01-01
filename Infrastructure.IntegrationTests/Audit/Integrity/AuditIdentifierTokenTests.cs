using Authority.Records.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Names.Queries.FindNameMatches;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.DomainEvents;
using Shared.Infrastructure.Audit;
using Shared.Infrastructure.Audit.Integrity;

namespace Infrastructure.IntegrationTests.Audit.Integrity;

/// <summary>
/// Roadmap 1.4 PR 5b (D11, CJIS AU-3(3)): an identifier in a row's criteria, or an SSN- or phone-shaped run in typed text,
/// is written as its token under the installation's identifier key, in the accounts database and protected by Data
/// Protection, so a reader of the audit log or of a database copy cannot recover it; a user name with a key of its own that
/// no lookup holds; a lost or changed key fails safe (a new key, the old tokens unmatched, never the value); and a row that
/// holds tokens is MAC'd, sealed and verified as any other.
/// </summary>
public sealed class AuditIdentifierTokenTests : IAsyncLifetime
{
    private const string Ssn = "212-55-1234";
    private AuditIntegrityHarness _h = null!;

    public async Task InitializeAsync()
    {
        _h = await AuditIntegrityHarness.SqliteAsync();
        await _h.StartAllAsync(recordsDatabaseEmpty: true);
    }

    public async Task DisposeAsync() => await _h.DisposeAsync();

    [Fact]
    public async Task Startup_makes_an_identifier_key_and_a_user_name_key_each_stored_only_protected()
    {
        await using var auth = _h.RawAccounts();
        var keys = await auth.AuditKeys.AsNoTracking().ToListAsync();

        Assert.Equal(
            [AuditKeyPurposes.Custody, AuditKeyPurposes.Identifier, AuditKeyPurposes.Integrity, AuditKeyPurposes.UserName],
            keys.Select(k => k.Purpose).Order(StringComparer.Ordinal));
        Assert.All(keys, k =>
        {
            Assert.Equal((AuditKeySources.Generated, (DateTime?)null, (string?)null), (k.Source, k.RetiredUtc, k.KeyCheck));
            Assert.NotNull(k.ProtectedKey);
        });
        Assert.Equal(4, keys.Select(k => k.Id).Distinct().Count());
        // A token names its key by the key's id, never by anything of the secret.
        Assert.Equal((await _h.IdentifierKeys.CurrentAsync()).Id, keys.Single(k => k.Purpose == AuditKeyPurposes.Identifier).Id);
    }

    [Fact]
    public void A_token_is_its_shape_holds_nothing_of_the_identifier_and_names_its_key()
    {
        var token = _h.Tokenizer.Tokenize(AuditIdentifier.SocialSecurityNumber, Ssn);

        Assert.True(AuditIdentifierTokens.IsToken(token));
        Assert.Matches("^idt-[bcdfghjklmnpqrst]{8}-[bcdfghjklmnpqrst]{24}$", token);
        Assert.DoesNotMatch("[0-9aeiou]", token[4..]);
        Assert.Equal(AuditIdentifierTokens.KeyTag(_h.IdentifierKeys.Current().Id), AuditIdentifierTokens.KeyTagOf(token));
        // The leak check knows the shape (as a whole value) and agrees with the application's: looked for, a run of the
        // token's own letters is not found in the whole token, which it leaves out, but is inside other text.
        IdentifierLeakAssert.NotInJson($$"""{ "SocialSecurityNumber": "{{token}}" }""", IdentifierLeakAssert.SsnFragments(Ssn));
        IdentifierLeakAssert.NotInJson($$"""{ "SocialSecurityNumber": "{{token}}" }""", token[13..21]);
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => IdentifierLeakAssert.NotInJson($$"""{ "Note": "[SSN:{{token}}]" }""", token[13..21]));
    }

    [Theory]
    [InlineData(AuditIdentifier.SocialSecurityNumber, "212-55-1234", "212551234")]
    [InlineData(AuditIdentifier.SocialSecurityNumber, "212 55 1234", "２１２５５１２３４")]
    [InlineData(AuditIdentifier.Phone, "(512) 555-0147", "1-512-555-0147")]
    [InlineData(AuditIdentifier.Phone, "512.555.0147", "+1 512 555 0147")]
    [InlineData(AuditIdentifier.Email, " Jane.Doe@Example.com", "jane.doe@example.com")]
    [InlineData(AuditIdentifier.PlateNumber, "abc-123", "ABC 123")]
    [InlineData(AuditIdentifier.DriversLicenseNumber, "tx 1234-5678", "TX12345678")]
    [InlineData(AuditIdentifier.SerialNumber, "1hgcm82633a004352", "1HGCM-82633-A004352")]
    public void The_same_identifier_written_two_ways_has_one_token(AuditIdentifier identifier, string one, string other) =>
        Assert.Equal(_h.Tokenizer.Tokenize(identifier, one), _h.Tokenizer.Tokenize(identifier, other));

    [Fact]
    public void Two_identifiers_and_two_kinds_of_one_number_have_different_tokens()
    {
        var tokens = new[]
        {
            _h.Tokenizer.Tokenize(AuditIdentifier.SocialSecurityNumber, "212551234"),
            _h.Tokenizer.Tokenize(AuditIdentifier.SocialSecurityNumber, "212551235"),
            _h.Tokenizer.Tokenize(AuditIdentifier.DriversLicenseNumber, "212551234"),
            _h.Tokenizer.Tokenize(AuditIdentifier.MiscellaneousNumber, "212551234"),
            _h.Tokenizer.Tokenize(AuditIdentifier.StateIdNumber, "212551234"),
            _h.Tokenizer.Tokenize(AuditIdentifier.FbiNumber, "212551234"),
        };
        Assert.Equal(tokens.Length, tokens.Distinct().Count());
    }

    [Fact]
    public void Every_kind_has_its_own_fixed_code()
    {
        var codes = Enum.GetValues<AuditIdentifier>().Select(AuditIdentifierTokens.Code).ToList();
        Assert.Equal(codes.Count, codes.Distinct().Count());
    }

    [Fact]
    public async Task Another_installation_makes_other_tokens_of_the_same_identifier()
    {
        await using var other = await AuditIntegrityHarness.SqliteAsync();
        await other.StartAllAsync(recordsDatabaseEmpty: true);

        Assert.NotEqual(
            _h.Tokenizer.Tokenize(AuditIdentifier.SocialSecurityNumber, Ssn),
            other.Tokenizer.Tokenize(AuditIdentifier.SocialSecurityNumber, Ssn));
    }

    [Fact]
    public async Task A_restart_with_the_same_Data_Protection_keys_makes_the_same_tokens()
    {
        var before = _h.Tokenizer.Tokenize(AuditIdentifier.SocialSecurityNumber, Ssn);
        var name = _h.Tokenizer.Tokenize(AuditIdentifier.UserName, "tr0ub4dor&3");

        await _h.RestartAsync();
        await _h.StartAllAsync();

        Assert.Equal(before, _h.Tokenizer.Tokenize(AuditIdentifier.SocialSecurityNumber, Ssn));
        Assert.Equal(name, _h.Tokenizer.Tokenize(AuditIdentifier.UserName, "tr0ub4dor&3"));
        Assert.Empty(await _h.IntegrityRowsAsync(IntegrityActions.KeyReplaced));
    }

    [Fact]
    public async Task A_user_name_is_tokenized_with_its_own_key_which_the_identifier_key_and_the_lookup_refuse()
    {
        var name = _h.Tokenizer.Tokenize(AuditIdentifier.UserName, "tr0ub4dor&3");
        var asEmail = _h.Tokenizer.Tokenize(AuditIdentifier.Email, "tr0ub4dor&3");

        Assert.True(AuditIdentifierTokens.IsToken(name));
        Assert.Equal(AuditIdentifierTokens.KeyTag(_h.UserNameKeys.Current().Id), AuditIdentifierTokens.KeyTagOf(name));
        Assert.NotEqual(AuditIdentifierTokens.KeyTagOf(asEmail), AuditIdentifierTokens.KeyTagOf(name));

        // The shared identifier key refuses a user name, and the user-name key (or the integrity key) makes no other token.
        var identifierKey = await _h.IdentifierKeys.CurrentAsync();
        var userNameKey = await _h.UserNameKeys.CurrentAsync();
        var integrityKey = await _h.Keys.CurrentAsync();
        var refused = Assert.Throws<InvalidOperationException>(() => AuditTokens.Make(identifierKey, AuditIdentifier.UserName, "tr0ub4dor&3"));
        Assert.DoesNotContain("tr0ub4dor", refused.Message);
        Assert.Throws<InvalidOperationException>(() => AuditTokens.Make(userNameKey, AuditIdentifier.Email, "tr0ub4dor&3"));
        Assert.Throws<InvalidOperationException>(() => AuditTokens.Make(integrityKey, AuditIdentifier.SocialSecurityNumber, Ssn));
        Assert.Throws<InvalidOperationException>(() => AuditTokens.Make(integrityKey, AuditIdentifier.UserName, "tr0ub4dor&3"));

        // The investigator's lookup will not tokenize a user name, so no search can test guesses against the trail.
        await Assert.ThrowsAsync<ArgumentException>(() => _h.Lookup.TokensForAsync(AuditIdentifier.UserName, "tr0ub4dor&3", default));
        Assert.DoesNotContain(name, await _h.Lookup.TokensForAsync(AuditIdentifier.Email, "tr0ub4dor&3", default));
    }

    [Fact]
    public async Task The_lookup_finds_what_the_tokenizer_wrote()
    {
        var written = _h.Tokenizer.Tokenize(AuditIdentifier.SocialSecurityNumber, Ssn);

        Assert.Equal([written], await _h.Lookup.TokensForAsync(AuditIdentifier.SocialSecurityNumber, "212551234", default));

        // A SID is kept with its leading zeros, and audited as the clerk typed it: the kept number finds that save.
        var typed = _h.Tokenizer.Tokenize(AuditIdentifier.StateIdNumber, "5123456");
        Assert.Contains(typed, await _h.Lookup.TokensForAsync(AuditIdentifier.StateIdNumber, "05123456", default));
    }

    [Fact]
    public async Task A_lost_identifier_key_is_replaced_and_said_so_its_tokens_unmatched_and_the_identifier_never_written()
    {
        var before = _h.Tokenizer.Tokenize(AuditIdentifier.SocialSecurityNumber, Ssn);
        var name = _h.Tokenizer.Tokenize(AuditIdentifier.UserName, "tr0ub4dor&3");
        var lost = await _h.IdentifierKeys.CurrentAsync();

        await _h.RestartAsync(loseDataProtectionKeys: true);
        await _h.StartAllAsync();

        var after = _h.Tokenizer.Tokenize(AuditIdentifier.SocialSecurityNumber, Ssn);
        Assert.True(AuditIdentifierTokens.IsToken(after));
        Assert.NotEqual(before, after);
        Assert.NotEqual(name, _h.Tokenizer.Tokenize(AuditIdentifier.UserName, "tr0ub4dor&3"));

        // The old key is kept, retired and unreadable: a search finds only what the new key made, and knows one key is lost.
        await using (var auth = _h.RawAccounts())
            Assert.NotNull((await auth.AuditKeys.SingleAsync(k => k.Id == lost.Id)).RetiredUtc);
        Assert.Equal(1, await _h.IdentifierKeys.UnreadableCountAsync());
        Assert.Equal([after], await _h.Lookup.TokensForAsync(AuditIdentifier.SocialSecurityNumber, Ssn, default));

        // Written in the trail, once per key, in the system's records chain, with no identifier in it.
        var rows = await _h.IntegrityRowsAsync(IntegrityActions.KeyReplaced);
        Assert.Equal(3, rows.Count);
        Assert.Contains(rows, r => r.Message.Contains("identifier key", StringComparison.Ordinal));
        Assert.Contains(rows, r => r.Message.Contains("user-name key", StringComparison.Ordinal));
        // The custody key was protected by the same lost Data Protection keys (roadmap 1.11, D21).
        Assert.Contains(rows, r => r.Message.Contains("custody key", StringComparison.Ordinal));
        Assert.All(rows, r => IdentifierLeakAssert.NotInJson(r.Payload, IdentifierLeakAssert.SsnFragments(Ssn)));
    }

    [Fact]
    public async Task A_configured_identifier_key_is_never_stored_survives_a_lost_key_ring_and_a_change_of_it_is_said()
    {
        _h.Settings[AuditIdentifierKeyRing.IdentifierKeySetting] = Convert.ToBase64String(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray());
        await _h.RestartAsync();
        await _h.StartAllAsync();
        var configured = _h.Tokenizer.Tokenize(AuditIdentifier.SocialSecurityNumber, Ssn);

        await using (var auth = _h.RawAccounts())
        {
            var current = await auth.AuditKeys.SingleAsync(k => k.Purpose == AuditKeyPurposes.Identifier && k.RetiredUtc == null);
            Assert.Equal((AuditKeySources.Configured, (string?)null), (current.Source, current.ProtectedKey));
            Assert.Matches("^[0-9a-f]{16}$", current.KeyCheck!);
        }

        // The generated key it replaced can still be read, so the lookup matches tokens of either, and the trail says so.
        Assert.Equal(2, (await _h.Lookup.TokensForAsync(AuditIdentifier.SocialSecurityNumber, Ssn, default)).Count);
        var readable = Assert.Single(await _h.IntegrityRowsAsync(IntegrityActions.KeyReplaced));
        Assert.Equal(("Information", "readable"), (readable.Severity, Previous(readable)));

        await _h.RestartAsync(loseDataProtectionKeys: true);
        await _h.StartAllAsync();
        Assert.Equal(configured, _h.Tokenizer.Tokenize(AuditIdentifier.SocialSecurityNumber, Ssn));

        // Another key configured: the one before cannot be read now, so it is replaced and said so.
        _h.Settings[AuditIdentifierKeyRing.IdentifierKeySetting] = Convert.ToBase64String(Enumerable.Range(2, 32).Select(i => (byte)i).ToArray());
        await _h.RestartAsync();
        await _h.StartAllAsync();
        Assert.NotEqual(configured, _h.Tokenizer.Tokenize(AuditIdentifier.SocialSecurityNumber, Ssn));
        Assert.Contains(await _h.IntegrityRowsAsync(IntegrityActions.KeyReplaced),
            r => Purpose(r) == AuditKeyPurposes.Identifier && Previous(r) == "unreadable" && r.Severity == "Warning");
    }

    [Fact]
    public async Task The_identifier_key_may_not_be_the_integrity_key()
    {
        var key = Convert.ToBase64String(Enumerable.Range(7, 32).Select(i => (byte)i).ToArray());
        _h.Settings[AuditKeyRing.IntegrityKeySetting] = key;
        _h.Settings[AuditIdentifierKeyRing.IdentifierKeySetting] = key;
        await _h.RestartAsync();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => _h.IdentifierKeys.EnsureLoadedAsync());
        Assert.DoesNotContain(key, error.Message);
    }

    [Fact]
    public async Task A_stored_key_of_another_purpose_cannot_be_read_as_the_identifier_key()
    {
        // Someone with the accounts database copies the integrity key's protected value into the identifier key's row.
        var identifier = await _h.IdentifierKeys.CurrentAsync();
        var integrityKey = await _h.Keys.CurrentAsync();
        await using (var auth = _h.RawAccounts())
        {
            var integrity = await auth.AuditKeys.AsNoTracking().SingleAsync(k => k.Purpose == AuditKeyPurposes.Integrity);
            await auth.AuditKeys.Where(k => k.Id == identifier.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(k => k.ProtectedKey, integrity.ProtectedKey));
        }

        await _h.RestartAsync();
        await _h.StartAllAsync();

        // It is unreadable under the identifier key's own Data Protection purpose, so it is replaced, never used.
        Assert.NotEqual(identifier.Id, (await _h.IdentifierKeys.CurrentAsync()).Id);
        Assert.Equal(integrityKey.Id, (await _h.Keys.CurrentAsync()).Id);
        Assert.Contains(await _h.IntegrityRowsAsync(IntegrityActions.KeyReplaced),
            r => Purpose(r) == AuditKeyPurposes.Identifier && Previous(r) == "unreadable");
    }

    [Fact]
    public async Task The_first_start_names_each_key_in_the_trail_once()
    {
        var recorded = await _h.IntegrityRowsAsync(IntegrityActions.KeyRecorded);
        Assert.Equal([AuditKeyPurposes.Custody, AuditKeyPurposes.Identifier, AuditKeyPurposes.UserName], recorded.Select(Purpose).Order(StringComparer.Ordinal));
        Assert.Contains(recorded, r => KeyId(r) == _h.IdentifierKeys.Current().Id);
        Assert.Contains(recorded, r => KeyId(r) == _h.CustodyKeys.Current().Id);

        await _h.RestartAsync();
        await _h.StartAllAsync();
        Assert.Equal(3, (await _h.IntegrityRowsAsync(IntegrityActions.KeyRecorded)).Count);
        Assert.Empty(await _h.IntegrityRowsAsync(IntegrityActions.KeyReplaced));
    }

    [Fact]
    public async Task A_key_row_deleted_from_the_accounts_database_is_said_to_be_missing()
    {
        // Someone with the accounts database alone deletes the identifier key, so every earlier token is unmatched.
        var deleted = await _h.IdentifierKeys.CurrentAsync();
        await using (var auth = _h.RawAccounts())
            await auth.AuditKeys.Where(k => k.Id == deleted.Id).ExecuteDeleteAsync();

        await _h.RestartAsync();
        await _h.StartAllAsync();

        var row = Assert.Single(await _h.IntegrityRowsAsync(IntegrityActions.KeyReplaced));
        Assert.Equal((AuditKeyPurposes.Identifier, "missing", "Warning"), (Purpose(row), Previous(row), row.Severity));
        Assert.Equal((await _h.IdentifierKeys.CurrentAsync()).Id, KeyId(row));
        Assert.Contains(deleted.Id.ToString(), row.Message);
    }

    [Fact]
    public async Task A_replacement_whose_row_was_never_written_is_written_by_the_next_start()
    {
        // A start lost the Data Protection keys and replaced the key, then stopped before it wrote its row.
        await _h.RestartAsync(loseDataProtectionKeys: true);
        await _h.IdentifierKeys.EnsureLoadedAsync();
        Assert.Empty(await _h.IntegrityRowsAsync(IntegrityActions.KeyReplaced));

        await _h.RestartAsync();
        await _h.StartAllAsync();

        Assert.Contains(await _h.IntegrityRowsAsync(IntegrityActions.KeyReplaced),
            r => Purpose(r) == AuditKeyPurposes.Identifier && Previous(r) == "unreadable");
    }

    [Fact]
    public async Task An_integrity_key_that_was_the_identifier_key_is_refused()
    {
        var key = Enumerable.Range(120, 32).Select(i => (byte)i).ToArray();
        _h.Settings[AuditIdentifierKeyRing.IdentifierKeySetting] = Convert.ToBase64String(key);
        await _h.RestartAsync();
        await _h.IdentifierKeys.EnsureLoadedAsync();

        // The same key moved to the integrity setting, the identifier setting removed in the same restart.
        _h.Settings.Remove(AuditIdentifierKeyRing.IdentifierKeySetting);
        _h.Settings[AuditKeyRing.IntegrityKeySetting] = Convert.ToBase64String(key);
        await _h.RestartAsync();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => _h.Keys.EnsureLoadedAsync());
        Assert.DoesNotContain(Convert.ToBase64String(key), error.Message);
    }

    [Theory]
    [InlineData(false)] // the configured integrity key with a zero byte added: HMAC takes it for the same key
    [InlineData(true)] // a key that was the configured integrity key before it was rotated out
    public async Task An_identifier_key_HMAC_treats_as_an_integrity_key_is_refused(bool rotatedOut)
    {
        var integrity = Enumerable.Range(40, 32).Select(i => (byte)i).ToArray();
        _h.Settings[AuditKeyRing.IntegrityKeySetting] = Convert.ToBase64String(integrity);
        await _h.RestartAsync();
        await _h.Keys.EnsureLoadedAsync();

        if (rotatedOut)
        {
            _h.Settings[AuditKeyRing.IntegrityKeySetting] = Convert.ToBase64String(Enumerable.Range(80, 32).Select(i => (byte)i).ToArray());
            await _h.RestartAsync();
            await _h.Keys.EnsureLoadedAsync();
            _h.Settings[AuditIdentifierKeyRing.IdentifierKeySetting] = Convert.ToBase64String(integrity);
        }
        else
            _h.Settings[AuditIdentifierKeyRing.IdentifierKeySetting] = Convert.ToBase64String([.. integrity, 0]);
        await _h.RestartAsync();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => _h.IdentifierKeys.EnsureLoadedAsync());
        Assert.Contains(AuditIdentifierKeyRing.IdentifierKeySetting, error.Message);
        Assert.DoesNotContain(Convert.ToBase64String(integrity), error.Message);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{\"purpose\":1,\"keyId\":2}")]
    [InlineData("{\"purpose\":\"identifier\",\"keyId\":[]}")]
    [InlineData("not json")]
    public async Task A_key_row_with_an_unexpected_payload_is_passed_over_and_the_host_still_starts(string payload)
    {
        // Someone with the records database changes the payload of the row naming the identifier key.
        await using (var db = _h.RawRecords())
            await db.AuditLogReadModels.Where(r => r.ActionType == IntegrityActions.KeyRecorded)
                .ExecuteUpdateAsync(set => set.SetProperty(r => r.Payload, payload));

        await _h.RestartAsync();
        await _h.StartAllAsync();

        // The rows passed over name no key, so the keys in use (identifier, user-name, custody) are named again; the verifier
        // reports the changed rows.
        Assert.Equal(6, (await _h.IntegrityRowsAsync(IntegrityActions.KeyRecorded)).Count);
    }

    [Fact]
    public async Task A_reason_a_handler_writes_into_its_own_change_row_is_masked_with_its_token()
    {
        // A duplicate override's reason, as CreateNameHandler adds its row, saved through the host's records context.
        var row = Modules.Records.Application.ReadModels.AuditLogReadModel.Create(
            Guid.NewGuid(), Guid.NewGuid(), "NameDuplicateOverride", "Information", DateTime.UtcNow, AuditIntegrityHarness.Jurisdiction,
            Guid.NewGuid(), 1, "Name", "DuplicateOverridden", AuditIntegrityHarness.User, "Saved a name past possible duplicates.",
            System.Text.Json.JsonSerializer.Serialize(new { Overridden = 2, Reason = $"Shares SSN {Ssn} with his father", Code = "212551234", note = $"call {Ssn}" }));
        await using (var scope = _h.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<Shared.Infrastructure.Persistence.AppDbContext>();
            db.AuditLogReadModels.Add(row);
            await db.SaveChangesAsync();
        }

        var saved = await _h.RowAsync(row.Id);
        var token = _h.Tokenizer.Tokenize(AuditIdentifier.SocialSecurityNumber, Ssn);
        Assert.Equal($"Shares SSN [SSN:{token}] with his father", Field(saved, "Reason"));
        // Only typed text is scrubbed, whatever its casing: a property not named as such keeps its value.
        Assert.Equal($"call [SSN:{token}]", Field(saved, "note"));
        Assert.Equal("212551234", Field(saved, "Code"));

        await _h.SealAllAsync();
        Assert.Equal(0, (await _h.VerifyAsync(full: true)).Breaks);
    }

    [Fact]
    public async Task A_name_edits_row_is_found_by_the_numbers_it_no_longer_holds()
    {
        var name = new Modules.Records.Domain.Entities.Name(
            AuditIntegrityHarness.Jurisdiction, AuditIntegrityHarness.AgencyA, "Person", "Carter", "Marcus", null,
            null, null, null, null, null, null, null, null, null, null, null, null, null, null, false, null);
        name.UpdateDetails(
            "Person", "Carter", "Marcus", null, null, null, new DateTime(1985, 4, 2), "TX-7731 0042", null, null, null, null, null,
            null, "Lubbock", "661773AB4", "J-88213", null, false, null,
            new AgencyCalendar(DateTime.UtcNow, TimeZoneInfo.Utc), new Modules.Records.Domain.Common.Implementations.UserModificationContext(AuditIntegrityHarness.User), primaryPhone: "(806) 555-0142");
        await using (var scope = _h.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<Shared.Infrastructure.Persistence.AppDbContext>();
            db.Names.Add(name);
            await db.SaveChangesAsync();
        }

        await using var records = _h.RawRecords();
        var row = await _h.RowAsync(await records.AuditLogReadModels
            .Where(r => r.AggregateId == name.Id && r.EventType == "NameDetailsUpdated").Select(r => r.Id).SingleAsync());

        // Typed any way, as an investigator's lookup and a search's criteria tokenize them.
        var lookup = _h.Services.GetRequiredService<IAuditIdentifierTokenLookup>();
        foreach (var (kind, typed, property) in new[]
                 {
                     (AuditIdentifier.DriversLicenseNumber, "tx77310042", "DriversLicenseNumber"),
                     (AuditIdentifier.FbiNumber, "661773ab4", "FbiNumber"),
                     (AuditIdentifier.MiscellaneousNumber, "j88213", "LocalNumber"),
                     (AuditIdentifier.DateOfBirth, "1985-04-02", "DateOfBirth"),
                     (AuditIdentifier.Phone, "1 806 555 0142", "PrimaryPhone"),
                 })
            Assert.Equal((await lookup.TokensForAsync(kind, typed, CancellationToken.None))[0], Field(row, property));
        IdentifierLeakAssert.NotInJson(row.Payload, "7731", "0042", "661773AB4", "88213", "806", "0142", "Lubbock");

        await _h.SealAllAsync();
        Assert.Equal(0, (await _h.VerifyAsync(full: true)).Breaks);
    }

    /// <summary>
    /// The tokens of a fixed key, pinned: the label, the field names, each kind's code, the normalizing and the letters
    /// are all part of a token, and changing any of them would leave every token already in the trail unmatched. The
    /// expected values were computed outside .NET, from the construction the spec gives (HMAC-SHA256 over the labelled,
    /// length-prefixed fields; the first twelve bytes in the sixteen consonants).
    /// </summary>
    [Theory]
    [MemberData(nameof(KnownAnswers))]
    public void A_fixed_key_makes_the_same_token_it_always_has(AuditIdentifier identifier, string value, string expected)
    {
        var purpose = identifier == AuditIdentifier.UserName ? AuditKeyPurposes.UserName : AuditKeyPurposes.Identifier;
        var key = new AuditIntegrityKey(
            Guid.Parse("5d1f3c2a-8b47-4e6a-9c10-2f3e4d5a6b7c"), Enumerable.Range(0, 32).Select(i => (byte)i).ToArray(), purpose);

        Assert.Equal(expected, AuditTokens.Make(key, identifier, value));
    }

    public static TheoryData<AuditIdentifier, string, string> KnownAnswers() => new()
    {
        { AuditIdentifier.None, "value", "idt-hrctfqdn-csfsfbhscgksqgjlgqgmkjln" },
        { AuditIdentifier.SocialSecurityNumber, "212-55-1234", "idt-hrctfqdn-nrplkfgrhrrsnhjptbcjdglh" },
        { AuditIdentifier.DriversLicenseNumber, "TX 1234 5678", "idt-hrctfqdn-kphjcpngbgmplmprtcbgllmt" },
        { AuditIdentifier.FbiNumber, "123456AB7", "idt-hrctfqdn-tjnrdtqgkdhfphrbgcqbsfbh" },
        { AuditIdentifier.StateIdNumber, "TX01234567", "idt-hrctfqdn-dlnkjmjttbdbqhppnjjskjbt" },
        { AuditIdentifier.PlateNumber, "abc-123", "idt-hrctfqdn-qtpggjdcdqclghlfphnnjhbs" },
        { AuditIdentifier.SerialNumber, "1HGCM82633A004352", "idt-hrctfqdn-ppnrkqsjlhjnqncggchjqrcf" },
        { AuditIdentifier.Phone, "(512) 555-0147", "idt-hrctfqdn-fctqddprqjdpfhmkqqmqndjh" },
        { AuditIdentifier.Email, "Jane.Doe@Example.com", "idt-hrctfqdn-mqgpdkhnclmqnshbcgqjjpqm" },
        { AuditIdentifier.DateOfBirth, "1985-03-07", "idt-hrctfqdn-mjjjdqkjlrkpppbqnfhslqgg" },
        { AuditIdentifier.MiscellaneousNumber, "MNU-998877", "idt-hrctfqdn-pltpcfcgdblqjcpsqthslflg" },
        { AuditIdentifier.UserName, "officer@example.com", "idt-hrctfqdn-sbksrqfhdmqfpgjqrffjhkbg" },
        { AuditIdentifier.CourtDocumentNumber, "2026-CR-0001", "idt-hrctfqdn-ssldcqrmkdgrlsdpkrpdjhmd" },
        { AuditIdentifier.OrganizationIdentifier, "12-3456789", "idt-hrctfqdn-nmqtbhmlrkfbblmrpqnsbmsd" },
        // Written another way, the same number: its token is the same.
        { AuditIdentifier.OrganizationIdentifier, " 123456789 ", "idt-hrctfqdn-nmqtbhmlrkfbblmrpqnsbmsd" },
    };

    private static string? Purpose(Modules.Records.Application.ReadModels.AuditLogReadModel row) => Field(row, "purpose");
    private static string? Previous(Modules.Records.Application.ReadModels.AuditLogReadModel row) => Field(row, "previous");
    private static Guid? KeyId(Modules.Records.Application.ReadModels.AuditLogReadModel row) =>
        Guid.TryParse(Field(row, "keyId"), out var id) ? id : null;

    private static string? Field(Modules.Records.Application.ReadModels.AuditLogReadModel row, string name) =>
        System.Text.Json.JsonDocument.Parse(row.Payload).RootElement.TryGetProperty(name, out var value) ? value.ToString() : null;

    [Fact]
    public async Task Rows_holding_tokens_are_MACd_sealed_and_verify_with_the_key_replacement_row()
    {
        // An access row whose criteria carry tokens, as the pipeline writes it.
        var criteria = AuditCriteria.Serialize(
            new FindNameMatchesQuery("Individual", "Doe", "Jane", SocialSecurityNumber: Ssn, Phone: "512-555-0147"), _h.Tokenizer);
        var access = await _h.WriteAccessAsync(AuditIntegrityHarness.AgencyA, subjects: 2, payload: criteria);

        // A change row whose typed reason holds an SSN, as AppDbContext builds it with the host's tokenizer.
        var change = AuditLogEntryFactory.CreateFromDomainEvent(
            new IncidentVoidedDomainEvent(Guid.NewGuid(), Guid.NewGuid(), $"Duplicate; caller gave {Ssn} by mistake", RecordStatus.Open),
            AuditIntegrityHarness.Jurisdiction, AuditIntegrityHarness.User, agencyId: AuditIntegrityHarness.AgencyA,
            tokenizer: _h.Tokenizer);
        await using (var scope = _h.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<Shared.Infrastructure.Persistence.AppDbContext>();
            db.AuditLogReadModels.Add(change);
            await db.SaveChangesAsync();
        }

        // And a replaced key's row: the stored user-name key damaged, so the next start cannot read it.
        await using (var auth = _h.RawAccounts())
            await auth.AuditKeys.Where(k => k.Purpose == AuditKeyPurposes.UserName).ExecuteUpdateAsync(set => set.SetProperty(k => k.ProtectedKey, "not a protected key"));
        await _h.RestartAsync();
        await _h.StartAllAsync();

        await _h.SealAllAsync();
        var result = await _h.VerifyAsync(full: true);

        Assert.Equal(0, result.Breaks);
        Assert.Empty(await _h.BreaksAsync());
        var accessRow = await _h.RowAsync(access);
        var changeRow = await _h.RowAsync(change.Id);
        Assert.Null(accessRow.SealFlag);
        Assert.Null(changeRow.SealFlag);
        Assert.NotNull(accessRow.ChainSequence);
        Assert.NotNull(changeRow.ChainSequence);
        Assert.Contains("idt-", accessRow.Payload);
        Assert.Matches(@"\[SSN:idt-[bcdfghjklmnpqrst]{8}-[bcdfghjklmnpqrst]{24}\]", changeRow.Message);
        foreach (var row in new[] { accessRow, changeRow })
        {
            IdentifierLeakAssert.NotInJson(row.Payload, IdentifierLeakAssert.SsnFragments(Ssn));
            IdentifierLeakAssert.NotInText(row.Message, IdentifierLeakAssert.SsnFragments(Ssn));
        }
        Assert.All(await _h.IntegrityRowsAsync(IntegrityActions.KeyReplaced), r => Assert.Null(r.SealFlag));
    }
}
