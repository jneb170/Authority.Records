using FluentValidation;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Attachments;

/// <summary>
/// The rules of what an uploader types about a file (roadmap 1.8, D4, D5 and D7), shared by the upload's validator and the
/// details' validator: a title of one line, a description, a taken-at not in the future, and a type from the agency's
/// <c>AttachmentType</c> list. The validators write nothing and send nothing (A11): while an agency has no
/// <c>AttachmentType</c> item at all, one of the list's defaults is accepted, since the upload dialog's list seeds them on
/// first read.
/// </summary>
internal static class AttachmentDetailRules
{
    /// <summary>A clock a little ahead of the server's is not "the future": a camera's or a phone's time is not exact.</summary>
    private static readonly TimeSpan ClockTolerance = TimeSpan.FromMinutes(5);

    /// <summary>Nothing taken before this is a record's photo or paper; an earlier date is a typing error.</summary>
    private static readonly DateTime Earliest = new(1900, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public static void AddTextRules<T>(
        AbstractValidator<T> validator,
        System.Linq.Expressions.Expression<Func<T, string>> title,
        System.Linq.Expressions.Expression<Func<T, string?>> description,
        System.Linq.Expressions.Expression<Func<T, DateTime?>> takenAtUtc)
    {
        validator.RuleFor(title)
            .Cascade(CascadeMode.Stop)
            .Must(t => !string.IsNullOrWhiteSpace(t)).WithMessage("Give the attachment a title.")
            .Must(t => t.Trim().Length <= Attachment.TitleMaxLength)
            .WithMessage($"The title cannot be longer than {Attachment.TitleMaxLength} characters.")
            .Must(t => !Attachment.HasControlCharacter(t.Trim(), multiLine: false))
            .WithMessage("The title cannot hold tabs, line breaks, control characters or text-direction marks.");

        validator.RuleFor(description)
            .Cascade(CascadeMode.Stop)
            .Must(d => d is null || d.Trim().Length <= Attachment.DescriptionMaxLength)
            .WithMessage($"The description cannot be longer than {Attachment.DescriptionMaxLength} characters.")
            .Must(d => d is null || !Attachment.HasControlCharacter(d.Trim(), multiLine: true))
            .WithMessage("The description cannot hold control characters or text-direction marks.");

        validator.RuleFor(takenAtUtc)
            .Must(t => t is null || AsUtc(t.Value) <= DateTime.UtcNow + ClockTolerance)
            .WithMessage("When the photo was taken or the paper signed cannot be in the future.")
            .Must(t => t is null || AsUtc(t.Value) >= Earliest)
            .WithMessage("Check when the photo was taken or the paper signed.");
    }

    /// <summary>A time a client sent without saying its kind is read as UTC, as every time named "...Utc" is.</summary>
    public static DateTime AsUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
    };

    public static DateTime? AsUtc(DateTime? value) => value is { } v ? AsUtc(v) : null;

    /// <summary>
    /// The type: required where the agency says so (<c>AttachmentTypeRequired</c>), and when given an active item of the
    /// agency's <c>AttachmentType</c> list, or one of its defaults while the agency has none (A11).
    /// </summary>
    public static async Task CheckTypeAsync<T>(
        IApplicationDbContext db, Guid agencyId, AttachmentSettings settings, string? typeCode, string property,
        ValidationContext<T> context, CancellationToken cancellationToken)
    {
        var code = string.IsNullOrWhiteSpace(typeCode) ? null : typeCode.Trim();
        if (code is null)
        {
            if (settings.TypeRequired)
                context.AddFailure(new ValidationFailure(property, "Choose a type for the attachment."));
            return;
        }

        var items = db.PicklistItems.AsNoTracking()
            .Where(p => p.AgencyId == agencyId && p.PicklistType == PicklistTypes.AttachmentType);
        var known = await items.AnyAsync(p => p.Value == code && p.IsActive, cancellationToken)
                    || (!await items.AnyAsync(cancellationToken)
                        && PicklistDefaults.For(PicklistTypes.AttachmentType).Any(d => d.Value == code));
        if (!known)
            context.AddFailure(new ValidationFailure(property, "Choose a type from the list."));
    }
}
