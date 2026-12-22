using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Interfaces;

namespace Shared.Infrastructure.CourtOrderRegister;

/// <summary>
/// The free text of a record that is kept under the field key, a call's remarks (roadmap 1.20 PR 5a): opened for a person to read,
/// kept under the key again without what they marked, and told from another text by a digest that nobody without the key can check a guess against.
/// </summary>
internal sealed class CourtOrderProtectedTexts(IServiceScopeFactory scopes)
{
    private static bool Holds(string table) => table == "CallRemarks";

    /// <summary>The text of a column as a person reads it; null for an empty one, and for one that cannot be opened (<paramref name="closed"/> is called).</summary>
    public async Task<string?> ReadAsync(string table, Guid row, object? stored, Action closed, CancellationToken cancellationToken)
    {
        if (stored is null or string)
            return stored as string;
        if (stored is byte[] bytes && Holds(table))
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                return Encoding.UTF8.GetString(await Protector(scope).RevealAsync(bytes, CallRemarks.ProtectionContext(row), cancellationToken));
            }
            catch (FieldProtectionException)
            {
                // Said by the caller, who knows the line.
            }
        closed();
        return null;
    }

    /// <summary>The text as its column keeps it.</summary>
    public async Task<object> StoredAsync(string table, Guid row, string text, CancellationToken cancellationToken)
    {
        if (!Holds(table))
            return text;
        await using var scope = scopes.CreateAsyncScope();
        return await Protector(scope).ProtectAsync(Encoding.UTF8.GetBytes(text), CallRemarks.ProtectionContext(row), cancellationToken);
    }

    /// <summary>By which the text is known again: SHA-256, and of one kept under the key a keyed digest, since a short text can be guessed.</summary>
    public async Task<string> DigestAsync(string table, Guid row, string text, CancellationToken cancellationToken)
    {
        if (!Holds(table))
            return CourtOrderTexts.Digest(text);
        await using var scope = scopes.CreateAsyncScope();
        return await Protector(scope).DigestAsync(Encoding.UTF8.GetBytes(text), $"CourtOrderTexts:{CallRemarks.ProtectionContext(row)}", cancellationToken);
    }

    private static IFieldProtector Protector(AsyncServiceScope scope) => scope.ServiceProvider.GetRequiredService<IFieldProtector>();
}
