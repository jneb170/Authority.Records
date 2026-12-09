using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Modules.Records.Domain.Abstractions;

namespace Shared.Infrastructure.Identity;

public sealed class HttpTenantProvider : ITenantProvider
{
    private readonly IHttpContextAccessor _httpContextAccessor;
    private Guid? _backgroundTenantId;

    public HttpTenantProvider(IHttpContextAccessor httpContextAccessor)
    {
        _httpContextAccessor = httpContextAccessor;
    }

    private Guid GetRequiredGuidClaim(string claimType)
    {
        var value = _httpContextAccessor.HttpContext?.User?.FindFirst(claimType)?.Value;
        if (value == null)
            throw new InvalidOperationException($"Missing required claim: {claimType}");

        return Guid.Parse(value);
    }

    private Guid? GetOptionalGuidClaim(string claimType)
    {
        var value = _httpContextAccessor.HttpContext?.User?.FindFirst(claimType)?.Value;
        return value != null ? Guid.Parse(value) : null;
    }

    public Guid GetJurisdictionId()
    {
        if (_backgroundTenantId.HasValue)
            return _backgroundTenantId.Value;
        else
            return GetRequiredGuidClaim("jurisdiction");
    }

    public void SetJurisdictionId(Guid jurisdictionId)
    {
        _backgroundTenantId = jurisdictionId;
    }

    /// <summary>
    /// The agency the request works in (classic B0, D4): the answer <c>SessionStateMiddleware</c> put on it, never a claim
    /// or anything the client sent. Throws for a request with none: anonymous, a Super user's, or background work.
    /// </summary>
    public Guid GetAgencyId() =>
        _httpContextAccessor.HttpContext?.Features.Get<ActiveAgencyFeature>()?.AgencyId
        ?? throw new InvalidOperationException("The request has no active agency: it is anonymous, a Super user's, or background work.");

    public Guid GetUserId() => GetRequiredGuidClaim(ClaimTypes.NameIdentifier);
}
