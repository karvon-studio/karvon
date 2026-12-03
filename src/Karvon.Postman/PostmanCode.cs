using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Karvon.Postman;

/// <summary>A request as Postman's Code writes it (see <see cref="PostmanSender.SnippetAsync"/>): its values put in.</summary>
public sealed record PostmanSnippet(string Method, string Url, IReadOnlyList<(string Name, string Value)> Headers, string Mode, string? Body,
    IReadOnlyList<PostmanSnippetPart> Form, string? File)
{
    /// <summary>What the code does not have (a digest sign-in, an OAuth 2.0 token not got yet).</summary>
    public string? Note { get; init; }

    public bool IsFormData => Mode == PostmanBody.FormData;

    public bool IsUrlEncoded => Mode == PostmanBody.UrlEncoded;
}

/// <summary>A form's field: a text, or a file by its path.</summary>
public sealed record PostmanSnippetPart(string Name, string Value, bool IsFile);

/// <summary>A request as code, as Postman's Code panel has it: cURL, the HTTP message, C#, Python and JavaScript.</summary>
public static class PostmanCode
{
    public const string Curl = "cURL";
    public const string Http = "HTTP";
    public const string CSharp = "C# - HttpClient";
    public const string Python = "Python - Requests";
    public const string JavaScript = "JavaScript - Fetch";

    public static IReadOnlyList<string> Languages { get; } = [Curl, Http, CSharp, Python, JavaScript];

    public static string Write(string language, PostmanSnippet request) => language switch
    {
        Http => HttpMessage(request),
        CSharp => CSharpCode(request),
        Python => PythonCode(request),
        JavaScript => JavaScriptCode(request),
        _ => CurlCommand(request),
    };

    // ---- cURL -------------------------------------------------------------------------------------------------

    /// <summary>A word for a POSIX shell: in single quotes, a quote of its own closed and put back.</summary>
    static string Sh(string text) => "'" + text.Replace("'", "'\\''", StringComparison.Ordinal) + "'";

