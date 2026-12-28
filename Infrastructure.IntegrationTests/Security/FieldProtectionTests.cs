using System.Text;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Modules.Records.Application.Abstractions;
using Shared.Infrastructure.Security;

namespace Infrastructure.IntegrationTests.Security;

/// <summary>
/// The field key ring and protector (roadmap 1.6, D13 (a) and (c); built by 1G.0 PR 2, D30), as 1.6's testing plan lists
/// them for the ring: a round trip; a value bound to its place; keys kept in the accounts database, wrapped by Data
/// Protection, never configured; rotation, with every older value still opening; reads that fail closed and say why when
/// the ring's keys are lost; two processes making the first key at once; a digest that is keyed and per context.
/// </summary>
public sealed class FieldProtectionTests : IDisposable
{
    private const string Context = "InterfaceMessageContents:00000000-0000-0000-0000-000000000001";
    private static readonly byte[] Secret = Encoding.UTF8.GetBytes("Quillfeather, Marisol 1990-04-12 DL 41235678");

    private readonly Clock _clock = new(new DateTimeOffset(2026, 12, 21, 18, 0, 0, TimeSpan.Zero));
    private readonly TestFieldKeys _keys;

    public FieldProtectionTests() => _keys = new TestFieldKeys(_clock);

    public void Dispose() => _keys.Dispose();

    [Fact]
    public async Task A_value_round_trips_and_its_stored_form_holds_nothing_of_it()
    {
        var stored = await _keys.Protector.ProtectAsync(Secret, Context);

        Assert.Equal(Secret, await _keys.Protector.RevealAsync(stored, Context));
        Assert.Equal(FieldProtector.FormatV1, stored[0]);
        Assert.Equal(1 + 16 + 12 + 16 + Secret.Length, stored.Length);
        Assert.False(stored.AsSpan().IndexOf(Secret.AsSpan(0, 12)) >= 0, "The stored form holds the value.");
    }

    [Fact]
    public async Task Each_protection_of_one_value_differs()
    {
        var first = await _keys.Protector.ProtectAsync(Secret, Context);
        var second = await _keys.Protector.ProtectAsync(Secret, Context);

        Assert.NotEqual(first, second);
    }

    [Fact]
    public async Task A_value_moved_to_another_place_does_not_open_there()
    {
        var stored = await _keys.Protector.ProtectAsync(Secret, Context);

        var error = await Assert.ThrowsAsync<FieldProtectionException>(() =>
            _keys.Protector.RevealAsync(stored, "InterfaceMessageContents:00000000-0000-0000-0000-000000000002"));

        Assert.Equal(FieldProtectionFailure.NotAuthentic, error.Reason);
        Assert.DoesNotContain("Quillfeather", error.Message);
        Assert.DoesNotContain("InterfaceMessageContents", error.Message);
    }

    [Fact]
    public async Task A_changed_value_fails_its_check()
    {
        var stored = await _keys.Protector.ProtectAsync(Secret, Context);
        stored[^1] ^= 0x01;

        var error = await Assert.ThrowsAsync<FieldProtectionException>(() => _keys.Protector.RevealAsync(stored, Context));

        Assert.Equal(FieldProtectionFailure.NotAuthentic, error.Reason);
    }

    [Fact]
    public async Task A_key_id_rewritten_in_a_stored_value_is_refused()
    {
        var stored = await _keys.Protector.ProtectAsync(Secret, Context);
        Guid.NewGuid().TryWriteBytes(stored.AsSpan(1, 16));

        var error = await Assert.ThrowsAsync<FieldProtectionException>(() => _keys.Protector.RevealAsync(stored, Context));

        Assert.Equal(FieldProtectionFailure.KeyUnknown, error.Reason);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(44)]
    public async Task A_value_this_protector_did_not_make_is_refused_as_such(int length)
    {
        // Empty, or the known format but shorter than its header, nonce and tag (45 bytes).
        var value = new byte[length];
        if (length > 0)
            value[0] = FieldProtector.FormatV1;

        var error = await Assert.ThrowsAsync<FieldProtectionException>(() => _keys.Protector.RevealAsync(value, Context));

        Assert.Equal(FieldProtectionFailure.Malformed, error.Reason);
        Assert.Null(error.KeyId);
    }

