using Karvon.Claude;

namespace Karvon;

/// <summary>
/// A text of Karvon's own, shown to the user, in Karvon's language (<see cref="ClaudeLanguage"/>): <c>L.T("Build")</c>, or with
/// values in it, <c>L.F("Deleted {0} rows", count)</c>. Only what a person reads goes through it: never what is sent to an
/// agent, a program or a file, or compared.
/// </summary>
public static class L
{
    public static string T(string text) => ClaudeLanguage.Instance.Translate(text);

    public static string F(string format, params object?[] args) => ClaudeLanguage.Instance.Format(format, args);
}
