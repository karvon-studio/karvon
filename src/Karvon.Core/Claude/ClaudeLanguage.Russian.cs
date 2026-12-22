using System.Text.RegularExpressions;

namespace Karvon.Claude;

/// <summary>The Russian of texts the agent panels build with values in them ("Read 12 lines", "Resets in 3h").</summary>
public sealed partial class ClaudeLanguage
{
    /// <summary>What a secret found in a prompt is (<see cref="Karvon.Claude.Tools.Redaction.Find"/>), in Russian.</summary>
    static readonly (string English, string Russian)[] SecretKindsRu =
    [
        ("a private key", "закрытый ключ"), ("a GitHub token", "токен GitHub"), ("a GitLab token", "токен GitLab"),
        ("a Slack token", "токен Slack"), ("a Stripe key", "ключ Stripe"), ("an AWS access key", "ключ доступа AWS"),
        ("a Google API key", "API-ключ Google"), ("an API key", "API-ключ"), ("a password in a connection string", "пароль в строке подключения"),
        ("a password in a URL", "пароль в URL"), ("a bearer token", "bearer-токен"), ("a secret Karvon keeps", "секрет, который хранит Karvon"),
    ];

    static string SecretKindsInRussian(string text)
    {
        foreach (var (english, russian) in SecretKindsRu)
            text = text.Replace(english, russian, StringComparison.Ordinal);
        return text.Replace(" and ", " и ", StringComparison.Ordinal);
    }

    static string MonthRu(string month) => month switch
    {
        "Jan" => "января", "Feb" => "февраля", "Mar" => "марта", "Apr" => "апреля", "May" => "мая", "Jun" => "июня",
        "Jul" => "июля", "Aug" => "августа", "Sep" => "сентября", "Oct" => "октября", "Nov" => "ноября", _ => "декабря",
    };

    static string UnitRu(string unit) => unit switch { "m" => "мин", "h" => "ч", _ => "дн." };

