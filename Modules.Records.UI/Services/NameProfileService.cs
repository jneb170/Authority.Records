using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Names.Commands.RecordNameDescriptors;
using Modules.Records.Application.Names.Commands.RemoveNameProfileItem;
using Modules.Records.Application.Names.Commands.SaveNameAdditionalDateOfBirth;
using Modules.Records.Application.Names.Commands.SaveNameAddress;
using Modules.Records.Application.Names.Commands.SaveNameAlias;
using Modules.Records.Application.Names.Commands.SaveNameEmail;
using Modules.Records.Application.Names.Commands.SaveNameEmployer;
using Modules.Records.Application.Names.Commands.SaveNameIdentifier;
using Modules.Records.Application.Names.Commands.SaveNameScarMarkTattoo;
using Modules.Records.Application.Names.Queries.GetNameProfile;

namespace Modules.Records.UI.Services;

public sealed class NameProfileService(ISender sender) : INameProfileService
{
    public Task<NameProfileDto?> GetAsync(Guid nameId) =>
        sender.Send(new GetNameProfileQuery(nameId));

    public Task<Guid> SaveAliasAsync(Guid nameId, Guid? itemId, Guid? aliasTypeId, string lastOrBusinessName, string? firstName, string? middleName) =>
        sender.Send(new SaveNameAliasCommand(nameId, itemId, aliasTypeId, lastOrBusinessName, firstName, middleName));

    public Task<Guid> SaveAdditionalDateOfBirthAsync(Guid nameId, Guid? itemId, DateTime dateOfBirth) =>
        sender.Send(new SaveNameAdditionalDateOfBirthCommand(nameId, itemId, dateOfBirth));

    public Task<Guid> SaveIdentifierAsync(
        Guid nameId, Guid? itemId, Guid identifierTypeId, string value, string? issuingAuthority,
        IReadOnlyList<Guid>? reviewedMatchNameIds = null, string? notDuplicateReason = null) =>
        sender.Send(new SaveNameIdentifierCommand(nameId, itemId, identifierTypeId, value, issuingAuthority,
            ReviewedMatchNameIds: reviewedMatchNameIds, NotDuplicateReason: notDuplicateReason));

    public Task<Guid> SaveScarMarkTattooAsync(Guid nameId, Guid? itemId, Guid? typeId, Guid? bodyLocationId, string description) =>
        sender.Send(new SaveNameScarMarkTattooCommand(nameId, itemId, typeId, bodyLocationId, description));

    public Task<Guid> SaveAddressAsync(Guid nameId, Guid? itemId, Guid locationId, Guid? addressTypeId, DateTime? fromDate, DateTime? toDate) =>
        sender.Send(new SaveNameAddressCommand(nameId, itemId, locationId, addressTypeId, fromDate, toDate));

    public Task<Guid> SaveEmailAsync(Guid nameId, Guid? itemId, string address) =>
        sender.Send(new SaveNameEmailCommand(nameId, itemId, address));

    public Task<Guid> SaveEmployerAsync(Guid nameId, Guid? itemId, string employerName, Guid? employerNameId, string? occupation, DateTime? fromDate, DateTime? toDate) =>
        sender.Send(new SaveNameEmployerCommand(nameId, itemId, employerName, employerNameId, occupation, fromDate, toDate));

    public Task RemoveAsync(Guid nameId, string kind, Guid itemId) =>
        sender.Send(new RemoveNameProfileItemCommand(nameId, kind, itemId));

    public Task<Guid?> RecordDescriptorsAsync(Guid nameId, DateTime effectiveDate, int? heightInches, int? weightLbs,
        Guid? hairColorId, Guid? eyeColorId, Guid? skinToneId) =>
        sender.Send(new RecordNameDescriptorsCommand(nameId, effectiveDate, heightInches, weightLbs, hairColorId, eyeColorId, skinToneId));
}
