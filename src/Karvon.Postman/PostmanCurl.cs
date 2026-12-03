using System.Text;

namespace Karvon.Postman;

/// <summary>
/// A cURL command read as a request, as Postman's import reads one (a browser's Copy as cURL, a command from the docs):
/// its method, URL, headers, body (raw, form, x-www-form-urlencoded, a file) and basic sign-in. Nothing in it is run.
/// </summary>
public static class PostmanCurl
{
    /// <summary>Whether a text is a cURL command (pasted in the URL).</summary>
    public static bool Is(string text) => text.TrimStart().StartsWith("curl ", StringComparison.Ordinal);

    /// <summary>The request a cURL command sends; null when it is not one, or has no URL.</summary>
    public static PostmanRequest? Parse(string command)
    {
        if (!Is(command) || Words(command) is not { Count: > 1 } words || words[0] != "curl")
            return null;
        string? method = null, url = null, user = null, file = null;
        var headers = new List<PostmanPair>();
        var data = new List<string>();
        var urlencoded = new List<PostmanPair>();
        var form = new List<PostmanPair>();
        var get = false;
        for (var i = 1; i < words.Count; i++)
        {
            var word = words[i];
            string Next() => i + 1 < words.Count ? words[++i] : "";
            if (word is "-X" or "--request")
                method = Next();
            // -XPOST, --request=POST, -HAccept: x
            else if (word.StartsWith("-X", StringComparison.Ordinal) && word.Length > 2)
                method = word[2..];
            else if (word.StartsWith("--request=", StringComparison.Ordinal))
                method = word["--request=".Length..];
            else if (word is "-H" or "--header")
                Header(headers, Next());
            else if (word.StartsWith("-H", StringComparison.Ordinal) && word.Length > 2 && !word.StartsWith("--", StringComparison.Ordinal))
                Header(headers, word[2..]);
            else if (word is "-d" or "--data" or "--data-raw" or "--data-ascii" or "--data-binary")
            {
                var value = Next();
                // @file: the file is the body (but --data-raw's @ is itself).
                if (word != "--data-raw" && value.StartsWith('@'))
                    file = value[1..];
                else
                    data.Add(value);
            }
            else if (word.StartsWith("--data-raw=", StringComparison.Ordinal) || word.StartsWith("--data=", StringComparison.Ordinal))
                data.Add(word[(word.IndexOf('=') + 1)..]);
            else if (word == "--data-urlencode")
                urlencoded.Add(Pair(Next()));
            else if (word == "--json")
            {
                data.Add(Next());
                if (!headers.Any(h => h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)))
                    headers.Add(new PostmanPair("Content-Type", "application/json"));
                if (!headers.Any(h => h.Key.Equals("Accept", StringComparison.OrdinalIgnoreCase)))
                    headers.Add(new PostmanPair("Accept", "application/json"));
            }
            else if (word is "-F" or "--form" or "--form-string")
            {
                var pair = Pair(Next());
                form.Add(word != "--form-string" && pair.Value.StartsWith('@')
                    ? pair with { Value = pair.Value[1..].Split(';')[0].Trim('"'), IsFile = true }
                    : pair with { Value = pair.Value.Length > 1 && pair.Value[0] == '"' && pair.Value[^1] == '"' ? pair.Value[1..^1] : pair.Value });
            }
            else if (word is "-u" or "--user")
                user = Next();
            else if (word is "-b" or "--cookie")
                headers.Add(new PostmanPair("Cookie", Next()));
            else if (word is "-A" or "--user-agent")
                headers.Add(new PostmanPair("User-Agent", Next()));
            else if (word is "-e" or "--referer")
                headers.Add(new PostmanPair("Referer", Next()));
            else if (word == "--url")
                url = Next();
            else if (word is "-G" or "--get")
                get = true;
            else if (word is "-I" or "--head")
                method = "HEAD";
            else if (word is "-o" or "--output" or "-w" or "--write-out" or "-m" or "--max-time" or "--connect-timeout" or "-x" or "--proxy" or "--cacert"
                     or "--cert" or "--key" or "-E" or "-T" or "--upload-file" or "-K" or "--config" or "-c" or "--cookie-jar" or "-r" or "--range"
                     or "--retry" or "-y" or "-Y" or "--limit-rate" or "--resolve" or "--interface" or "-U" or "--proxy-user")
                Next();
            else if (!word.StartsWith('-') && url is null)
                url = word;
            // The rest (--compressed, -L, -k, -s, -v, -i, --http2...) changes nothing of the request.
        }
        if (url is null)
            return null;
        if (!url.Contains("://", StringComparison.Ordinal))
            url = "http://" + url;
        var type = headers.FirstOrDefault(h => h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))?.Value ?? "";
        var body = new PostmanBody(PostmanBody.None);
        if (get && data.Count > 0)
        {
            url = PostmanRequest.WithQuery(url, [.. PostmanRequest.QueryOf(url), .. data.SelectMany(d => d.Split('&')).Where(p => p.Length > 0).Select(Pair)]);
            data.Clear();
        }
        if (form.Count > 0)
            body = new PostmanBody(PostmanBody.FormData) { Pairs = form };
        else if (urlencoded.Count > 0 || data.Count > 0 && (type.Length == 0 || type.Contains("x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase))
                 && data.SelectMany(d => d.Split('&')).All(p => p.Contains('=')))
        {
            var pairs = data.SelectMany(d => d.Split('&')).Where(p => p.Length > 0).Select(p => Decoded(Pair(p))).Concat(urlencoded).ToList();
            body = new PostmanBody(PostmanBody.UrlEncoded) { Pairs = pairs };
            headers.RemoveAll(h => h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase) && h.Value.Contains("x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase));
        }
        else if (data.Count > 0)
        {
            var language = type.Contains("json", StringComparison.OrdinalIgnoreCase) ? "json" : type.Contains("xml", StringComparison.OrdinalIgnoreCase) ? "xml"
                : type.Contains("html", StringComparison.OrdinalIgnoreCase) ? "html" : type.Contains("javascript", StringComparison.OrdinalIgnoreCase) ? "javascript"
                : data[0].TrimStart().StartsWith('{') || data[0].TrimStart().StartsWith('[') ? "json" : "text";
            body = new PostmanBody(PostmanBody.RawMode) { Raw = string.Join('&', data), Language = language };
            // Postman sends a raw JSON body with its own Content-Type.
            if (language == "json")
                headers.RemoveAll(h => h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase) && h.Value.Trim().Equals("application/json", StringComparison.OrdinalIgnoreCase));
        }
        else if (file is not null)
            body = new PostmanBody(PostmanBody.FileMode) { File = file };
        method ??= body.Mode == PostmanBody.None ? "GET" : "POST";
        PostmanAuth? auth = null;
        if (user is not null)
        {
            var colon = user.IndexOf(':');
            auth = new PostmanAuth(PostmanAuth.Basic, new Dictionary<string, string>
            {
                ["username"] = colon < 0 ? user : user[..colon],
                ["password"] = colon < 0 ? "" : user[(colon + 1)..],
            });
        }
        return new PostmanRequest
        {
            Method = method.ToUpperInvariant(),
            Url = url,
            Query = PostmanRequest.QueryOf(url),
            Headers = headers,
            Body = body,
            Auth = auth,
        };
    }

    static void Header(List<PostmanPair> headers, string line)
    {
        var colon = line.IndexOf(':');
        if (colon > 0)
            headers.Add(new PostmanPair(line[..colon].Trim(), line[(colon + 1)..].Trim()));
    }

    static PostmanPair Pair(string text)
    {
        var equals = text.IndexOf('=');
        return equals < 0 ? new PostmanPair(text, "") : new PostmanPair(text[..equals], text[(equals + 1)..]);
    }

    static PostmanPair Decoded(PostmanPair pair)
    {
        static string Decode(string text)
        {
            try
            {
                return Uri.UnescapeDataString(text.Replace('+', ' '));
            }
            catch (UriFormatException)
            {
                return text;
            }
        }
        return pair with { Key = Decode(pair.Key), Value = Decode(pair.Value) };
    }

    /// <summary>
    /// The command's words as a POSIX shell splits them: 'single', "double" (with its escapes), $'ANSI-C' (a browser's Copy as
    /// cURL), a backslash's character, a line continued by a backslash, and Windows' cmd's ^ before a line's end.
    /// </summary>
    internal static List<string> Words(string command)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        var inWord = false;
        var text = command.Replace("\r\n", "\n", StringComparison.Ordinal);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c is '\\' or '^' && i + 1 < text.Length && text[i + 1] == '\n')
            {
                i++;
                continue;
            }
            if (char.IsWhiteSpace(c))
            {
                if (inWord)
                    words.Add(word.ToString());
                word.Clear();
                inWord = false;
                continue;
            }
            inWord = true;
            if (c == '\'')
            {
                var end = text.IndexOf('\'', i + 1);
                if (end < 0)
                    end = text.Length;
                word.Append(text, i + 1, end - i - 1);
                i = end;
            }
            else if (c == '$' && i + 1 < text.Length && text[i + 1] == '\'')
            {
                for (i += 2; i < text.Length && text[i] != '\''; i++)
                {
                    if (text[i] != '\\' || i + 1 >= text.Length)
                    {
                        word.Append(text[i]);
                        continue;
                    }
                    var e = text[++i];
                    switch (e)
                    {
                        case 'n': word.Append('\n'); break;
                        case 't': word.Append('\t'); break;
                        case 'r': word.Append('\r'); break;
                        case 'u' when i + 4 < text.Length && int.TryParse(text.AsSpan(i + 1, 4), System.Globalization.NumberStyles.HexNumber, null, out var code):
                            word.Append((char)code);
                            i += 4;
                            break;
                        case 'x' when i + 2 < text.Length && int.TryParse(text.AsSpan(i + 1, 2), System.Globalization.NumberStyles.HexNumber, null, out var hex):
                            word.Append((char)hex);
                            i += 2;
                            break;
                        default: word.Append(e); break;
                    }
                }
            }
            else if (c == '"')
            {
                for (i++; i < text.Length && text[i] != '"'; i++)
                {
                    if (text[i] == '\\' && i + 1 < text.Length && text[i + 1] is '"' or '\\' or '$' or '`')
                        i++;
                    else if (text[i] == '\\' && i + 1 < text.Length && text[i + 1] == '\n')
                    {
                        i++;
                        continue;
                    }
                    word.Append(text[i]);
                }
            }
            else if (c == '\\' && i + 1 < text.Length)
                word.Append(text[++i]);
            else
                word.Append(c);
        }
        if (inWord)
            words.Add(word.ToString());
        return words;
    }
}
