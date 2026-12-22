using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Karvon.Claude.Remote;

/// <summary>What Telegram said no to: its error code and description ("Bad Request: message is not modified").</summary>
public sealed class TelegramException(string message, int code) : Exception(message)
{
    public int Code => code;
}

public sealed record TelegramUser(long Id, string? UserName, string FirstName, bool IsBot)
{
    /// <summary>"@name", or the first name where there is no user name.</summary>
    public string Display => UserName is { Length: > 0 } name ? "@" + name : FirstName;
}

public sealed record TelegramChat(long Id, string Type, string? Title, bool IsForum)
{
    public bool IsGroup => Type is "group" or "supergroup";
}

/// <summary>
/// A message; <paramref name="ThreadId"/> is its topic's when <paramref name="IsTopicMessage"/> (else it is in General);
/// <paramref name="Date"/> when it was sent (Unix seconds). A photo or a file comes with its caption; several sent at once
/// share their <paramref name="MediaGroupId"/>.
/// </summary>
public sealed record TelegramMessage(int MessageId, TelegramChat Chat, TelegramUser? From, int? ThreadId, bool IsTopicMessage, string? Text, long Date = 0,
    string? Caption = null, TelegramFile? Photo = null, TelegramFile? Document = null, string? MediaGroupId = null)
{
    /// <summary>Anything that is not text, a photo or a file (a voice message, a sticker...).</summary>
    public bool IsOther { get; init; }
}

/// <summary>A file Telegram keeps: fetched by its id (20 MB at most for a bot).</summary>
public sealed record TelegramFile(string FileId, string Name, string? MimeType, long Size);

/// <summary>An inline button pressed.</summary>
public sealed record TelegramCallback(string Id, TelegramUser From, TelegramMessage? Message, string? Data);

public sealed record TelegramUpdate(long UpdateId, TelegramMessage? Message, TelegramCallback? Callback);

/// <summary>An inline button: what it says, and what pressing it sends back (64 bytes at most).</summary>
public sealed record TelegramButton(string Text, string Data);

/// <summary>
/// The few calls of Telegram's Bot API that Karvon's remote control makes: its messages (sent, edited, with buttons), a
/// group's topics, files, and the updates it is sent (long polling: Karvon reaches Telegram, nothing reaches Karvon).
/// The token is in each call's address only: no error, log or exception says it.
/// </summary>
public sealed class TelegramBot(string token, HttpClient http, Uri? api = null)
{
    readonly Uri _api = api ?? new Uri("https://api.telegram.org/");

    /// <summary>A text message holds this many characters at most.</summary>
    public const int MaxText = 4096;

    /// <summary>A file's caption holds this many.</summary>
    public const int MaxCaption = 1024;

    public async Task<TelegramUser> GetMeAsync(CancellationToken ct = default) =>
        User(await CallAsync("getMe", [], ct))!;

    /// <summary>The updates after <paramref name="offset"/>, waiting up to <paramref name="wait"/> for one to come.</summary>
    public async Task<IReadOnlyList<TelegramUpdate>> GetUpdatesAsync(long offset, TimeSpan wait, CancellationToken ct = default)
    {
        var result = await CallAsync("getUpdates", new JsonObject
        {
            ["offset"] = offset,
            ["timeout"] = (int)wait.TotalSeconds,
            ["allowed_updates"] = new JsonArray("message", "callback_query"),
        }, ct, wait + TimeSpan.FromSeconds(15));
        return result is JsonArray updates ? [.. updates.Select(Update).OfType<TelegramUpdate>()] : [];
    }

