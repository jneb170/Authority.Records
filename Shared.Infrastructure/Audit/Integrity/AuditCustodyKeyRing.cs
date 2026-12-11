using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Shared.Infrastructure.Audit.Integrity;

/// <summary>
/// The custody key (roadmap 1.11, D21): the key every evidence custody event's digest is made with, the HMAC-SHA256 of the
/// event's canonical form (<see cref="CustodyDigest"/>), free text included, which the event's change row carries. A key of its
/// own, never the integrity key, so a digest in a row an audit reader can see reveals nothing of the event and cannot be made
/// by anyone who holds another key. Always generated and protected by Data Protection under its own purpose, as the user-name
/// key is: no host setting overrides it.
/// </summary>
/// <remarks>
/// Keys are kept for ever (a retired key is never deleted), so an event digested years ago is still checked with the key it
/// names. A key that cannot be read (the Data Protection keys lost) is replaced at the next start; the events digested with it
/// then print "could not be checked", never "verified" and never "failed", and startup says so in the trail, the log and an
/// alert (<see cref="AuditKeyTrail"/>).
/// </remarks>
public sealed class AuditCustodyKeyRing(
    IServiceScopeFactory scopes,
    IDataProtectionProvider dataProtection,
    IConfiguration configuration,
    TimeProvider time,
    ILogger<AuditCustodyKeyRing> logger)
    : AuditKeyRingBase(scopes, dataProtection, configuration, time, logger)
{
    protected override string Purpose => AuditKeyPurposes.Custody;
    protected override string? ConfiguredSetting => null;
    protected override string LostKeyConsequence =>
        "custody events digested with the old one can no longer be checked: their chain-of-custody print says \"could not be checked\".";
}