    [Fact]
    public async Task A_value_in_a_format_this_server_does_not_know_is_refused_as_such_not_as_a_forgery()
    {
        // A later version's value, read by this one after a rollback: it may open again once that version is back.
        var stored = await _keys.Protector.ProtectAsync(Secret, Context);
        stored[0] = FieldProtector.FormatV1 + 1;

        var error = await Assert.ThrowsAsync<FieldProtectionException>(() => _keys.Protector.RevealAsync(stored, Context));
        var asked = await Assert.ThrowsAsync<FieldProtectionException>(() => _keys.Protector.NeedsNewKeyAsync(stored));

        Assert.Equal(FieldProtectionFailure.FormatUnknown, error.Reason);
        Assert.Equal(FieldProtectionFailure.FormatUnknown, asked.Reason);
        Assert.Null(error.KeyId);
    }

    [Fact]
    public async Task The_keys_are_in_the_accounts_database_wrapped_and_none_is_configured()
    {
        await _keys.Ring.EnsureLoadedAsync();

        var stored = _keys.StoredKeys();
        Assert.Equal(FieldKeyPurposes.All.Order(), stored.Select(k => k.Purpose).Order());
        Assert.All(stored, k =>
        {
            Assert.Null(k.RetiredUtc);
            // Wrapped by Data Protection: longer than the 32 bytes of a key in base64 (44 characters).
            Assert.True(k.ProtectedKey.Length > 44, "The key is stored as it is.");
        });
    }

    [Fact]
    public async Task A_value_made_under_an_old_key_still_opens_after_a_new_key_is_added()
    {
        var old = await _keys.Protector.ProtectAsync(Secret, Context);
        var oldKey = (await _keys.Ring.CurrentAsync(FieldKeyPurposes.Field)).Id;

        var newKey = await _keys.Ring.RotateAsync();
        var made = await _keys.Protector.ProtectAsync(Secret, Context);

        Assert.NotEqual(oldKey, newKey);
        Assert.Equal(newKey, new Guid(made.AsSpan(1, 16)));
        Assert.Equal(Secret, await _keys.Protector.RevealAsync(old, Context));
        Assert.Equal(Secret, await _keys.Protector.RevealAsync(made, Context));
        Assert.True(await _keys.Protector.NeedsNewKeyAsync(old));
        Assert.False(await _keys.Protector.NeedsNewKeyAsync(made));

        var fieldKeys = _keys.StoredKeys().Where(k => k.Purpose == FieldKeyPurposes.Field).ToList();
        Assert.Equal(2, fieldKeys.Count);
        Assert.Single(fieldKeys, k => k.RetiredUtc is null);

        // And in a new process, which reads both from the accounts database.
        _keys.Restart();
        Assert.Equal(Secret, await _keys.Protector.RevealAsync(old, Context));
    }

    [Fact]
    public async Task A_key_another_process_made_is_found_when_a_value_names_it()
    {
        await _keys.Ring.EnsureLoadedAsync();
        var (otherRing, otherProtector, process) = _keys.SecondProcess();
        using (process)
        {
            await otherRing.RotateAsync();
            var made = await otherProtector.ProtectAsync(Secret, Context);

            // Not before a second has passed since this ring last read the database: a value naming an unknown key does not
            // send every read to the accounts database.
            Assert.Equal(FieldProtectionFailure.KeyUnknown,
                (await Assert.ThrowsAsync<FieldProtectionException>(() => _keys.Protector.RevealAsync(made, Context))).Reason);
            _clock.Advance(TimeSpan.FromSeconds(1));
            Assert.Equal(Secret, await _keys.Protector.RevealAsync(made, Context));
            // And this ring now protects with the newer key too.
            Assert.False(await _keys.Protector.NeedsNewKeyAsync(made));
        }
    }

    [Fact]
    public async Task With_the_rings_keys_lost_reads_fail_closed_and_say_why_and_new_values_are_protected_again()
    {
        var stored = await _keys.Protector.ProtectAsync(Secret, Context);
        var lostKey = new Guid(stored.AsSpan(1, 16));

        _keys.LoseDataProtectionKeys();

        var error = await Assert.ThrowsAsync<FieldProtectionException>(() => _keys.Protector.RevealAsync(stored, Context));
        Assert.Equal(FieldProtectionFailure.KeyUnreadable, error.Reason);
        Assert.Equal(lostKey, error.KeyId);
        Assert.Contains(lostKey.ToString(), error.Message);
        Assert.Contains("Data Protection", error.Message);

        // The lost key is kept, retired, and a new one protects from now on.
        var made = await _keys.Protector.ProtectAsync(Secret, Context);
        Assert.NotEqual(lostKey, new Guid(made.AsSpan(1, 16)));
        Assert.Equal(Secret, await _keys.Protector.RevealAsync(made, Context));
        Assert.Contains(_keys.StoredKeys(), k => k.Id == lostKey && k.RetiredUtc is not null);
    }