    /// <summary>A message in HTML (Telegram's few tags), in a topic when <paramref name="threadId"/> is given; its id.</summary>
    public async Task<int> SendMessageAsync(long chatId, int? threadId, string html, IReadOnlyList<IReadOnlyList<TelegramButton>>? buttons = null,
        bool silent = false, CancellationToken ct = default)
    {
        var args = new JsonObject
        {
            ["chat_id"] = chatId,
            ["text"] = html,
            ["parse_mode"] = "HTML",
            ["disable_notification"] = silent,
            ["link_preview_options"] = new JsonObject { ["is_disabled"] = true },
        };
        if (threadId is { } thread)
            args["message_thread_id"] = thread;
        if (buttons is { Count: > 0 })
            args["reply_markup"] = Keyboard(buttons);
        var sent = await CallAsync("sendMessage", args, ct);
        return sent?["message_id"]?.GetValue<int>() ?? 0;
    }

    /// <summary>A message's text changed, its buttons with it (none when none are given); the same text again is no error.</summary>
    public async Task EditMessageAsync(long chatId, int messageId, string html, IReadOnlyList<IReadOnlyList<TelegramButton>>? buttons = null,
        CancellationToken ct = default)
    {
        var args = new JsonObject
        {
            ["chat_id"] = chatId,
            ["message_id"] = messageId,
            ["text"] = html,
            ["parse_mode"] = "HTML",
            ["link_preview_options"] = new JsonObject { ["is_disabled"] = true },
        };
        if (buttons is { Count: > 0 })
            args["reply_markup"] = Keyboard(buttons);
        try
        {
            await CallAsync("editMessageText", args, ct);
        }
        catch (TelegramException ex) when (ex.Code == 400 && ex.Message.Contains("not modified", StringComparison.OrdinalIgnoreCase))
        {
        }
    }

    /// <summary>The most a bot may fetch of a file.</summary>
    public const long MaxDownload = 20 * 1024 * 1024;

