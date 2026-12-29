using System.Text;
using System.Text.RegularExpressions;

namespace Karvon.Claude;

/// <summary>
/// A Bash command read as far as Karvon's shell rules need it: its simple commands in order (split at ; &amp;&amp; || | &amp;
/// ( ) and new lines, quotes kept together, redirections left out), each with its words.
/// </summary>
static class ShellCommand
{
    /// <summary>Options whose value is where output goes: a folder outside the workspace there is not the work's.</summary>
    static readonly HashSet<string> OutputOptions = ["-o", "--output", "--results-directory", "--diag", "--artifacts-path"];

    static readonly StringComparison PathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>
    /// Whether the simple commands of <paramref name="command"/> that <paramref name="matches"/> run in another folder than
    /// <paramref name="workspace"/>: the folder cd (or pushd) went to before them, or a path they are given to work on (a
    /// project, a solution, a folder; not where their output goes).
    /// </summary>
    public static bool RunsElsewhere(string command, string workspace, Func<string, bool> matches)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspace));
        // Null once a cd went somewhere this cannot tell ($VAR, cd -).
        string? folder = root;
        foreach (var (text, all) in Commands(WithoutWrittenText(command, programs: true)))
        {
            var words = all.SkipWhile(w => w is "do" or "then" or "else" or "sudo" || IsAssignment(w)).ToList();
            if (words.Count == 0)
                continue;
            if (words[0] is "cd" or "pushd")
            {
                folder = words.Count > 1 ? Resolve(folder, words[1]) : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                continue;
            }
            if (!matches(text))
                continue;
            if (folder is not null && !IsUnder(folder, root))
                return true;
            for (var i = 1; i < words.Count; i++)
            {
                var word = words[i];
                if (OutputOptions.Contains(word))
                {
                    i++;
                    continue;
                }
                if (word.StartsWith('-'))
                    word = word.IndexOf('=') is var eq and > 0 && !OutputOptions.Contains(word[..eq]) ? word[(eq + 1)..] : "";
                // A plain name is in the folder the command runs in; only a rooted path, ~ or .. can leave it.
                if ((Path.IsPathRooted(word) || word.StartsWith('~') || word.Contains("..", StringComparison.Ordinal))
                    && Resolve(folder, word) is { } path && !IsUnder(path, root))
                    return true;
            }
        }
        return false;
    }

    /// <summary>Whether <paramref name="command"/> is a loop that sleeps: it waits for something.</summary>
    public static bool Polls(string command)
    {
        var commands = Words(command).ToList();
        return commands.Any(c => c[0] is "for" or "while" or "until") && commands.Any(c => c[0] == "sleep");
    }

    /// <summary>The simple commands' words, without the assignments and the sudo before them.</summary>
    public static IEnumerable<List<string>> Words(string command) =>
        Commands(command).Select(c => c.Words.SkipWhile(w => w is "do" or "then" or "else" or "sudo" || IsAssignment(w)).ToList()).Where(w => w.Count > 0);

    /// <summary>A path a command was given (~ expanded), from the folder it runs in; null when the shell would expand it.</summary>
    public static string? PathOf(string word, string? folder) => Resolve(folder, word);

    /// <summary>
    /// A PowerShell command's simple commands, each with its words: split at ; | &amp; and new lines, and where a command
    /// starts inside another (after a ( that is not a method's, a { or an =), quotes kept together, ` its escape (a \ is
    /// a path's, not one), a method's ( ) and the commas between words, and a redirection's target left out.
    /// </summary>
    public static IEnumerable<List<string>> PowerShellWords(string command)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        var inWord = false;
        var skipNext = false;
        void EndWord()
        {
            if (inWord && !skipNext)
                words.Add(word.ToString());
            else if (inWord)
                skipNext = false;
            word.Clear();
            inWord = false;
        }
        for (var i = 0; i < command.Length; i++)
        {
            var c = command[i];
            if (c is '\'' or '"')
            {
                var close = command.IndexOf(c, i + 1);
                if (close < 0)
                    close = command.Length;
                word.Append(command, i + 1, close - i - 1);
                inWord = true;
                i = close;
                continue;
            }
            // A variable in braces (${key}, ${env:HOME}) is one word, its { } not a block's.
            if (c == '$' && i + 1 < command.Length && command[i + 1] == '{')
            {
                var end = command.IndexOf('}', i + 2);
                if (end < 0)
                    end = command.Length - 1;
                word.Append(command, i, end - i + 1);
                inWord = true;
                i = end;
                continue;
            }
            if (c == '`' && i + 1 < command.Length)
            {
                // Before a new line it carries the command on; before anything else that character is taken as it is.
                if (command[i + 1] is '\r' or '\n')
                    EndWord();
                else
                {
                    word.Append(command[i + 1]);
                    inWord = true;
                }
                i++;
                continue;
            }
            if (c == '>')
            {
                // A redirection (> file, 2> file, *>> file, 2>&1): its target is not a word of the command.
                if (inWord && word.ToString() is var stream && (stream == "*" || stream.All(char.IsDigit)))
                {
                    word.Clear();
                    inWord = false;
                }
                EndWord();
                while (i + 1 < command.Length && command[i + 1] == '>')
                    i++;
                if (i + 2 < command.Length && command[i + 1] == '&' && char.IsDigit(command[i + 2]))
                    i += 2;
                else
                    skipNext = true;
                continue;
            }
            // A method's arguments are its words ([IO.File]::ReadAllText(path)); any other ( starts a command of its own.
            var call = c == '(' && inWord && word.ToString().Contains("::", StringComparison.Ordinal);
            // An assignment's value is a command of its own ($key = Get-Content .env); an = in an argument (--color=never) is the argument's.
            if (c == '=' && !Assigns(words, inWord ? word.ToString() : null))
            {
                word.Append(c);
                inWord = true;
                continue;
            }
            if (c is ';' or '\n' or '|' or '&' or '{' or '=' || c == '(' && !call)
            {
                EndWord();
                skipNext = false;
                if (words.Count > 0)
                    yield return words;
                words = [];
                continue;
            }
            if (char.IsWhiteSpace(c) || c is '(' or ')' or '}' or ',')
            {
                EndWord();
                continue;
            }
            word.Append(c);
            inWord = true;
        }
        EndWord();
        if (words.Count > 0)
            yield return words;
    }

    /// <summary>
    /// A PowerShell command as the shell rules read a command: each simple command on a line of its own, its program's name
    /// without its folder and its .exe, PowerShell's own cmdlets for cd, sleep and loops by Bash's names, and its paths with
    /// / (a \ is not an escape in it).
    /// </summary>
    public static string AsBash(string powerShell) =>
        string.Join('\n', PowerShellWords(powerShell).Select(words =>
            string.Join(' ', words.Select((w, i) => Quote(i == 0 ? BashName(w) : w.Replace('\\', '/'))))));

    /// <summary>A PowerShell command's program as Bash would name it (dotnet.exe is dotnet; Set-Location is cd).</summary>
    static string BashName(string word)
    {
        var name = word.Replace('\\', '/');
        name = name[(name.LastIndexOf('/') + 1)..];
        if (Path.GetExtension(name).ToLowerInvariant() is ".exe" or ".cmd" or ".bat")
            name = name[..^4];
        return name.ToLowerInvariant() switch
        {
            "set-location" or "sl" or "chdir" => "cd",
            "push-location" => "pushd",
            "start-sleep" => "sleep",
            "foreach" or "foreach-object" or "%" => "for",
            "do" => "while",
            _ => name,
        };
    }

    /// <summary>A word as Bash reads it back as one: in single quotes when it has what Bash would split or expand.</summary>
    static string Quote(string word) =>
        word.Length > 0 && word.All(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' or '/' or ':' or '=' or '@' or '+' or ',' or '~')
            ? word
            : "'" + word.Replace("'", "'\\''") + "'";

    /// <summary>
    /// Whether an = after these words assigns: a variable before it ($key, ${key}, [string]$key, $env:NAME), alone or with
    /// an operator that assigns with it (+=, -=, *=, /=, %=, ??=).
    /// </summary>
    static bool Assigns(List<string> words, string? current)
    {
        var before = current is null ? words : [.. words, current];
        static bool Variable(string w) => PowerShellAssigned.IsMatch(w);
        return before.Count switch
        {
            1 => Variable(before[0]) || before[0].Length > 1 && before[0][^1] is '+' or '-' or '*' or '/' or '%' or '?' && Variable(before[0].TrimEnd('+', '-', '*', '/', '%', '?')),
            2 => Variable(before[0]) && before[1] is "+" or "-" or "*" or "/" or "%" or "??",
            _ => false,
        };
    }

    /// <summary>What an assignment assigns to: a variable, typed or not.</summary>
    static readonly Regex PowerShellAssigned = new(@"^(\[[\w.\[\]]+\])?\$(\{[^}]+\}|[\w:]+)$", RegexOptions.CultureInvariant);

    /// <summary>
    /// A path a PowerShell command was given, from the folder it runs in: ~, $HOME, $PWD and $env: variables put in, and a
    /// \ a separator on every system, as PowerShell reads it; null when only PowerShell can tell ($file).
    /// </summary>
    public static string? PowerShellPathOf(string word, string? folder)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        word = PowerShellVariable.Replace(word, m =>
        {
            var name = m.Groups["name"].Value;
            if (name.Equals("HOME", StringComparison.OrdinalIgnoreCase))
                return home;
            if (name.Equals("PWD", StringComparison.OrdinalIgnoreCase))
                return folder ?? m.Value;
            return Environment.GetEnvironmentVariable(name[4..]) is { Length: > 0 } value ? value : m.Value;
        });
        if (word == "~" || word.StartsWith("~/", StringComparison.Ordinal) || word.StartsWith("~\\", StringComparison.Ordinal))
            word = home + word[1..];
        if (Path.DirectorySeparatorChar != '\\')
            word = word.Replace('\\', '/');
        return Resolve(folder, word);
    }

    /// <summary>$HOME, $PWD, $env:NAME, and the same in braces (${env:NAME}).</summary>
    static readonly Regex PowerShellVariable = new(@"\$(?:\{(?<name>HOME|PWD|env:\w+)\}|(?<name>HOME|PWD|env:\w+)\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    static bool IsAssignment(string word) =>
        word.IndexOf('=') is var eq and > 0 && (char.IsLetter(word[0]) || word[0] == '_') && word[..eq].All(c => char.IsLetterOrDigit(c) || c == '_');

    /// <summary>A path a command was given, from <paramref name="folder"/>; null when the shell would expand it ($VAR).</summary>
    static string? Resolve(string? folder, string word)
    {
        if (word.Length == 0 || word.Contains('$') || word.Contains('`') || word == "-")
            return null;
        if (word == "~" || word.StartsWith("~/", StringComparison.Ordinal))
            word = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + word[1..];
        try
        {
            if (Path.IsPathRooted(word))
                return Path.TrimEndingDirectorySeparator(Path.GetFullPath(word));
            return folder is null ? null : Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(folder, word)));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    static bool IsUnder(string path, string root) =>
        path.Equals(root, PathComparison) || path.StartsWith(root + Path.DirectorySeparatorChar, PathComparison)
        || Path.DirectorySeparatorChar != '/' && path.StartsWith(root + '/', PathComparison);

    /// <summary>
    /// The command without the text its here-documents only write: a quoted one's (&lt;&lt;'EOF') given to cat or tee and not
    /// piped on, which goes into a file or is shown as it is, never run. An unquoted one's $(...) runs, and one given to a
    /// shell or an interpreter is code: those are kept, as are the lines that end them (a newline stands for what is left out,
    /// and its &lt;&lt; goes too: read again, the command would lose what is up to the next one that ends the same way).
    /// With <paramref name="programs"/>, a quoted one's given to an interpreter (python3 - &lt;&lt;'E') is left out as well: its
    /// lines are no commands of the shell.
    /// </summary>
    public static string WithoutWrittenText(string command, bool programs = false)
    {
        if (!command.Contains("<<", StringComparison.Ordinal))
            return command;
        var kept = new StringBuilder();
        var at = 0;
        while (at < command.Length)
        {
            var (lineStart, lineEnd) = (at, command.IndexOf('\n', at));
            if (lineEnd < 0)
                lineEnd = command.Length;
            var lineAt = kept.Length;
            kept.Append(command, at, lineEnd - at);
            at = lineEnd;
            List<Range> leftOut = [];
            foreach (var (delimiter, tabs, written, program, opened) in HereDocuments(command[lineStart..lineEnd]))
            {
                // Its text: the lines after this one, up to the one that is the delimiter.
                var end = -1;
                for (var line = at + 1; line <= command.Length;)
                {
                    var next = command.IndexOf('\n', line);
                    if (next < 0)
                        next = command.Length;
                    var text = command[line..next];
                    if ((tabs ? text.TrimStart('\t') : text) == delimiter)
                    {
                        end = next;
                        break;
                    }
                    if (next == command.Length)
                        break;
                    line = next + 1;
                }
                if (end < 0)
                {
                    // Not ended: the shell would read the rest as its text; it is all kept, as before.
                    kept.Append(command, at, command.Length - at);
                    return kept.ToString();
                }
                if (written || programs && program)
                {
                    leftOut.Add(opened);
                    kept.Append('\n');
                }
                else
                    kept.Append(command, at, end - at);
                at = end;
            }
            foreach (var opened in Enumerable.Reverse(leftOut))
                kept.Remove(lineAt + opened.Start.Value, opened.End.Value - opened.Start.Value).Insert(lineAt + opened.Start.Value, ' ');
            if (at < command.Length)
            {
                kept.Append('\n');
                at++;
            }
        }
        return kept.ToString();
    }

    /// <summary>The interpreters whose program a here-document may be: what is in it is theirs, not the shell's.</summary>
    static readonly Regex Interpreter = new(@"^(?:python[\d.]*|node|deno|bun|perl|ruby|php|lua|Rscript)$", RegexOptions.CultureInvariant);

    /// <summary>
    /// The here-documents a line opens, in order: each one's delimiter, whether its lines may start with tabs (&lt;&lt;-),
    /// whether it is only written, whether it is an interpreter's program, and where the line opens it.
    /// </summary>
    static List<(string Delimiter, bool Tabs, bool Written, bool Program, Range Opened)> HereDocuments(string line)
    {
        var found = new List<(string, bool, bool, bool, Range)>();
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c is '\'' or '"')
            {
                var close = line.IndexOf(c, i + 1);
                if (close < 0)
                    break;
                i = close;
                continue;
            }
            if (c == '\\')
            {
                i++;
                continue;
            }
            if (c != '<' || i + 1 >= line.Length || line[i + 1] != '<' || i + 2 < line.Length && line[i + 2] == '<' || i > 0 && line[i - 1] == '<')
                continue;
            var j = i + 2;
            var tabs = j < line.Length && line[j] == '-';
            if (tabs)
                j++;
            while (j < line.Length && line[j] is ' ' or '\t')
                j++;
            var delimiter = new StringBuilder();
            var quoted = false;
            while (j < line.Length && !char.IsWhiteSpace(line[j]) && line[j] is not (';' or '|' or '&' or '<' or '>' or '(' or ')'))
            {
                if (line[j] is '\'' or '"')
                {
                    var close = line.IndexOf(line[j], j + 1);
                    if (close < 0)
                        close = line.Length;
                    delimiter.Append(line, j + 1, close - j - 1);
                    quoted = true;
                    j = close + 1;
                    continue;
                }
                if (line[j] == '\\')
                {
                    quoted = true;
                    j++;
                    continue;
                }
                delimiter.Append(line[j++]);
            }
            if (delimiter.Length == 0)
                continue;
            // The simple command it is given to: its program, and whether what it writes is piped on.
            var start = line.LastIndexOfAny([';', '|', '&', '(', '\n'], i) + 1;
            var stop = line.IndexOfAny([';', '|', '&', ')'], j);
            var piped = stop >= 0 && line[stop] == '|' && !(stop + 1 < line.Length && line[stop + 1] == '|');
            var program = Words(line[start..i]).FirstOrDefault()?.FirstOrDefault();
            found.Add((delimiter.ToString(), tabs, quoted && !piped && program is "cat" or "tee",
                quoted && program is not null && Interpreter.IsMatch(Path.GetFileName(program)), i..Math.Min(j, line.Length)));
            i = j - 1;
        }
        return found;
    }

    /// <summary>The simple commands: each one's text as written (for the rules' patterns) and its words, unquoted.</summary>
    static IEnumerable<(string Text, List<string> Words)> Commands(string command)
    {
        command = WithoutWrittenText(command);
        var words = new List<string>();
        var word = new StringBuilder();
        var inWord = false;
        var start = 0;
        var skipNext = false;
        void EndWord()
        {
            if (inWord && !skipNext)
                words.Add(word.ToString());
            else if (inWord)
                skipNext = false;
            word.Clear();
            inWord = false;
        }
        for (var i = 0; i < command.Length; i++)
        {
            var c = command[i];
            if (c is '\'' or '"')
            {
                var close = command.IndexOf(c, i + 1);
                if (close < 0)
                    close = command.Length;
                word.Append(command, i + 1, close - i - 1);
                inWord = true;
                i = close;
                continue;
            }
            if (c == '\\' && i + 1 < command.Length)
            {
                word.Append(command[++i]);
                inWord = true;
                continue;
            }
            if (c is '>' or '<' || c == '&' && i + 1 < command.Length && command[i + 1] == '>')
            {
                // A redirection (2>&1, > file, &> file): its target is not a word of the command.
                if (inWord && word.ToString().All(char.IsDigit))
                {
                    word.Clear();
                    inWord = false;
                }
                EndWord();
                while (i + 1 < command.Length && command[i + 1] is '>' or '<' or '&')
                    i++;
                if (i + 1 < command.Length && char.IsDigit(command[i + 1]) && command[i] == '&')
                    i++;
                else
                    skipNext = true;
                continue;
            }
            if (c is ';' or '\n' or '|' or '&' or '(' or ')')
            {
                EndWord();
                skipNext = false;
                if (words.Count > 0)
                    yield return (command[start..i], words);
                words = [];
                start = i + 1;
                continue;
            }
            if (char.IsWhiteSpace(c))
            {
                EndWord();
                continue;
            }
            word.Append(c);
            inWord = true;
        }
        EndWord();
        if (words.Count > 0)
            yield return (command[start..], words);
    }
}