    [Fact]
    public async Task A_key_that_could_not_be_read_opens_again_once_its_Data_Protection_key_is_back_without_a_restart()
    {
        var stored = await _keys.Protector.ProtectAsync(Secret, Context);
        _keys.LoseDataProtectionKeys();
        Assert.Equal(FieldProtectionFailure.KeyUnreadable,
            (await Assert.ThrowsAsync<FieldProtectionException>(() => _keys.Protector.RevealAsync(stored, Context))).Reason);

        _keys.RestoreDataProtectionKeys();
        _clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(Secret, await _keys.Protector.RevealAsync(stored, Context));
    }

    [Fact]
    public async Task A_second_process_uses_the_keys_the_first_made_and_makes_none_of_its_own()
    {
        await _keys.Ring.EnsureLoadedAsync();
        var (otherRing, otherProtector, process) = _keys.SecondProcess();
        using (process)
        {
            await otherRing.EnsureLoadedAsync();

            Assert.Equal(FieldKeyPurposes.All.Count, _keys.StoredKeys().Count);
            Assert.Equal((await _keys.Ring.CurrentAsync(FieldKeyPurposes.Field)).Id, (await otherRing.CurrentAsync(FieldKeyPurposes.Field)).Id);
            Assert.Equal(Secret, await otherProtector.RevealAsync(await _keys.Protector.ProtectAsync(Secret, Context), Context));
        }
    }

    [Fact]
    public async Task A_digest_is_keyed_stable_and_differs_by_context()
    {
        var digest = await _keys.Protector.DigestAsync(Secret, "InterfaceMessages:a");

        Assert.Matches("^[0-9a-f]{64}$", digest);
        Assert.Equal(digest, await _keys.Protector.DigestAsync(Secret, "InterfaceMessages:a"));
        Assert.NotEqual(digest, await _keys.Protector.DigestAsync(Secret, "InterfaceMessages:b"));
        // Not a plain hash anyone can check against a guess.
        Assert.NotEqual(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Secret)), digest);

        // The field key's rotation leaves digests as they were.
        await _keys.Ring.RotateAsync();
        Assert.Equal(digest, await _keys.Protector.DigestAsync(Secret, "InterfaceMessages:a"));
    }

    [Fact]
    public void A_digest_is_the_keyed_hash_of_the_context_length_the_context_and_the_value()
    {
        // A known answer, so a change to the framing (which would stop every stored digest matching) fails here.
        var secret = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
        var key = new FieldKeyMaterial(Guid.Parse("00000000-0000-0000-0000-00000000000d"), FieldKeyPurposes.Digest, secret);

        static byte[] Framed(string context, string value)
        {
            var c = Encoding.UTF8.GetBytes(context);
            var v = Encoding.UTF8.GetBytes(value);
            var framed = new byte[4 + c.Length + v.Length];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(framed, c.Length);
            c.CopyTo(framed, 4);
            v.CopyTo(framed, 4 + c.Length);
            return framed;
        }

        Assert.Equal(
            Convert.ToHexStringLower(System.Security.Cryptography.HMACSHA256.HashData(secret, Framed("InterfaceMessages:a", "plate ABC1234"))),
            key.Digest(Encoding.UTF8.GetBytes("InterfaceMessages:a"), Encoding.UTF8.GetBytes("plate ABC1234")));
        // The length keeps the context and the value apart: "ab" then "c" is not "a" then "bc".
        Assert.NotEqual(
            key.Digest(Encoding.UTF8.GetBytes("ab"), Encoding.UTF8.GetBytes("c")),
            key.Digest(Encoding.UTF8.GetBytes("a"), Encoding.UTF8.GetBytes("bc")));
    }

    [Fact]
    public async Task A_key_names_only_its_id_when_printed()
    {
        var key = await _keys.Ring.CurrentAsync(FieldKeyPurposes.Field);

        Assert.Equal($"Field key {key.Id} (field)", key.ToString());
    }

    [Fact]
    public async Task A_place_must_be_given()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _keys.Protector.ProtectAsync(Secret, " "));
        await Assert.ThrowsAsync<ArgumentException>(() => _keys.Protector.RevealAsync(new byte[60], ""));
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }
}
