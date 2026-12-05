using System;
using System.Text.RegularExpressions;

internal static class P5ReviewAssertions
{
    // Historical P5 readiness is one tick after import. Allow one additional
    // fixed step before the probe's first ready Update.
    internal const int ReadyTickTolerance = 2;
    private static readonly Regex RichText = new Regex(@"</?(?:b|i|size|color|material|quad)(?:=[^>]*)?\s*/?>",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static void RequireClock(long saved, long imported, long ready)
    {
        P4PairingAssertions.RequireTick(saved, imported, 0);
        RequireReady(saved, ready);
    }

    internal static void RequireReady(long saved, long ready)
    {
        if (ready < saved)
            throw new InvalidOperationException("World-ready tick precedes the saved tick.");
        P4PairingAssertions.RequireTick(saved, ready, ReadyTickTolerance);
    }

    internal static bool IsAnchorTooltip(string tooltip, string systemName, string anchorType, string internalName)
    {
        if (string.IsNullOrWhiteSpace(tooltip) || string.IsNullOrWhiteSpace(systemName) ||
            string.IsNullOrWhiteSpace(anchorType) || string.IsNullOrWhiteSpace(internalName)) return false;
        string plain = RichText.Replace(tooltip, "");
        return plain.IndexOf(systemName, StringComparison.Ordinal) >= 0 &&
            plain.IndexOf(anchorType, StringComparison.Ordinal) >= 0 &&
            plain.IndexOf(internalName, StringComparison.Ordinal) < 0;
    }
}
