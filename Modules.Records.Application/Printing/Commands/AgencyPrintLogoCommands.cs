using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Printing.Commands;

/// <summary>
/// Sets the image printed at the top of the caller's agency's reports (1.7). The file goes to the mugshot storage
/// under a key the server chooses; nothing a client sends names where it is stored. PNG or JPEG only, recognised
/// by the file's first bytes, at most <see cref="AgencyPrintLogo.MaxBytes"/>. Exempt from the demo account's
/// text-calibrated write-size cap, as a mugshot upload is: the validator enforces the image's own limit.
/// </summary>
[RequiresPermission(Permissions.AdminConfig)]
[Audited(AuditKind.Admin)]
public sealed record SetAgencyPrintLogoCommand(byte[] Content) : IRequest, IExemptFromDemoWriteSizeLimit;

/// <summary>Removes the caller's agency's print logo, if it has one.</summary>
[RequiresPermission(Permissions.AdminConfig)]
[Audited(AuditKind.Admin)]
public sealed record RemoveAgencyPrintLogoCommand : IRequest;

/// <summary>The caller's agency's print logo, or null when it has none (or its file is missing).</summary>
[RequiresPermission(Permissions.ConfigRead)]
[Audited(AuditKind.Reference)]
public sealed record GetAgencyPrintLogoQuery : IRequest<AgencyPrintLogoImage?>;

public sealed record AgencyPrintLogoImage(byte[] Content, string ContentType);

/// <summary>Recognises the image types a print logo may be, from the file's first bytes rather than its name.</summary>
public static class PrintLogoImage
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF];

    /// <summary>"image/png", "image/jpeg", or null for anything else.</summary>
    public static string? ContentTypeOf(byte[]? content)
    {
        if (content is null) return null;
        if (content.AsSpan().StartsWith(Png)) return "image/png";
        if (content.AsSpan().StartsWith(Jpeg)) return "image/jpeg";
        return null;
    }
}

public sealed class SetAgencyPrintLogoValidator : AbstractValidator<SetAgencyPrintLogoCommand>
{
    public SetAgencyPrintLogoValidator()
    {
        RuleFor(x => x.Content)
            .NotEmpty().WithMessage("Choose an image file.")
            .Must(c => c is null || c.Length <= AgencyPrintLogo.MaxBytes)
            .WithMessage($"The logo can be at most {AgencyPrintLogo.MaxBytes / 1024} KB.")
            .Must(c => c is null || c.Length == 0 || PrintLogoImage.ContentTypeOf(c) is not null)
            .WithMessage("The logo must be a PNG or JPEG image.");
    }
}

public sealed class SetAgencyPrintLogoHandler(
    IApplicationDbContext db, ITenantProvider tenant, IMugshotStorageService storage)
    : IRequestHandler<SetAgencyPrintLogoCommand>
{
    public async Task Handle(SetAgencyPrintLogoCommand request, CancellationToken cancellationToken)
    {
        var agencyId = AgencyOf(tenant);
        var contentType = PrintLogoImage.ContentTypeOf(request.Content)
            ?? throw new InvalidOperationException("The logo must be a PNG or JPEG image.");

        var logo = await db.AgencyPrintLogos.FirstOrDefaultAsync(l => l.AgencyId == agencyId, cancellationToken);
        if (logo is null)
        {
            logo = AgencyPrintLogo.For(tenant.GetJurisdictionId(), agencyId);
            db.AgencyPrintLogos.Add(logo);
        }

        // A new file id each time, so a replaced logo is never served from a stale copy.
        var extension = contentType == "image/png" ? ".png" : ".jpg";
        var saved = await storage.SaveAsync(tenant.GetJurisdictionId(), Guid.NewGuid(), request.Content,
            "print-logo" + extension, contentType, cancellationToken);

        string? previous;
        try
        {
            previous = logo.Replace(saved.StoragePath, contentType, request.Content.LongLength, tenant.GetUserId());
            await db.SaveChangesAsync(cancellationToken);
        }
        catch
        {
            // Not the request's token: a cancelled request must still remove the file it stored.
            await storage.DeleteAsync(saved.StoragePath, CancellationToken.None);
            throw;
        }

        // The change is committed: the old file goes whether or not the caller has since given up.
        if (previous is not null)
            await DeleteAfterCommitAsync(storage, previous);
    }

    /// <summary>
    /// Deletes an image whose row no longer points at it. The change is committed and audited by now, so a storage
    /// error must not turn it into a failure; the file is left behind (it is no longer reachable from any row).
    /// </summary>
    internal static async Task DeleteAfterCommitAsync(IMugshotStorageService storage, string key)
    {
        try
        {
            await storage.DeleteAsync(key, CancellationToken.None);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Unreachable orphan; nothing for the caller to do.
        }
    }

    internal static Guid AgencyOf(ITenantProvider tenant)
    {
        var agencyId = tenant.GetAgencyId();
        return agencyId == Guid.Empty
            ? throw new UnauthorizedAccessException("A print logo belongs to an agency.")
            : agencyId;
    }
}

public sealed class RemoveAgencyPrintLogoHandler(
    IApplicationDbContext db, ITenantProvider tenant, IMugshotStorageService storage)
    : IRequestHandler<RemoveAgencyPrintLogoCommand>
{
    public async Task Handle(RemoveAgencyPrintLogoCommand request, CancellationToken cancellationToken)
    {
        var agencyId = SetAgencyPrintLogoHandler.AgencyOf(tenant);
        var logo = await db.AgencyPrintLogos.FirstOrDefaultAsync(l => l.AgencyId == agencyId, cancellationToken);
        var previous = logo?.Remove(tenant.GetUserId());
        if (previous is null)
            return;

        await db.SaveChangesAsync(cancellationToken);
        await SetAgencyPrintLogoHandler.DeleteAfterCommitAsync(storage, previous);
    }
}

public sealed class GetAgencyPrintLogoHandler(
    IApplicationDbContext db, ITenantProvider tenant, IMugshotStorageService storage)
    : IRequestHandler<GetAgencyPrintLogoQuery, AgencyPrintLogoImage?>
{
    public async Task<AgencyPrintLogoImage?> Handle(GetAgencyPrintLogoQuery request, CancellationToken cancellationToken)
        => await ReadAsync(db, storage, tenant.GetAgencyId(), cancellationToken);

    /// <summary>Reads an agency's logo for a print; null when it has none or the file is gone.</summary>
    internal static async Task<AgencyPrintLogoImage?> ReadAsync(
        IApplicationDbContext db, IMugshotStorageService storage, Guid agencyId, CancellationToken cancellationToken)
    {
        if (agencyId == Guid.Empty)
            return null;

        var logo = await db.AgencyPrintLogos.AsNoTracking()
            .Where(l => l.AgencyId == agencyId && l.StorageKey != null)
            .Select(l => new { l.StorageKey, l.ContentType })
            .FirstOrDefaultAsync(cancellationToken);
        if (logo?.StorageKey is null || logo.ContentType is null)
            return null;

        await using var stream = await storage.OpenReadAsync(logo.StorageKey, cancellationToken);
        if (stream is null)
            return null;

        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, cancellationToken);
        return new AgencyPrintLogoImage(buffer.ToArray(), logo.ContentType);
    }
}