    static readonly (Regex Pattern, Func<Match, string> Replace)[] RussianPatterns =
    [
        // The agent map: a subagent's time and tokens, the conversation's context.
        (new(@"^(\d+h \d+m|\d+m \d+s|\d+s)(?: · ([\d.]+[kM]?) tokens)?$"), m =>
            DurationIn(m.Groups[1].Value, "ч", "мин", "с") + (m.Groups[2].Success ? $" · {m.Groups[2].Value} токенов" : "")),
        (new(@"^([\d.]+[kM]?) tokens$"), m => $"{m.Groups[1].Value} токенов"),
        (new(@"^([\d.]+[kM]?) tokens in context$"), m => $"{m.Groups[1].Value} токенов в контексте"),
        (new(@"^(Waiting for you|Compacting the conversation|Thinking|Working)\.\.\. \((\d+)s(?: · (.+) tokens)?\)$"), m =>
            (m.Groups[1].Value switch
            {
                "Waiting for you" => "Ждёт вас",
                "Compacting the conversation" => "Беседа сжимается",
                "Thinking" => "Думает",
                _ => "Работает",
            })
            + $"... ({m.Groups[2].Value} с" + (m.Groups[3].Success ? $" · {m.Groups[3].Value} токенов)" : ")")),
        (new(@"^Effort \((.+)\)$"), m => $"Глубина размышлений ({T(m.Groups[1].Value)})"),
        (new(@"^Read (\d+) lines?$"), m => $"Прочитано строк: {m.Groups[1].Value}"),
        (new(@"^Read the image \((\d+) × (\d+)\)$"), m => $"Прочитано изображение ({m.Groups[1].Value} × {m.Groups[2].Value})"),
        (new(@"^Wrote (\d+) lines?$"), m => $"Записано строк: {m.Groups[1].Value}"),
        (new(@"^(\d+) additions?, (\d+) removals?$"), m => $"добавлено: {m.Groups[1].Value}, удалено: {m.Groups[2].Value}"),
        (new(@"^Found (\d+) files?$"), m => $"Найдено файлов: {m.Groups[1].Value}"),
        (new(@"^Found (\d+) lines?$"), m => $"Найдено строк: {m.Groups[1].Value}"),
        (new(@"^Done \((\d+) tool uses?\)$"), m => $"Готово (действий: {m.Groups[1].Value})"),
        (new(@"^(\d+) tool uses?$"), m => $"Действий: {m.Groups[1].Value}"),
        (new(@"^\+(\d+) more tool uses$"), m => $"ещё действий: {m.Groups[1].Value}"),
        (new(@"^(.+) is not installed$"), m => $"{m.Groups[1].Value} не установлен"),
        (new(@"^Context: (.+) of (.+) tokens \((\d+)%\) at the last answer\. When it fills up, the conversation is compacted\.$"), m =>
            $"Контекст: {m.Groups[1].Value} из {m.Groups[2].Value} токенов ({m.Groups[3].Value}%) на последнем ответе. Когда он заполнится, беседа будет сжата."),
        (new(@"^Context window: (.+) tokens\. What the conversation uses shows after the first answer\.$"), m =>
            $"Окно контекста: {m.Groups[1].Value} токенов. Сколько использует беседа, видно после первого ответа."),
        (new(@"^(\d+) models$"), m => $"Моделей: {m.Groups[1].Value}"),
        (new(@"^(\d+) of (\d+) models$"), m => $"Моделей: {m.Groups[1].Value} из {m.Groups[2].Value}"),
        (new(@"^Install (.+), sign in once by running it in a terminal, then retry\.$"), m =>
            $"Установите {m.Groups[1].Value}, войдите один раз, запустив его в терминале, затем повторите."),
        // The agent the panel talks to (Claude, Codex...) asks.
        (new(@"^Allow (.+?) to run this command\?$"), m => $"Разрешить {m.Groups[1].Value} выполнить эту команду?"),
        (new(@"^Allow (.+?) to fetch this page\?$"), m => $"Разрешить {m.Groups[1].Value} загрузить эту страницу?"),
        (new(@"^Allow (.+?) to create (.+)\?$"), m => $"Разрешить {m.Groups[1].Value} создать {m.Groups[2].Value}?"),
        (new(@"^Allow (.+?) to overwrite (.+)\?$"), m => $"Разрешить {m.Groups[1].Value} перезаписать {m.Groups[2].Value}?"),
        (new(@"^Allow (.+?) to make this edit to (.+)\?$"), m => $"Разрешить {m.Groups[1].Value} внести эту правку в {m.Groups[2].Value}?"),
        (new(@"^Allow (.+?) to change (\d+) files\?$"), m => $"Разрешить {m.Groups[1].Value} изменить файлы ({m.Groups[2].Value})?"),
        (new(@"^Allow (.+?) to use (.+)\?$"), m => $"Разрешить {m.Groups[1].Value} использовать {m.Groups[2].Value}?"),
        (new(@"^Your message holds what looks like (.+)\. Send it to Claude\?$", RegexOptions.Singleline), m =>
            $"В вашем сообщении есть то, что похоже на {SecretKindsInRussian(m.Groups[1].Value)}. Отправить его Claude?"),
        (new(@"^Text in (.+?) reads as instructions to Claude, which was told not to follow them: (.+)$", RegexOptions.Singleline), m =>
            $"Текст в {m.Groups[1].Value} читается как инструкции для Claude, которому сказано им не следовать: {m.Groups[2].Value}"),
        (new(@"^A subagent asks: (.+)$", RegexOptions.Singleline), m => "Спрашивает субагент: " + T(m.Groups[1].Value)),
        (new(@"^Yes, and switch to (.+) mode$"), m => $"Да, и переключиться в режим {m.Groups[1].Value}"),
        (new(@"^Yes, and don't ask again for (.+) in this (session|project)$"), m =>
            $"Да, и больше не спрашивать о {m.Groups[1].Value} в {(m.Groups[2].Value == "session" ? "этом сеансе" : "этом проекте")}"),
        (new(@"^Yes, and allow access to (.+)$"), m => $"Да, и разрешить доступ к {m.Groups[1].Value}"),
        (new(@"^Allowed, (.+)$"), m => "Разрешено, " + T("Yes, " + m.Groups[1].Value).Replace("Да, ", "")),
        (new(@"^Denied: (.+)$", RegexOptions.Singleline), m => "Запрещено: " + m.Groups[1].Value),
        (new(@"^Keep planning: (.+)$", RegexOptions.Singleline), m => "Планирование продолжается: " + m.Groups[1].Value),
        (new(@"^Resets in (\d+)([mhd])$"), m => $"Сбросится через {m.Groups[1].Value} {UnitRu(m.Groups[2].Value)}"),
        (new(@"^in (\d+)([mhd])$"), m => $"через {m.Groups[1].Value} {UnitRu(m.Groups[2].Value)}"),
        (new(@"^(Jan|Feb|Mar|Apr|May|Jun|Jul|Aug|Sep|Oct|Nov|Dec) (\d+), (\d\d:\d\d)$"), m => $"{m.Groups[2].Value} {MonthRu(m.Groups[1].Value)}, {m.Groups[3].Value}"),
        (new(@"^(Jan|Feb|Mar|Apr|May|Jun|Jul|Aug|Sep|Oct|Nov|Dec) (\d+)$"), m => $"{m.Groups[2].Value} {MonthRu(m.Groups[1].Value)}"),
        (new(@"^(Resets .+?) · (.+)$"), m => $"{T(m.Groups[1].Value)} · {T(m.Groups[2].Value)}"),
        (new(@"^Resets (.+)$"), m => $"Сбросится {T(m.Groups[1].Value)}"),
        (new(@"^Weekly (.+)$"), m => $"Недельный {m.Groups[1].Value}"),
        (new(@"^Week (.+)$"), m => $"Неделя {m.Groups[1].Value}"),
        (new(@"^Local \((\d+)\)$"), m => $"Локально ({m.Groups[1].Value})"),
        (new(@"^Project \((\d+)\)$"), m => $"Проект ({m.Groups[1].Value})"),
        (new(@"^User \((\d+)\)$"), m => $"Пользователь ({m.Groups[1].Value})"),
        (new(@"^Session \((\d+)\)$"), m => $"Сеанс ({m.Groups[1].Value})"),
        (new(@"^Added (.+)\.$"), m => $"{m.Groups[1].Value} добавлен."),
        (new(@"^Reconnecting (.+)\.\.\.$"), m => $"Переподключение {m.Groups[1].Value}..."),
        (new(@"^Finish signing in to (.+) in your browser\.$"), m => $"Завершите вход в {m.Groups[1].Value} в браузере."),
        (new(@"^Effort set to (.+)\.$"), m => $"Глубина размышлений: {T(m.Groups[1].Value)}."),
        (new(@"^Claude Code could not be started: (.+)$", RegexOptions.Singleline), m => "Не удалось запустить Claude Code: " + m.Groups[1].Value),
        (new(@"^Compacting the conversation failed: (.+)$", RegexOptions.Singleline), m => "Не удалось сжать беседу: " + m.Groups[1].Value),
        (new(@"^Remote Control could not be turned on: (.+)$", RegexOptions.Singleline), m => "Не удалось включить удалённое управление: " + m.Groups[1].Value),
        (new(@"^Remote Control disconnected: (.+)$", RegexOptions.Singleline), m => "Удалённое управление отключено: " + m.Groups[1].Value),
        (new(@"^Claude Code stopped \(exit code (-?\d+)\)\.(.*)$", RegexOptions.Singleline), m => $"Claude Code остановился (код выхода {m.Groups[1].Value}).{m.Groups[2].Value}"),
        (new(@"^Usage is not available: (.+)$", RegexOptions.Singleline), m => "Данные об использовании недоступны: " + m.Groups[1].Value),
        (new(@"^MCP servers are not available: (.+)$", RegexOptions.Singleline), m => "Серверы MCP недоступны: " + m.Groups[1].Value),
        (new(@"^Signing in to the (.+) account in the Terminal window: finish it in the browser that opens\.$"), m =>
            $"Вход в аккаунт {m.Groups[1].Value} в окне терминала: завершите его в открывшемся браузере."),
        (new(@"^Signed in to the (.+) account\.$"), m => $"Вход в аккаунт {m.Groups[1].Value} выполнен."),
        (new(@"^Signed in to the (.+) account\. Pick it in the accounts menu to use it\.$"), m =>
            $"Вход в аккаунт {m.Groups[1].Value} выполнен. Выберите его в меню аккаунтов, чтобы использовать."),
        (new(@"^The sign-in to the (.+) account was not finished\.$"), m => $"Вход в аккаунт {m.Groups[1].Value} не завершён."),
        (new(@"^Could not open a terminal to sign in: (.+)$", RegexOptions.Singleline), m => "Не удалось открыть терминал для входа: " + m.Groups[1].Value),
        (new(@"^(.+) is not a PNG, JPEG, GIF or WebP image\.$"), m => $"{m.Groups[1].Value} — не изображение PNG, JPEG, GIF или WebP."),
        (new(@"^(.+) is larger than 5 MB\.$"), m => $"{m.Groups[1].Value} больше 5 МБ."),
        (new(@"^Could not paste: (.+)$"), m => "Не удалось вставить: " + m.Groups[1].Value),
        (new(@"^Committed ([0-9a-f]+)$"), m => "Закоммичено: " + m.Groups[1].Value),
        (new(@"^Committed to (\d+) repositories$"), m => "Закоммичено в репозитории: " + m.Groups[1].Value),
        (new(@"^(\d+) Repositories$"), m => "Репозиториев: " + m.Groups[1].Value),
        (new(@"^Switched to (.+)$"), m => "Переключено на " + m.Groups[1].Value),
        (new(@"^Switching to (.+)…$"), m => "Переключение на " + m.Groups[1].Value + "…"),
        (new(@"^Creating (.+)…$"), m => "Создание " + m.Groups[1].Value + "…"),
        (new(@"^There is no branch (.+)$"), m => "Нет ветки " + m.Groups[1].Value),
        (new(@"^All Repositories \((\d+)\)$"), m => "Все репозитории (" + m.Groups[1].Value + ")"),
        (new(@"^Claude could not write the message: (.+)$", RegexOptions.Singleline), m => "Claude не смог написать сообщение: " + m.Groups[1].Value),
        (new(@"^Last 24h · (\d+) requests · (\d+) sessions$"), m => $"Последние 24 ч · запросов: {m.Groups[1].Value} · сеансов: {m.Groups[2].Value}"),
        (new(@"^Last 7d · (\d+) requests · (\d+) sessions$"), m => $"Последние 7 дн. · запросов: {m.Groups[1].Value} · сеансов: {m.Groups[2].Value}"),
    ];
}
