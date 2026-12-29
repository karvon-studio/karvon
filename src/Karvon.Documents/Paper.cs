using System.Globalization;

namespace Karvon.Documents;

/// <summary>The paper a new document is on: A4, or Letter where that is what printers hold.</summary>
static class Paper
{
    /// <summary>Where Letter is used, as Unicode's CLDR lists it.</summary>
    static readonly HashSet<string> LetterRegions = ["BZ", "CA", "CL", "CO", "CR", "GT", "MX", "NI", "PA", "PH", "PR", "SV", "US", "VE"];

    public static bool IsLetter { get; } = Letter(RegionInfo.CurrentRegion.TwoLetterISORegionName, TimeZoneInfo.Local.Id);

    /// <summary>
    /// The system's region alone does not tell: an English system says it is a US one in most of the world. Its time zone has
    /// to be of the Americas too (or the Philippines), when it is one whose name tells.
    /// </summary>
    internal static bool Letter(string region, string timeZone)
    {
        var zone = TimeZoneInfo.TryConvertWindowsIdToIanaId(timeZone, out var iana) ? iana : timeZone;
        return LetterRegions.Contains(region) && (!zone.Contains('/') || zone is "Pacific/Honolulu" or "Asia/Manila"
            || zone.StartsWith("America/", StringComparison.Ordinal) || zone.StartsWith("US/", StringComparison.Ordinal) || zone.StartsWith("Etc/", StringComparison.Ordinal));
    }
}
