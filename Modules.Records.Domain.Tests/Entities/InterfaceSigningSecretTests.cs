using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>
/// The secret a connection signs what it sends with (roadmap 1G.0 PR 13, D30): what text is taken for one, how long it lasts, what its storing tells, and that a
/// connection which cannot send yet does not go live.
/// </summary>
public sealed class InterfaceSigningSecretTests
{
    private const string Random = "kT7wQ2mZ9xR4vB6nL8pJ3hF5dS1gY0cA";
    private static readonly Guid Admin = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 12, 21, 15, 0, 0, DateTimeKind.Utc);
    private static readonly byte[] Encrypted = [1, 2, 3];

    private static InterfaceConnection Connection()
    {
        var connection = InterfaceConnection.Create(Guid.NewGuid(), Guid.NewGuid(), "jail-https", "County jail", Admin, Now);
        connection.StartTesting([], Admin, Now);
        connection.ClearDomainEvents();
        return connection;
    }

    [Theory]
    [InlineData(Random)]
    [InlineData("  " + Random + "\r\n")]
    public void A_random_text_is_a_secret_without_the_blanks_a_copy_brings(string text) => Assert.Equal(Random, InterfaceSigningSecret.Checked(text));

    [Theory]
    [InlineData(null, "interface.secret.length")]
    [InlineData("", "interface.secret.length")]
    [InlineData("kT7wQ2mZ9xR4vB6nL8pJ3hF5dS1gY0c", "interface.secret.length")]
    [InlineData("kT7wQ2mZ9xR4vB6nL8pJ3hF5dS1gY0\tA", "interface.secret.characters")]
    [InlineData("kT7wQ2mZ9xR4vB6nL8pJ3hF5dS1gY0\u2013A", "interface.secret.characters")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "interface.secret.weak")]
    [InlineData("passwordpasswordpasswordpassword", "interface.secret.weak")]
    public void What_could_be_guessed_or_read_two_ways_is_none(string? text, string code) =>
        Assert.Equal(code, Assert.Throws<DomainException>(() => InterfaceSigningSecret.Checked(text)).Code);

    [Fact]
    public void Its_length_has_an_end() =>
        Assert.Equal("interface.secret.length", Assert.Throws<DomainException>(() => InterfaceSigningSecret.Checked(string.Concat(Enumerable.Repeat(Random, 9)))).Code);

    [Theory]
    [InlineData(90, 90)]
    [InlineData(4000, 365)]
    public void It_signs_until_the_agencys_days_are_over_a_year_at_most(int days, int lasts)
    {
        var secret = Connection().StoreSigningSecret(null, Encrypted, days, Admin, Now);

        Assert.Equal((Now, Now.AddDays(lasts), Admin, 1), (secret.StoredUtc, secret.EndsUtc, secret.StoredByUserId, secret.Revision));
        Assert.True(secret.WorksAt(secret.EndsUtc.AddSeconds(-1)));
        Assert.False(secret.WorksAt(secret.EndsUtc));
    }

    [Fact]
    public void Storing_one_tells_that_and_until_when_and_a_second_takes_its_place()
    {
        var connection = Connection();
        var version = connection.Version;

        var secret = connection.StoreSigningSecret(null, Encrypted, 90, Admin, Now);
        var again = connection.StoreSigningSecret(secret, [4, 5], 90, Admin, Now.AddDays(1));

        Assert.Same(secret, again);
        Assert.Equal((2L, version + 2), (again.Revision, connection.Version));
        Assert.Equal([4, 5], again.Protected);
        Assert.Equal([false, true], connection.DomainEvents.OfType<InterfaceSigningSecretStoredDomainEvent>().Select(e => e.Replaces));
        Assert.Equal(["Signing secret stored, for at most 90 days.", "Signing secret replaced, for at most 90 days."],
            connection.Changes.Where(c => c.Kind == InterfaceConnectionChangeKinds.SecretStored).Select(c => c.Summary));
    }

    [Fact]
    public void Another_connections_row_an_unencrypted_one_and_a_retired_connection_are_refused()
    {
        var connection = Connection();
        var others = Connection().StoreSigningSecret(null, Encrypted, 90, Admin, Now);

        Assert.Throws<ArgumentException>(() => connection.StoreSigningSecret(others, Encrypted, 90, Admin, Now));
        Assert.Throws<ArgumentException>(() => connection.StoreSigningSecret(null, [], 90, Admin, Now));
        connection.Retire(Admin, Now);
        Assert.Throws<DomainException>(() => connection.StoreSigningSecret(null, Encrypted, 90, Admin, Now));
    }

    [Fact]
    public void A_connection_that_lacks_what_sending_takes_does_not_go_live()
    {
        var connection = Connection();
        var activation = new InterfaceActivation(false, InterfaceDestinationKind.Jail, false, false, false, Admin, DateOnly.FromDateTime(Now), Now);

        var refusal = Assert.Throws<DomainException>(() => connection.Activate(activation with { SendingNeeds = ["its signing secret must be stored"] }));

        Assert.Equal(("interface.sending.not-ready", InterfaceConnectionStatus.Test), (refusal.Code, connection.Status));
        Assert.Contains("its signing secret must be stored", refusal.Message);
        connection.Activate(activation);
        Assert.Equal(InterfaceConnectionStatus.Live, connection.Status);
    }

    /// <summary>As with a key: who stored the secret may still be the one to turn the connection on.</summary>
    [Fact]
    public void Storing_one_is_no_edit_for_the_second_person_rule()
    {
        var other = Guid.NewGuid();
        var connection = Connection();
        connection.StoreSigningSecret(null, Encrypted, 90, other, Now);

        connection.Activate(new InterfaceActivation(false, InterfaceDestinationKind.Jail, false, false, true, other, DateOnly.FromDateTime(Now), Now));

        Assert.Equal(InterfaceConnectionStatus.Live, connection.Status);
    }
}