    static string CurlCommand(PostmanSnippet r)
    {
        var lines = new List<string> { "curl --location " + (r.Method == "HEAD" ? "--head " : "") + Sh(r.Url) };
        var hasBody = r.Body is not null || r.Form.Count > 0 || r.File is not null;
        if (r.Method is not ("GET" or "HEAD") && !(r.Method == "POST" && hasBody))
            lines.Add("--request " + r.Method);
        foreach (var (name, value) in r.Headers)
            lines.Add("--header " + Sh($"{name}: {value}"));
        if (r.IsFormData)
            foreach (var part in r.Form)
                lines.Add("--form " + Sh(part.IsFile ? $"{part.Name}=@\"{part.Value}\"" : $"{part.Name}=\"{part.Value.Replace("\"", "\\\"", StringComparison.Ordinal)}\""));
        else if (r.IsUrlEncoded)
            foreach (var part in r.Form)
                lines.Add("--data-urlencode " + Sh($"{part.Name}={part.Value}"));
        else if (r.File is { } file)
            lines.Add("--data-binary " + Sh("@" + file));
        else if (r.Body is { } body)
            lines.Add("--data-raw " + Sh(body));
        return string.Join(" \\\n", lines);
    }

    // ---- The HTTP message -------------------------------------------------------------------------------------

    static string HttpMessage(PostmanSnippet r)
    {
        var text = new StringBuilder();
        if (Uri.TryCreate(r.Url, UriKind.Absolute, out var uri))
        {
            text.Append(r.Method).Append(' ').Append(uri.PathAndQuery).Append(" HTTP/1.1\n");
            text.Append("Host: ").Append(uri.IsDefaultPort ? uri.Host : $"{uri.Host}:{uri.Port}").Append('\n');
        }
        else
            text.Append(r.Method).Append(' ').Append(r.Url).Append(" HTTP/1.1\n");
        foreach (var (name, value) in r.Headers)
            text.Append(name).Append(": ").Append(value).Append('\n');
        if (r.IsFormData)
        {
            const string boundary = "----KarvonFormBoundary";
            text.Append("Content-Type: multipart/form-data; boundary=").Append(boundary).Append("\n\n");
            foreach (var part in r.Form)
            {
                text.Append("--").Append(boundary).Append('\n');
                text.Append("Content-Disposition: form-data; name=\"").Append(part.Name).Append('"');
                text.Append(part.IsFile ? $"; filename=\"{Path.GetFileName(part.Value)}\"\nContent-Type: application/octet-stream\n\n(the file {part.Value})\n" : $"\n\n{part.Value}\n");
            }
            text.Append("--").Append(boundary).Append("--\n");
        }
        else if (r.File is { } file)
            text.Append("\n(the file ").Append(file).Append(")\n");
        else if (r.Body is { } body)
            text.Append('\n').Append(body).Append('\n');
        return text.ToString().TrimEnd('\n');
    }

    // ---- C#, Python, JavaScript -------------------------------------------------------------------------------

    static readonly JsonSerializerOptions Readable = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>A string literal C#, Python and JavaScript read alike: in double quotes, escaped as JSON escapes it.</summary>
    static string Str(string text) => JsonSerializer.Serialize(text, Readable);

    static bool IsContentHeader(string name) => name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) || name.Equals("Content-Encoding", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Content-Language", StringComparison.OrdinalIgnoreCase) || name.Equals("Content-Disposition", StringComparison.OrdinalIgnoreCase);

    static string CSharpCode(PostmanSnippet r)
    {
        var text = new StringBuilder();
        text.Append("var client = new HttpClient();\n");
        var method = r.Method switch
        {
            "GET" => "HttpMethod.Get", "POST" => "HttpMethod.Post", "PUT" => "HttpMethod.Put", "PATCH" => "HttpMethod.Patch",
            "DELETE" => "HttpMethod.Delete", "HEAD" => "HttpMethod.Head", "OPTIONS" => "HttpMethod.Options",
            var other => $"new HttpMethod({Str(other)})",
        };
        text.Append("var request = new HttpRequestMessage(").Append(method).Append(", ").Append(Str(r.Url)).Append(");\n");
        foreach (var (name, value) in r.Headers.Where(h => !IsContentHeader(h.Name)))
            text.Append("request.Headers.Add(").Append(Str(name)).Append(", ").Append(Str(value)).Append(");\n");
        var type = r.Headers.FirstOrDefault(h => h.Name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)).Value;
        if (r.IsFormData)
        {
            text.Append("var content = new MultipartFormDataContent();\n");
            foreach (var part in r.Form)
                text.Append(part.IsFile
                    ? $"content.Add(new StreamContent(File.OpenRead({Str(part.Value)})), {Str(part.Name)}, {Str(Path.GetFileName(part.Value))});\n"
                    : $"content.Add(new StringContent({Str(part.Value)}), {Str(part.Name)});\n");
            text.Append("request.Content = content;\n");
        }
        else if (r.IsUrlEncoded)
        {
            text.Append("request.Content = new FormUrlEncodedContent(\n[\n");
            foreach (var part in r.Form)
                text.Append("    new(").Append(Str(part.Name)).Append(", ").Append(Str(part.Value)).Append("),\n");
            text.Append("]);\n");
        }
        else if (r.File is { } file)
        {
            text.Append("request.Content = new StreamContent(File.OpenRead(").Append(Str(file)).Append("));\n");
            if (type is not null)
                text.Append("request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(").Append(Str(type)).Append(");\n");
        }
        else if (r.Body is { } body)
            text.Append("request.Content = new StringContent(").Append(Str(body)).Append(", null, ").Append(Str(type ?? "text/plain")).Append(");\n");
        text.Append("var response = await client.SendAsync(request);\n");
        text.Append("response.EnsureSuccessStatusCode();\n");
        text.Append("Console.WriteLine(await response.Content.ReadAsStringAsync());");
        return text.ToString();
    }

    static string PythonCode(PostmanSnippet r)
    {
        var text = new StringBuilder("import requests\n\n");
        text.Append("url = ").Append(Str(r.Url)).Append("\n\n");
        string data = "None", files = "";
        if (r.IsFormData)
        {
            text.Append("payload = {");
            text.Append(string.Join(", ", r.Form.Where(p => !p.IsFile).Select(p => $"{Str(p.Name)}: {Str(p.Value)}")));
            text.Append("}\n");
            if (r.Form.Any(p => p.IsFile))
            {
                text.Append("files = [\n");
                foreach (var part in r.Form.Where(p => p.IsFile))
                    text.Append("  (").Append(Str(part.Name)).Append(", (").Append(Str(Path.GetFileName(part.Value))).Append(", open(").Append(Str(part.Value)).Append(", \"rb\"), \"application/octet-stream\")),\n");
                text.Append("]\n");
                files = ", files=files";
            }
            data = "payload";
        }
        else if (r.IsUrlEncoded)
        {
            text.Append("payload = {").Append(string.Join(", ", r.Form.Select(p => $"{Str(p.Name)}: {Str(p.Value)}"))).Append("}\n");
            data = "payload";
        }
        else if (r.File is { } file)
        {
            text.Append("payload = open(").Append(Str(file)).Append(", \"rb\")\n");
            data = "payload";
        }
        else if (r.Body is { } body)
        {
            text.Append("payload = ").Append(Str(body)).Append('\n');
            data = "payload";
        }
        if (data != "None")
            text.Append('\n');
        text.Append("headers = {");
        if (r.Headers.Count > 0)
            text.Append('\n').Append(string.Join(",\n", r.Headers.Select(h => $"  {Str(h.Name)}: {Str(h.Value)}"))).Append('\n');
        text.Append("}\n\n");
        text.Append("response = requests.request(").Append(Str(r.Method)).Append(", url, headers=headers, data=").Append(data).Append(files).Append(")\n\n");
        text.Append("print(response.text)");
        return text.ToString();
    }

    static string JavaScriptCode(PostmanSnippet r)
    {
        var text = new StringBuilder();
        var headers = r.IsFormData ? r.Headers.Where(h => !h.Name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)).ToList() : r.Headers.ToList();
        if (headers.Count > 0)
        {
            text.Append("const myHeaders = new Headers();\n");
            foreach (var (name, value) in headers)
                text.Append("myHeaders.append(").Append(Str(name)).Append(", ").Append(Str(value)).Append(");\n");
            text.Append('\n');
        }
        string? body = null;
        if (r.IsFormData)
        {
            text.Append("const formdata = new FormData();\n");
            foreach (var part in r.Form)
                text.Append(part.IsFile
                    ? $"formdata.append({Str(part.Name)}, fileInput.files[0], {Str(part.Value)});\n"
                    : $"formdata.append({Str(part.Name)}, {Str(part.Value)});\n");
            text.Append('\n');
            body = "formdata";
        }
        else if (r.IsUrlEncoded)
        {
            text.Append("const urlencoded = new URLSearchParams();\n");
            foreach (var part in r.Form)
                text.Append("urlencoded.append(").Append(Str(part.Name)).Append(", ").Append(Str(part.Value)).Append(");\n");
            text.Append('\n');
            body = "urlencoded";
        }
        else if (r.File is { } file)
        {
            text.Append("const file = fileInput.files[0]; // ").Append(file).Append("\n\n");
            body = "file";
        }
        else if (r.Body is { } raw)
        {
            text.Append("const raw = ").Append(Str(raw)).Append(";\n\n");
            body = "raw";
        }
        text.Append("const requestOptions = {\n  method: ").Append(Str(r.Method)).Append(",\n");
        if (headers.Count > 0)
            text.Append("  headers: myHeaders,\n");
        if (body is not null)
            text.Append("  body: ").Append(body).Append(",\n");
        text.Append("  redirect: \"follow\"\n};\n\n");
        text.Append("fetch(").Append(Str(r.Url)).Append(", requestOptions)\n");
        text.Append("  .then((response) => response.text())\n");
        text.Append("  .then((result) => console.log(result))\n");
        text.Append("  .catch((error) => console.error(error));");
        return text.ToString();
    }
}
