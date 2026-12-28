using System.Globalization;
using Modules.Records.Application.Configurations.Queries.GetMaintenanceNotice;
using Modules.Records.Application.InstallationNotices;
using Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Setup;

/// <summary>
/// <c>check-notice --time &lt;UTC time&gt; --lead-hours &lt;hours&gt;</c> (roadmap 1.6, D32): the application started to answer one
/// question and exit. Were the users of every agency told of maintenance at that time, at least that long before it? The release
/// workflow runs it from the image that is serving, before it deploys the next one, and stops on any exit code but
/// <see cref="Covered"/>. It reads the notice, and the account that set it, from the accounts database and writes nothing, and nothing
/// else of the application starts.
/// </summary>
/// <remarks>
/// It answers for the time it is given and says nothing of the clock: a caller that asks about last week's notice is told that last
/// week was covered. That the release runs at the time asked about is the workflow's to see to.
/// </remarks>
public static class CheckNoticeCommand
{
    public const string Name = "check-notice";

    /// <summary>A notice for that time was set early enough.</summary>
    public const int Covered = 0;

    /// <summary>The notice could not be read: no answer, which a gate treats as a no.</summary>
    public const int NotChecked = 1;

    /// <summary>The arguments are not the ones above.</summary>
    public const int WrongArguments = 2;

    /// <summary>No notice is set.</summary>
    public const int NoNotice = 3;

    /// <summary>The notice is for another time.</summary>
    public const int OtherTime = 4;

    /// <summary>The notice is for that time, but was set too late.</summary>
    public const int SetTooLate = 5;

    private const int MostLeadHours = 24 * 365;

    private const string Usage =
        $"Usage: {Name} --time <the time the window begins, in UTC, such as 2027-01-10T04:00:00Z> --lead-hours <whole hours, such as 24>";

    public static bool IsAskedFor(string[] args) => args.Length > 0 && args[0] == Name;

    public static async Task<int> RunAsync(string[] args, IConfiguration configuration, TextWriter output, TextWriter errors)
    {
        if (!TryRead(args, out var atUtc, out var lead))
        {
            await errors.WriteLineAsync(Usage);
            return WrongArguments;
        }

        InstallationNoticeDto? notice;
        try
        {
            notice = await InstallationNoticeReader.ReadAsync(configuration);
        }
        catch (Exception ex)
        {
            await errors.WriteLineAsync($"The installation's notice could not be read, so nothing was checked. {Why(ex)}");
            return NotChecked;
        }

        var asked = Shown(atUtc);
        switch (InstallationNoticeCheck.Evaluate(notice, atUtc, lead))
        {
            case InstallationNoticeCheckOutcome.Covered:
                await output.WriteLineAsync($"Covered: the installation's notice is for {asked} and was set at {Shown(notice!.SetAtUtc)}, at least {lead.TotalHours:0} hours before.");
                return Covered;
            case InstallationNoticeCheckOutcome.NoNotice:
                await output.WriteLineAsync($"Not covered: no installation notice is set, and {asked} needs one.");
                return NoNotice;
            case InstallationNoticeCheckOutcome.OtherTime:
                await output.WriteLineAsync($"Not covered: the installation's notice is for {Shown(notice!.AtUtc)}, not {asked}.");
                return OtherTime;
            default:
                await output.WriteLineAsync($"Not covered: the installation's notice for {asked} was set at {Shown(notice!.SetAtUtc)}, less than {lead.TotalHours:0} hours before.");
                return SetTooLate;
        }
    }

    // The cause underneath (a host name that does not resolve, a password refused), not the wrapper around it that says only "a transient
    // failure". A connection string that does not parse is named and not quoted: its parser repeats a piece of it, which can be a piece of
    // the password, and a release's log is read by more people than the host's settings are.
    private static string Why(Exception ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
            if (e is ArgumentException or FormatException)
                return "The accounts database's connection string cannot be used.";
        var cause = ex.GetBaseException();
        return $"{cause.GetType().Name}: {cause.Message}";
    }

    // Each option once and nothing else: a gate must not pass on an argument that was mistyped and ignored.
    private static bool TryRead(string[] args, out DateTime atUtc, out TimeSpan lead)
    {
        atUtc = default;
        lead = default;
        if (args.Length != 5) return false;
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 1; i < args.Length; i += 2)
            options[args[i]] = args[i + 1];
        if (!options.TryGetValue("--time", out var time) || !MaintenanceNotice.TryParseAt(time, out atUtc)) return false;
        if (!options.TryGetValue("--lead-hours", out var hours)
            || !int.TryParse(hours, NumberStyles.None, CultureInfo.InvariantCulture, out var count) || count > MostLeadHours) return false;
        lead = TimeSpan.FromHours(count);
        return true;
    }

    private static string Shown(DateTime utc) => MaintenanceNotice.Canonical(utc);
}
