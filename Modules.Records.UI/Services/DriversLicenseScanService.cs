using MediatR;
using Modules.Records.Application.Names.Commands.AcquireNameLock;
using Modules.Records.Application.Names.DriversLicenseScan;
using Modules.Records.Application.Names.Queries.GetNameByRecordNumber;

namespace Modules.Records.UI.Services;

/// <summary>Driver licence scan to prefill (roadmap 2.1). The raw scan is passed through, never kept.</summary>
public interface IDriversLicenseScanService
{
    /// <summary>Reads a scan and maps it to the agency's picklists. Never stores or logs the scan.</summary>
    Task<DriversLicenseScanDto> ReadAsync(string? payload);

    /// <summary>
    /// Adds the card's address to a name that was just created from the scan, taking the name's
    /// lock first as any edit does. The lock stays with the user, who goes on to edit the name.
    /// </summary>
    Task<AddLicenseAddressResult> AddAddressToNewNameAsync(long nameRecordNumber, DriversLicenseScanAddress address, DateTime? asOf);
}

public sealed class DriversLicenseScanService : IDriversLicenseScanService
{
    private readonly ISender _sender;

    public DriversLicenseScanService(ISender sender) => _sender = sender;

    public Task<DriversLicenseScanDto> ReadAsync(string? payload) =>
        _sender.Send(new ReadDriversLicenseScanQuery(payload));

    public async Task<AddLicenseAddressResult> AddAddressToNewNameAsync(long nameRecordNumber, DriversLicenseScanAddress address, DateTime? asOf)
    {
        var name = await _sender.Send(new GetNameByRecordNumberQuery(nameRecordNumber))
            ?? throw new InvalidOperationException("The new name could not be found.");
        await _sender.Send(new AcquireNameLockCommand(name.Id));
        return await _sender.Send(new AddLicenseAddressToNameCommand(
            name.Id,
            // Cards print in capitals; the location index is in ordinary case.
            Helpers.NameCaseConverter.ToNameCase(address.Street1) ?? string.Empty,
            Helpers.NameCaseConverter.ToNameCase(address.Street2),
            Helpers.NameCaseConverter.ToNameCase(address.City) ?? string.Empty,
            address.StateId,
            address.PostalCode,
            address.CountryId,
            asOf));
    }
}