    /// <summary>A file someone sent, fetched.</summary>
    public async Task<byte[]> DownloadAsync(TelegramFile file, CancellationToken ct = default)
    {
        if (file.Size > MaxDownload)
            throw new TelegramException(L.F("{0} is larger than 20 MB, which is the most a bot may fetch.", file.Name), 0);
        var found = await CallAsync("getFile", new JsonObject { ["file_id"] = file.FileId }, ct);
        if (found?["file_path"]?.GetValue<string>() is not { Length: > 0 } path)
            throw new TelegramException(L.F("Telegram did not give {0}.", file.Name), 0);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromMinutes(2));
        try
        {
            using var response = await http.GetAsync(new Uri(_api, $"./file/bot{token}/{path}"), HttpCompletionOption.ResponseHeadersRead, cts.Token);
            if (!response.IsSuccessStatusCode)
                throw new TelegramException(L.F("Telegram did not give {0} ({1}).", file.Name, (int)response.StatusCode), (int)response.StatusCode);
            return await response.Content.ReadAsByteArrayAsync(cts.Token);
        }
        catch (HttpRequestException ex)
        {
            throw new TelegramException(L.F("Telegram could not be reached: {0}", ex.Message), 0);
        }
    }

    /// <summary>A message of the bot's taken away; one already gone is no error.</summary>
    public async Task DeleteMessageAsync(long chatId, int messageId, CancellationToken ct = default)
    {
        try
        {
            await CallAsync("deleteMessage", new JsonObject { ["chat_id"] = chatId, ["message_id"] = messageId }, ct);
        }
        catch (TelegramException ex) when (ex.Code == 400)
        {
        }
    }

    /// <summary>A file sent in a topic, with a caption in HTML.</summary>
    public async Task SendDocumentAsync(long chatId, int? threadId, string fileName, byte[] content, string? captionHtml, bool silent = false,
        CancellationToken ct = default)
    {
        using var form = new MultipartFormDataContent
        {
            { new StringContent(chatId.ToString(System.Globalization.CultureInfo.InvariantCulture)), "chat_id" },
            { new StringContent(silent ? "true" : "false"), "disable_notification" },
        };
        if (threadId is { } thread)
            form.Add(new StringContent(thread.ToString(System.Globalization.CultureInfo.InvariantCulture)), "message_thread_id");
        if (captionHtml is { Length: > 0 })
        {
            form.Add(new StringContent(captionHtml), "caption");
            form.Add(new StringContent("HTML"), "parse_mode");
        }
        var file = new ByteArrayContent(content);
        file.Headers.ContentType = new MediaTypeHeaderValue("text/markdown");
        form.Add(file, "document", fileName);
        await SendAsync("sendDocument", form, ct, TimeSpan.FromSeconds(60));
    }

    /// <summary>A topic of a forum group, made; its thread's id.</summary>
    public async Task<int> CreateTopicAsync(long chatId, string name, CancellationToken ct = default)
    {
        var topic = await CallAsync("createForumTopic", new JsonObject { ["chat_id"] = chatId, ["name"] = TopicName(name) }, ct);
        return topic?["message_thread_id"]?.GetValue<int>() ?? throw new TelegramException(L.T("Telegram made no topic."), 0);
    }

    public Task RenameTopicAsync(long chatId, int threadId, string name, CancellationToken ct = default) =>
        CallAsync("editForumTopic", new JsonObject { ["chat_id"] = chatId, ["message_thread_id"] = threadId, ["name"] = TopicName(name) }, ct);

    public Task DeleteTopicAsync(long chatId, int threadId, CancellationToken ct = default) =>
        CallAsync("deleteForumTopic", new JsonObject { ["chat_id"] = chatId, ["message_thread_id"] = threadId }, ct);

    /// <summary>Whether <paramref name="userId"/> is an administrator of the chat who may manage its topics.</summary>
    public async Task<bool> CanManageTopicsAsync(long chatId, long userId, CancellationToken ct = default)
    {
        var member = await CallAsync("getChatMember", new JsonObject { ["chat_id"] = chatId, ["user_id"] = userId }, ct);
        return member?["status"]?.GetValue<string>() switch
        {
            "creator" => true,
            "administrator" => member["can_manage_topics"]?.GetValue<bool>() == true,
            _ => false,
        };
    }

    /// <summary>
    /// A pressed button answered (its spinner stopped), with a short note shown over the chat for a moment, or
    /// (<paramref name="alert"/>) in a window the user closes: what was pressed was not done.
    /// </summary>
    public Task AnswerCallbackAsync(string callbackId, string? text = null, CancellationToken ct = default, bool alert = false)
    {
        var args = new JsonObject { ["callback_query_id"] = callbackId };
        if (text is { Length: > 0 })
            args["text"] = text;
        if (alert)
            args["show_alert"] = true;
        return CallAsync("answerCallbackQuery", args, ct);
    }

    static string TopicName(string name) => name.Length <= 128 ? name : name[..127] + "…";

    static JsonObject Keyboard(IReadOnlyList<IReadOnlyList<TelegramButton>> rows) => new()
    {
        ["inline_keyboard"] = new JsonArray([.. rows.Select(row => (JsonNode)new JsonArray([.. row.Select(b => (JsonNode)new JsonObject { ["text"] = b.Text, ["callback_data"] = b.Data })]))]),
    };

    Task<JsonNode?> CallAsync(string method, JsonObject args, CancellationToken ct, TimeSpan? timeout = null) =>
        SendAsync(method, new StringContent(args.ToJsonString(), Encoding.UTF8, "application/json"), ct, timeout ?? TimeSpan.FromSeconds(30));

    /// <summary>A call, waited for again (a few times) when Telegram asks to slow down.</summary>
    async Task<JsonNode?> SendAsync(string method, HttpContent content, CancellationToken ct, TimeSpan timeout)
    {
        var body = await content.ReadAsByteArrayAsync(ct);
        var headers = content.Headers.ToList();
        for (var attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(_api, $"./bot{token}/{method}")) { Content = new ByteArrayContent(body) };
            foreach (var (name, values) in headers)
                request.Content.Headers.TryAddWithoutValidation(name, values);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeout);
            HttpResponseMessage response;
            try
            {
                response = await http.SendAsync(request, cts.Token);
            }
            catch (HttpRequestException ex)
            {
                // Its message never has the address (with the token) in it, but its inner one might.
                throw new TelegramException(L.F("Telegram could not be reached: {0}", ex.Message), 0);
            }
            using (response)
            {
                var text = await response.Content.ReadAsStringAsync(ct);
                JsonNode? json;
                try
                {
                    json = JsonNode.Parse(text);
                }
                catch (JsonException)
                {
                    throw new TelegramException(L.F("Telegram answered {0} without its JSON.", (int)response.StatusCode), (int)response.StatusCode);
                }
                if (json?["ok"]?.GetValue<bool>() == true)
                    return json["result"];
                var code = json?["error_code"]?.GetValue<int>() ?? (int)response.StatusCode;
                var description = json?["description"]?.GetValue<string>() ?? response.ReasonPhrase ?? "error";
                if (code == (int)HttpStatusCode.TooManyRequests && attempt < 3 && json?["parameters"]?["retry_after"]?.GetValue<int>() is { } wait && wait <= 60)
                {
                    await Task.Delay(TimeSpan.FromSeconds(wait), ct);
                    continue;
                }
                throw new TelegramException(description, code);
            }
        }
    }

    // ---- What Telegram sends ------------------------------------------------------------------------------------

    static TelegramUser? User(JsonNode? node) => node is null ? null : new(
        node["id"]?.GetValue<long>() ?? 0,
        node["username"]?.GetValue<string>(),
        node["first_name"]?.GetValue<string>() ?? "",
        node["is_bot"]?.GetValue<bool>() ?? false);

    static TelegramChat? Chat(JsonNode? node) => node is null ? null : new(
        node["id"]?.GetValue<long>() ?? 0,
        node["type"]?.GetValue<string>() ?? "",
        node["title"]?.GetValue<string>(),
        node["is_forum"]?.GetValue<bool>() ?? false);

    static TelegramMessage? Message(JsonNode? node) => node is null || Chat(node["chat"]) is not { } chat ? null : new(
        node["message_id"]?.GetValue<int>() ?? 0,
        chat,
        User(node["from"]),
        node["message_thread_id"]?.GetValue<int>(),
        node["is_topic_message"]?.GetValue<bool>() ?? false,
        node["text"]?.GetValue<string>(),
        node["date"]?.GetValue<long>() ?? 0,
        node["caption"]?.GetValue<string>(),
        // A photo comes in several sizes, the largest last.
        node["photo"] is JsonArray { Count: > 0 } sizes && sizes[^1] is { } largest
            ? new TelegramFile(largest["file_id"]?.GetValue<string>() ?? "", "photo.jpg", "image/jpeg", largest["file_size"]?.GetValue<long>() ?? 0)
            : null,
        node["document"] is { } document
            ? new TelegramFile(document["file_id"]?.GetValue<string>() ?? "", document["file_name"]?.GetValue<string>() ?? "file",
                document["mime_type"]?.GetValue<string>(), document["file_size"]?.GetValue<long>() ?? 0)
            : null,
        node["media_group_id"]?.GetValue<string>())
    {
        IsOther = node["text"] is null && node["photo"] is null && node["document"] is null
            && (node["voice"] ?? node["audio"] ?? node["video"] ?? node["video_note"] ?? node["sticker"] ?? node["animation"]) is not null,
    };

    static TelegramUpdate? Update(JsonNode? node)
    {
        if (node is null)
            return null;
        var id = node["update_id"]?.GetValue<long>() ?? 0;
        try
        {
            var callback = node["callback_query"] is { } c && User(c["from"]) is { } from
                ? new TelegramCallback(c["id"]?.GetValue<string>() ?? "", from, Message(c["message"]), c["data"]?.GetValue<string>())
                : null;
            return new(id, Message(node["message"]), callback);
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException)
        {
            // One that cannot be read is passed over: asked for again and again, it would hold back those after it.
            return new(id, null, null);
        }
    }
}
