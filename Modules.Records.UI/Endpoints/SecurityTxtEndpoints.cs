using System.Globalization;
using System.Reflection;
using Microsoft.Extensions.Options;

namespace Modules.Records.UI.Endpoints;

/// <summary>
/// <c>GET /.well-known/security.txt</c> (RFC 9116; roadmap 1.6, D27; CJIS RA-5(11)): where anyone can report a vulnerability, without
/// signing in. It holds what the host configures (<see cref="SecurityTxtOptions"/>) and a date, and nothing about the system. An
/// installation that configures no contact, as the demo does not, has no such file: 404.
/// </summary>
/// <remarks>
/// A value that is not an address is left out and logged as an error at the start, naming the setting. It does not stop the start: the
/// host's settings stay as they are when a deploy is rolled back, so the earlier image would not come up either, and a records system
/// must not be down for this.
/// </remarks>
public static class SecurityTxtEndpoints
{
    public const string Path = "/.well-known/security.txt";
    internal const string BuildDateKey = "BuildDateUtc";

    public static IServiceCollection AddSecurityTxt(this IServiceCollection services)
    {
        services.AddOptions<SecurityTxtOptions>().BindConfiguration(SecurityTxtOptions.SectionName);
        return services;
    }

    public static IEndpointConventionBuilder MapSecurityTxt(this IEndpointRouteBuilder endpoints)
    {
        var configured = endpoints.ServiceProvider.GetRequiredService<IOptions<SecurityTxtOptions>>().Value;
        var log = endpoints.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(SecurityTxtEndpoints));
        // The setting is named and its value is not: a log is read by more people than the host's settings are.
        if (!string.IsNullOrWhiteSpace(configured.Contact) && SecurityTxtOptions.ContactUri(configured.Contact) is null)
            log.LogError("The setting Security:Contact is neither an e-mail address nor an https address, so {Path} is not published.", Path);
        if (!string.IsNullOrWhiteSpace(configured.PolicyUrl) && SecurityTxtOptions.HttpsUri(configured.PolicyUrl) is null)
            log.LogError("The setting Security:PolicyUrl is not an https address, so {Path} names no policy.", Path);

        return endpoints.MapMethods(Path, [HttpMethods.Get, HttpMethods.Head], (IOptions<SecurityTxtOptions> options) =>
                Text(options.Value, BuildDate) is { } text
                    ? Results.Text(text, "text/plain", System.Text.Encoding.UTF8)
                    : Results.NotFound())
            .AllowAnonymous()
            .ExcludeFromDescription();
    }

    /// <summary>
    /// The file, or null without a contact. It expires a year after the build, the longest RFC 9116 recommends: an installation
    /// nobody has updated for a year no longer vouches for the address.
    /// </summary>
    internal static string? Text(SecurityTxtOptions options, DateOnly builtOn)
    {
        if (SecurityTxtOptions.ContactUri(options.Contact) is not { } contact)
            return null;
        var text = $"Contact: {contact}\nExpires: {builtOn.AddYears(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}T00:00:00Z\n";
        return SecurityTxtOptions.HttpsUri(options.PolicyUrl) is { } policy ? $"{text}Policy: {policy}\n" : text;
    }

    /// <summary>The day this assembly was built (UTC), which the project file writes into it.</summary>
    internal static DateOnly BuildDate { get; } = DateOnly.ParseExact(
        typeof(SecurityTxtEndpoints).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == BuildDateKey).Value!,
        "yyyy-MM-dd", CultureInfo.InvariantCulture);
}

/// <summary>
/// App configuration for <c>/.well-known/security.txt</c> (section <c>Security</c>: <c>Security__Contact</c>,
/// <c>Security__PolicyUrl</c>). Host configuration, not agency configuration: whoever runs the installation answers the reports.
/// </summary>
public sealed class SecurityTxtOptions
{
    public const string SectionName = "Security";

    /// <summary>The mailbox or https page that takes reports. Unset: nothing is published.</summary>
    public string? Contact { get; set; }

    /// <summary>The https address of the reporting policy, such as this repository's SECURITY.md. Optional.</summary>
    public string? PolicyUrl { get; set; }

    /// <summary>The contact as RFC 9116 wants it, a URI (a plain e-mail address becomes a mailto one); null when it is unset or neither.</summary>
    internal static string? ContactUri(string? value)
    {
        const string mailto = "mailto:";
        var contact = value?.Trim();
        if (string.IsNullOrEmpty(contact)) return null;
        if (HttpsUri(contact) is { } page) return page;
        var address = contact.StartsWith(mailto, StringComparison.OrdinalIgnoreCase) ? contact[mailto.Length..] : contact;
        // One field on one line: an address with a space, a line break or a scheme of its own is a mistyped setting.
        var at = address.IndexOf('@');
        return at > 0 && at == address.LastIndexOf('@') && at < address.Length - 1
               && address.All(c => c is > ' ' and < (char)127 && !"<>()[],;:\\\"/?".Contains(c))
            ? mailto + address
            : null;
    }

    internal static string? HttpsUri(string? value) =>
        // A line break or a space inside is a mistyped setting too, which Uri would drop or escape without a word.
        value?.Trim() is { } address && !address.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)) && Uri.TryCreate(address, UriKind.Absolute, out var uri)
                                     && uri.Scheme == Uri.UriSchemeHttps && !string.IsNullOrEmpty(uri.Host) && string.IsNullOrEmpty(uri.UserInfo)
            ? uri.AbsoluteUri
            : null;
}
