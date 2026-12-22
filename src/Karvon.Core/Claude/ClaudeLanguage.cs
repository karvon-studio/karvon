using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Karvon.Claude;

/// <summary>
/// Karvon Studio's language: English (the texts as written), Russian or Uzbek, for the whole IDE and the agent panels. Keys
/// are the English texts themselves, so anything without a translation shows in English. The IDE's translations are in
/// <c>Lang/ru/*.json</c> and <c>Lang/uz/*.json</c> (embedded); the Claude panel's Uzbek is below, and texts the panels build
/// ("Working... (3s)", "Read 12 lines") go through <see cref="Translate"/>, which also knows their patterns.
/// </summary>
public sealed partial class ClaudeLanguage : INotifyPropertyChanged
{
    public static ClaudeLanguage Instance { get; } = new();

    public static IReadOnlyList<(string Code, string Label)> Languages { get; } = [("en", "English"), ("ru", "Русский"), ("uz", "O‘zbekcha")];

    /// <summary>A language Karvon has: "en", "ru" or "uz".</summary>
    public static bool Has(string? code) => code is "en" or "ru" or "uz";

    string _language = "en";

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>"en", "ru" or "uz".</summary>
    public string Language
    {
        get => _language;
        set
        {
            if (value == _language || !Has(value))
                return;
            _language = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Language)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Code)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        }
    }

    /// <summary>The short code shown on the language button.</summary>
    public string Code => _language.ToUpperInvariant();

    /// <summary>The next language, for the panel's language button: English, Russian, Uzbek, English...</summary>
    public string Next => Languages[(Languages.ToList().FindIndex(l => l.Code == _language) + 1) % Languages.Count].Code;

    public string this[string key] => Translate(key);

    public string Translate(string? text)
    {
        if (string.IsNullOrEmpty(text) || _language == "en")
            return text ?? "";
        var uzbek = _language == "uz";
        if (uzbek && Uzbek.TryGetValue(text!, out var exact))
            return exact;
        if (Strings(_language).TryGetValue(text!, out var ide))
            return ide;
        foreach (var (pattern, replace) in uzbek ? UzbekPatterns : RussianPatterns)
        {
            var match = pattern.Match(text);
            if (match.Success)
                return replace(match);
        }
        // Another agent's panel says Claude's words with its name: translated as Claude's, its name put back.
        foreach (var name in AgentNamesNow())
            if (text.Contains(name, StringComparison.Ordinal))
                foreach (var claude in new[] { "Claude Code", "Claude" })
                {
                    var asClaude = text.Replace(name, claude, StringComparison.Ordinal);
                    var translated = Translate(asClaude);
                    if (translated != asClaude)
                        return translated.Replace(claude, name, StringComparison.Ordinal);
                }
        return text!;
    }

    /// <summary>A text with values in it ("Deleted {0} rows"): its translation, the values put in.</summary>
    public string Format(string format, params object?[] args) => string.Format(CultureInfo.CurrentCulture, Translate(format), args);

    static readonly Dictionary<string, IReadOnlyDictionary<string, string>> Loaded = [];

    /// <summary>The IDE's translations into a language: every <c>Lang/&lt;code&gt;/*.json</c> of Karvon.Core, read the first time.</summary>
    internal static IReadOnlyDictionary<string, string> Strings(string language)
    {
        lock (Loaded)
        {
            if (Loaded.TryGetValue(language, out var known))
                return known;
            var strings = new Dictionary<string, string>(StringComparer.Ordinal);
            var assembly = typeof(ClaudeLanguage).Assembly;
            foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith($"Lang/{language}/", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
            {
                using var stream = assembly.GetManifestResourceStream(name)!;
                foreach (var (english, translated) in JsonSerializer.Deserialize<Dictionary<string, string>>(stream) ?? [])
                    if (translated.Length > 0)
                        strings.TryAdd(english, translated);
            }
            return Loaded[language] = strings;
        }
    }

    static readonly HashSet<string> AgentNames = new(StringComparer.Ordinal);

    /// <summary>An agent's name (Codex, Gemini CLI...) whose panel says Claude's words with it.</summary>
    public static void AddAgentName(string name)
    {
        if (name is "Claude" or "Claude Code" || name.Contains("Claude", StringComparison.Ordinal))
            return;
        lock (AgentNames)
            AgentNames.Add(name);
    }

    static string[] AgentNamesNow()
    {
        lock (AgentNames)
            return [.. AgentNames.OrderByDescending(n => n.Length)];
    }

    static string T(string text) => Instance.Translate(text);

    internal static readonly Dictionary<string, string> Uzbek = new(StringComparer.Ordinal)
    {
        // Header, accounts, language
        ["Switch or add a Claude account"] = "Claude akkauntini almashtirish yoki qo‘shish",
        ["Account & usage (/usage)"] = "Akkaunt va limitlar (/usage)",
        ["MCP servers (/mcp)"] = "MCP serverlar (/mcp)",
        ["Past conversations"] = "Oldingi suhbatlar",
        ["Delete conversation"] = "Suhbatni o‘chirish",
        ["It will be deleted for good."] = "U butunlay o‘chiriladi.",
        ["Claude is working on it, and stops."] = "Claude uning ustida ishlayapti, u to‘xtaydi.",
        ["Could not delete it:"] = "O‘chirib bo‘lmadi:",
        ["Conversations working in the background"] = "Fonda ishlayotgan suhbatlar",
        ["Working"] = "Ishlayapti",
        ["Waiting for you"] = "Sizni kutyapti",
        ["New conversation"] = "Yangi suhbat",
        ["Language: English / Русский / O‘zbekcha"] = "Til: English / Русский / O‘zbekcha",
        ["Accounts"] = "Akkauntlar",
        ["Default"] = "Asosiy",
        ["Sign in"] = "Kirish",
        ["Open the Claude CLI for this account in a terminal to sign in"] = "Kirish uchun bu akkaunt bilan Claude CLI’ni terminalda ochish",
        ["Add an account"] = "Akkaunt qo‘shish",
        ["Each account gets its own folder (~/.claude-NAME), like CLAUDE_CONFIG_DIR in a terminal. You sign in once in the terminal that opens."] =
            "Har bir akkauntning o‘z papkasi bo‘ladi (~/.claude-NOM), terminaldagi CLAUDE_CONFIG_DIR kabi. Ochilgan terminalda bir marta kirasiz.",
        ["Name, e.g. work"] = "Nomi, masalan: ish",
        ["Add"] = "Qo‘shish",
        ["Not signed in"] = "Kirilmagan",
        ["Enter a name with letters or digits."] = "Harf yoki raqamli nom kiriting.",

        // Empty conversation and starters
        ["What shall we build today?"] = "Bugun nima quramiz?",
        ["Claude works right in your solution: it reads and edits files, runs commands and explains code. You approve every change."] =
            "Claude to‘g‘ridan-to‘g‘ri yechimingizda ishlaydi: fayllarni o‘qiydi va tahrirlaydi, buyruqlarni bajaradi, kodni tushuntiradi. Har bir o‘zgarishni siz tasdiqlaysiz.",
        ["Explain this file"] = "Faylni tushuntir",
        ["What it does and why"] = "Nima qiladi va nega",
        ["Find and fix bugs"] = "Xatolarni topib tuzat",
        ["In the open file"] = "Ochiq faylda",
        ["Write tests"] = "Test yoz",
        ["Cover the open file"] = "Ochiq fayl uchun",
        ["Tour the solution"] = "Yechim bilan tanishtir",
        ["Projects and structure"] = "Loyihalar va tuzilma",
        ["Explain what the open file does and how it fits into the solution."] = "Ochiq fayl nima qilishini va yechimda qanday o‘rin tutishini tushuntirib ber.",
        ["Look for bugs in the open file and fix the ones you find."] = "Ochiq fayldagi xatolarni qidir va topganlaringni tuzat.",
        ["Write unit tests for the open file."] = "Ochiq fayl uchun unit testlar yoz.",
        ["Give me a short tour of this solution: projects, structure and where to start."] = "Bu yechim bilan qisqacha tanishtir: loyihalar, tuzilma va qayerdan boshlash kerak.",

        // Prompt
        ["Ask Claude to build, fix or explain something…"] = "Claude’dan biror narsa qurish, tuzatish yoki tushuntirishni so‘rang…",
        ["Attach images or files — or just paste or drop them here"] = "Rasm yoki fayl biriktirish — yoki shunchaki shu yerga joylang yoki tashlang",
        ["Claude sees this file and your selection. Click to include or leave it out."] = "Claude bu faylni va belgilangan qismni ko‘radi. Qo‘shish yoki chiqarish uchun bosing.",
        ["How much Claude may do on its own, and how hard it thinks (Shift+Tab to switch)"] = "Claude o‘zi qancha ish qila oladi va qanchalik chuqur o‘ylaydi (Shift+Tab bilan almashtirish)",
        ["Model Claude answers with"] = "Claude javob beradigan model",
        ["The agent and the model that answer: click to choose others"] = "Javob beradigan agent va model: boshqasini tanlash uchun bosing",
        ["Agent"] = "Agent",
        ["Choose Agent and Model"] = "Agent va modelni tanlash",
        ["Choose Agent and Model…"] = "Agent va modelni tanlash…",
        ["Search models by name, id or what they are"] = "Modellarni nomi, id’si yoki tavsifi bo‘yicha qidirish",
        ["Listing its models…"] = "Modellari ro‘yxati olinmoqda…",
        ["No model chosen: the agent answers with its own default."] = "Model tanlanmagan: agent o‘zining standart modeli bilan javob beradi.",
        ["Use"] = "Tanlash",
        ["Look again"] = "Qayta tekshirish",
        ["Ready"] = "Tayyor",
        ["Not installed"] = "O‘rnatilmagan",
        ["Needs an API key"] = "API kaliti kerak",
        ["OpenAI's Codex CLI, signed in with ChatGPT or an API key"] = "OpenAI’ning Codex CLI’si, ChatGPT yoki API kaliti bilan kirilgan",
        ["Codex is not installed"] = "Codex o‘rnatilmagan",
        ["API key"] = "API kaliti",
        ["Save key"] = "Kalitni saqlash",
        ["OpenRouter needs an API key"] = "OpenRouter uchun API kaliti kerak",
        ["Add your OpenRouter API key (openrouter.ai/keys) in Choose Agent and Model: Karvon keeps it in its vault and sends it only to OpenRouter."] =
            "OpenRouter API kalitingizni (openrouter.ai/keys) “Agent va modelni tanlash” oynasida kiriting: Karvon uni o‘z seyfida saqlaydi va faqat OpenRouter’ga yuboradi.",
        ["Any model (GPT, Gemini, Qwen, DeepSeek, Kimi, GLM...) on your OpenRouter key"] = "OpenRouter kalitingiz bilan istalgan model (GPT, Gemini, Qwen, DeepSeek, Kimi, GLM...)",
        ["Claude API needs an API key"] = "Claude API uchun API kaliti kerak",
        ["Add your Anthropic API key (platform.claude.com/settings/keys) in Choose Agent and Model: Karvon keeps it in its vault and sends it only to Anthropic."] =
            "Anthropic API kalitingizni (platform.claude.com/settings/keys) “Agent va modelni tanlash” oynasida kiriting: Karvon uni o‘z seyfida saqlaydi va faqat Anthropic’ga yuboradi.",
        ["Claude's models through Anthropic's API, on your API key"] = "Claude modellari Anthropic API’si orqali, API kalitingiz bilan",
        ["BytePlus ModelArk needs an API key"] = "BytePlus ModelArk uchun API kaliti kerak",
        ["Add your BytePlus ModelArk API key (console.byteplus.com) in Choose Agent and Model: Karvon keeps it in its vault and sends it only to BytePlus ModelArk."] =
            "BytePlus ModelArk API kalitingizni (console.byteplus.com) “Agent va modelni tanlash” oynasida kiriting: Karvon uni o‘z seyfida saqlaydi va faqat BytePlus ModelArk’ga yuboradi.",
        ["DeepSeek needs an API key"] = "DeepSeek uchun API kaliti kerak",
        ["Add your DeepSeek API key (platform.deepseek.com/api_keys) in Choose Agent and Model: Karvon keeps it in its vault and sends it only to DeepSeek."] =
            "DeepSeek API kalitingizni (platform.deepseek.com/api_keys) “Agent va modelni tanlash” oynasida kiriting: Karvon uni o‘z seyfida saqlaydi va faqat DeepSeek’ga yuboradi.",
        ["Groq needs an API key"] = "Groq uchun API kaliti kerak",
        ["Add your Groq API key (console.groq.com/keys) in Choose Agent and Model: Karvon keeps it in its vault and sends it only to Groq."] =
            "Groq API kalitingizni (console.groq.com/keys) “Agent va modelni tanlash” oynasida kiriting: Karvon uni o‘z seyfida saqlaydi va faqat Groq’ga yuboradi.",
        ["Mistral needs an API key"] = "Mistral uchun API kaliti kerak",
        ["Add your Mistral API key (console.mistral.ai/api-keys) in Choose Agent and Model: Karvon keeps it in its vault and sends it only to Mistral."] =
            "Mistral API kalitingizni (console.mistral.ai/api-keys) “Agent va modelni tanlash” oynasida kiriting: Karvon uni o‘z seyfida saqlaydi va faqat Mistral’ga yuboradi.",
        ["ByteDance's Seed and the other models of BytePlus ModelArk, on your key"] = "ByteDance’ning Seed’i va BytePlus ModelArk’ning boshqa modellari, kalitingiz bilan",
        ["DeepSeek's own models, on your DeepSeek key"] = "DeepSeek’ning o‘z modellari, DeepSeek kalitingiz bilan",
        ["Open models on Groq's fast inference, on your Groq key"] = "Groq’ning tezkor serverlaridagi ochiq modellar, Groq kalitingiz bilan",
        ["Mistral AI's models, on your Mistral key"] = "Mistral AI modellari, Mistral kalitingiz bilan",
        ["A local model in Ollama, on this computer"] = "Shu kompyuterdagi Ollama’da lokal model",
        ["A local model in LM Studio's server, on this computer"] = "Shu kompyuterdagi LM Studio serverida lokal model",
        ["Ollama is not set up"] = "Ollama sozlanmagan",
        ["Google's Gemini CLI, through the Agent Client Protocol"] = "Google’ning Gemini CLI’si, Agent Client Protocol orqali",
        ["An agent of yours, through the Agent Client Protocol"] = "Sizning agentingiz, Agent Client Protocol orqali",
        ["LM Studio is not set up"] = "LM Studio sozlanmagan",
        ["Install Ollama and pull a model that calls tools, then retry."] = "Ollama’ni o‘rnating va tool chaqira oladigan modelni yuklab oling, so‘ng qayta urining.",
        ["Start LM Studio's local server with a model loaded, then retry."] = "LM Studio’ning lokal serverini model yuklangan holda ishga tushiring, so‘ng qayta urining.",
        ["Install the Codex CLI, sign in once by running codex in a terminal, then retry."] = "Codex CLI’ni o‘rnating, terminalda codex’ni bir marta ishga tushirib kiring, so‘ng qayta urining.",
        ["Send (Enter)"] = "Yuborish (Enter)",
        ["Stop Claude (Esc)"] = "Claude’ni to‘xtatish (Esc)",
        ["Esc to stop"] = "Esc — to‘xtatish",
        ["Enter"] = "Enter",
        [" to send  ·  "] = " — yuborish  ·  ",
        [" new line  ·  "] = " — yangi qator  ·  ",
        [" commands  ·  "] = " buyruqlar  ·  ",
        [" files"] = " fayllar",
        [" files  ·  "] = " fayllar  ·  ",
        [" paste images"] = " rasm joylash",
        ["Attach images or files (Ctrl+V pastes them, or drop them here)"] = "Rasm yoki fayl biriktirish (Ctrl+V bilan joylang yoki shu yerga tashlang)",
        ["Model"] = "Model",
        ["Drop images or files to attach"] = "Biriktirish uchun rasm yoki faylni shu yerga tashlang",
        ["Remove"] = "Olib tashlash",

        // Tokens strip
        ["Context"] = "Kontekst",
        ["Compact"] = "Ixchamlash",
        ["Session"] = "Sessiya",
        ["Week"] = "Hafta",
        ["How much context this conversation uses. Click for the breakdown (/context)."] = "Bu suhbat qancha kontekst ishlatayotgani. Batafsil ko‘rish uchun bosing (/context).",
        ["Summarize the conversation so far so each answer costs fewer tokens (/compact)"] = "Suhbatni xulosalab, har bir javobga kamroq token sarflash (/compact)",
        ["Plan limits: how much is used and when it starts over. Click for details."] = "Tarif limitlari: qancha ishlatilgan va qachon yangilanadi. Batafsil uchun bosing.",
        ["tokens"] = "token",

        // Conversation
        ["Thought process"] = "Fikrlash jarayoni",
        ["Show Claude's reasoning"] = "Claude’ning mulohazasini ko‘rsatish",
        ["Show details"] = "Tafsilotlar",
        ["Open file"] = "Faylni ochish",
        ["Open side-by-side diff"] = "Yonma-yon farqni ochish",
        ["Yes, allow this"] = "Ha, ruxsat beraman",
        ["No"] = "Yo‘q",
        ["No — tell Claude what to do instead"] = "Yo‘q — Claude’ga nima qilish kerakligini yozing",
        ["Claude has a few questions"] = "Claude’ning bir nechta savoli bor",
        ["Something else? Type your own answer"] = "Boshqa javob? O‘zingiz yozing",
        ["Submit answers"] = "Javoblarni yuborish",
        ["Claude's plan"] = "Claude rejasi",
        ["Ready to go ahead?"] = "Davom etamizmi?",
        ["Yes, and auto-accept edits"] = "Ha, tahrirlarni avtomatik qabul qil",
        ["Yes, and manually approve edits"] = "Ha, tahrirlarni o‘zim tasdiqlayman",
        ["Not yet — tell Claude what to change"] = "Hali emas — Claude’ga nimani o‘zgartirishni yozing",
        ["Keep planning"] = "Rejalashtirishni davom ettirish",
        ["Copy"] = "Nusxa",
        ["Jump to bottom"] = "Pastga o‘tish",
        ["Show earlier messages"] = "Oldingi xabarlarni ko‘rsatish",
        ["Show more"] = "Ko‘proq ko‘rsatish",
        ["Show less"] = "Kamroq ko‘rsatish",
        ["The summary that replaced the earlier messages"] = "Oldingi xabarlar o‘rnini olgan xulosa",
        ["Copied"] = "Nusxalandi",
        ["Copy the answer"] = "Javobni nusxalash",
        ["Copy the code"] = "Kodni nusxalash",
        ["Attach to the prompt"] = "So‘rovga biriktirish",
        ["Images"] = "Rasmlar",
        ["All files"] = "Barcha fayllar",

        // Commit panel
        ["Commit, pull and push (Claude writes the message)"] = "Commit, pull va push (xabarni Claude yozadi)",
        ["Commit"] = "Commit",
        ["Refresh"] = "Yangilash",
        ["This solution is not in a git repository."] = "Bu yechim git repozitoriyasida emas.",
        ["Commits as"] = "Commit muallifi:",
        ["git pull"] = "git pull",
        ["git push"] = "git push",
        ["Pull"] = "Pull",
        ["Push"] = "Push",
        ["Claude reads the changes and writes the message. Nothing is committed until you press Commit."] =
            "Claude o‘zgarishlarni o‘qib, xabarni yozadi. Commit tugmasini bosmaguningizcha hech narsa commit qilinmaydi.",
        ["Generate message"] = "Xabarni yozdirish",
        ["Commit with your git name and email (Ctrl+Enter)"] = "Git’dagi ismingiz va emailingiz bilan commit qilish (Ctrl+Enter)",
        ["Commit message"] = "Commit xabari",
        ["Also commit the changes that are not staged (git add -A)"] = "Stage qilinmagan o‘zgarishlarni ham qo‘shish (git add -A)",
        ["Changes"] = "O‘zgarishlar",
        ["No changes: nothing to commit."] = "O‘zgarish yo‘q: commit qiladigan narsa yo‘q.",
        ["staged"] = "staged",
        ["Added"] = "Qo‘shilgan",
        ["Deleted"] = "O‘chirilgan",
        ["Renamed"] = "Nomi o‘zgargan",
        ["Conflict"] = "Ziddiyat",
        ["Modified"] = "O‘zgargan",
        ["Claude is writing the commit message…"] = "Claude commit xabarini yozmoqda…",
        ["There are no changes to describe."] = "Tavsiflash uchun o‘zgarish yo‘q.",
        ["Check the message, then commit."] = "Xabarni tekshiring, so‘ng commit qiling.",
        ["Committing…"] = "Commit qilinmoqda…",
        ["Pulling…"] = "Pull qilinmoqda…",
        ["Pushing…"] = "Push qilinmoqda…",
        ["Already up to date"] = "Hammasi yangi",
        ["Git Changes"] = "Git o‘zgarishlari",
        ["Repositories"] = "Repozitoriyalar",
        ["Branch"] = "Branch",
        ["Fetch"] = "Fetch",
        ["Sync (pull, then push)"] = "Sinxronlash (pull, so‘ng push)",
        ["Outgoing / incoming commits"] = "Chiquvchi / kiruvchi commitlar",
        ["Outgoing commits"] = "Chiquvchi commitlar",
        ["Enter a message <Required>"] = "Xabar yozing <Majburiy>",
        ["Commit All"] = "Hammasini commit qilish",
        ["Commit All Repos"] = "Barcha repolarni commit qilish",
        ["Commit Staged"] = "Stage qilinganlarni commit qilish",
        ["Staged Changes"] = "Stage qilingan o‘zgarishlar",
        ["Stage"] = "Stage qilish",
        ["Unstage"] = "Stage’dan olish",
        ["Stage all"] = "Hammasini stage qilish",
        ["Unstage all"] = "Hammasini stage’dan olish",
        ["Filter repositories"] = "Repozitoriyalarni qidirish",
        ["Fetching…"] = "Fetch qilinmoqda…",
        ["Syncing…"] = "Sinxronlanmoqda…",
        ["Fetched"] = "Fetch qilindi",
        ["Synced"] = "Sinxronlandi",
        ["Branches"] = "Branchlar",
        ["Filter branches"] = "Branchlarni qidirish",
        ["New branch name"] = "Yangi branch nomi",
        ["New branch"] = "Yangi branch",
        ["Create the branch from the current commit and switch to it"] = "Joriy commitdan branch ochib, unga o‘tish",
        ["Local"] = "Lokal",
        ["Remote"] = "Remote",
        ["Pulled"] = "Pull qilindi",
        ["Pushed"] = "Push qilindi",

        // Not installed, history
        ["Claude Code is not installed"] = "Claude Code o‘rnatilmagan",
        ["Install the Claude Code CLI (in PowerShell), sign in once by running claude in a terminal, then retry."] =
            "Claude Code CLI’ni o‘rnating (PowerShell’da), terminalda claude’ni ishga tushirib bir marta kiring, so‘ng qayta urining.",
        ["Already installed somewhere else? Set the KARVON_CLAUDE_PATH environment variable to claude.exe and restart Visual Studio."] =
            "Boshqa joyga o‘rnatilganmi? KARVON_CLAUDE_PATH muhit o‘zgaruvchisini claude.exe’ga yo‘naltiring va Visual Studio’ni qayta oching.",
        ["Retry"] = "Qayta urinish",
        ["No conversations in this folder yet."] = "Bu papkada hali suhbatlar yo‘q.",

        // Modes
        ["Modes"] = "Rejimlar",
        ["Shift"] = "Shift",
        [" to switch"] = " — almashtirish",
        ["Manual"] = "Qo‘lda",
        ["Edit automatically"] = "Avtomatik tahrir",
        ["Plan"] = "Reja",
        ["Auto"] = "Avto",
        ["Bypass permissions"] = "Ruxsat so‘ramasdan",
        ["Claude runs every command and edits files without asking. Only where nothing can be harmed, such as a sandbox or container."] =
            "Claude har qanday buyruqni bajaradi va fayllarni so‘ramasdan tahrirlaydi. Faqat hech narsa zarar ko‘rmaydigan joyda (sandbox, konteyner) ishlating.",
        ["Claude asks before each edit or command."] = "Claude har bir tahrir yoki buyruqdan oldin so‘raydi.",
        ["Claude edits files without asking; commands still need your approval."] = "Claude fayllarni so‘ramasdan tahrirlaydi; buyruqlar uchun baribir ruxsatingiz kerak.",
        ["Claude explores the code and proposes a plan before changing anything."] = "Claude kodni o‘rganadi va biror narsani o‘zgartirishdan oldin reja taklif qiladi.",
        ["Claude runs what passes a safety check and stops to ask about anything risky."] = "Claude xavfsizlik tekshiruvidan o‘tganini bajaradi, xavfli narsalarda to‘xtab so‘raydi.",
        ["Low"] = "Past",
        ["Medium"] = "O‘rta",
        ["High"] = "Yuqori",
        ["Extra high"] = "Juda yuqori",
        ["Max"] = "Maksimal",

        // Usage dialog
        ["Account & Usage"] = "Akkaunt va limitlar",
        ["Context window Ollama loads the model with"] = "Ollama modelni yuklaydigan kontekst oynasi",
        ["larger than the model's own"] = "modelnikidan katta",
        ["Context window"] = "Kontekst oynasi",
        ["What Ollama loads a model with: a larger window holds more of the conversation, and takes more memory. A model whose own window is smaller gets its own."] = "Ollama modelni shu oyna bilan yuklaydi: kattaroq oynaga suhbatning ko‘proq qismi sig‘adi, lekin u ko‘proq xotira oladi. O‘z oynasi kichikroq model o‘zinikini oladi.",
        ["Agent map"] = "Agentlar xaritasi",
        ["subagents · choose one for its details"] = "ta yordamchi agent · tafsilotlari uchun birini tanlang",
        ["Asked"] = "Topshiriq",
        ["Answered"] = "Javob",
        ["Show in the conversation"] = "Suhbatda ko‘rsatish",
        ["Running in the background"] = "Fonda ishlayapti",
        ["Running"] = "Ishlayapti",
        ["Completed"] = "Tugadi",
        ["Ended with an error"] = "Xato bilan tugadi",
        ["Stopped"] = "To‘xtatildi",
        ["Close"] = "Yopish",
        ["Loading..."] = "Yuklanmoqda...",
        ["ACCOUNT"] = "AKKAUNT",
        ["USAGE"] = "LIMITLAR",
        ["Manage usage on claude.ai"] = "Limitlarni claude.ai’da boshqarish",
        ["WHAT'S CONTRIBUTING TO YOUR LIMITS USAGE?"] = "LIMITLARNI NIMA SARFLAYAPTI?",
        ["Day"] = "Kun",
        ["Approximate, from local sessions on this machine; other devices and claude.ai are not included."] =
            "Taxminiy, shu kompyuterdagi sessiyalar bo‘yicha; boshqa qurilmalar va claude.ai kirmaydi.",
        ["Skills"] = "Skill’lar",
        ["% of usage"] = "% sarf",
        ["Auth method"] = "Kirish usuli",
        ["Claude.ai account"] = "Claude.ai akkaunti",
        ["API key"] = "API kalit",
        ["Email"] = "Email",
        ["Organization"] = "Tashkilot",
        ["Session (5hr)"] = "Sessiya (5 soat)",
        ["Weekly (7 day)"] = "Haftalik (7 kun)",
        ["Resets soon"] = "Tez orada yangilanadi",
        ["soon"] = "tez orada",

        // MCP
        ["MCP servers"] = "MCP serverlar",
        ["Learn more about MCP"] = "MCP haqida batafsil",
        ["Filter servers..."] = "Serverlarni filtrlash...",
        ["Add server"] = "Server qo‘shish",
        ["Add an MCP server"] = "MCP server qo‘shish",
        ["Name (e.g. github)"] = "Nomi (masalan: github)",
        ["Cancel"] = "Bekor qilish",
        ["Connected"] = "Ulangan",
        ["Connecting"] = "Ulanmoqda",
        ["Disabled"] = "O‘chirilgan",
        ["Needs Auth"] = "Kirish kerak",
        ["Failed - retry"] = "Xato — qayta urinish",
        ["Enable"] = "Yoqish",
        ["Disable"] = "O‘chirish",
        ["Sign in to this server in your browser"] = "Bu serverga brauzerda kiring",
        ["Reconnect"] = "Qayta ulash",
        ["Local (this project, only you)"] = "Lokal (shu loyiha, faqat siz)",
        ["Project (.mcp.json, shared)"] = "Loyiha (.mcp.json, umumiy)",
        ["User (all your projects)"] = "Foydalanuvchi (barcha loyihalaringiz)",
        ["Enter a name without spaces."] = "Bo‘sh joysiz nom kiriting.",
        ["Enter the command that starts the server."] = "Serverni ishga tushiradigan buyruqni kiriting.",
        ["Enter the server's URL."] = "Server URL manzilini kiriting.",
        ["Command, e.g. npx -y @modelcontextprotocol/server-everything"] = "Buyruq, masalan: npx -y @modelcontextprotocol/server-everything",
        ["URL, e.g. https://example.com/mcp"] = "URL, masalan: https://example.com/mcp",

        // Tool calls and outcomes from the view model
        ["Read"] = "O‘qish",
        ["Write"] = "Yozish",
        ["Update"] = "Yangilash",
        ["Edit Notebook"] = "Notebook tahriri",
        ["Search"] = "Qidiruv",
        ["Fetch"] = "Yuklab olish",
        ["Web Search"] = "Internetda qidiruv",
        ["Update Todos"] = "Vazifalar ro‘yxati",
        ["No files found"] = "Fayl topilmadi",
        ["No matches"] = "Mos kelmadi",
        ["(No output)"] = "(Natija yo‘q)",
        ["Denied by you"] = "Siz rad etdingiz",
        ["Not run: Karvon has a tool for this"] = "Ishga tushirilmadi: Karvonda buning uchun vosita bor",
        ["Allowed"] = "Ruxsat berildi",
        ["Denied"] = "Rad etildi",
        ["Cancelled"] = "Bekor qilindi",
        ["Answered on another device"] = "Boshqa qurilmada javob berildi",

        // Remote Control
        ["Remote Control"] = "Remote Control",
        ["Connecting…"] = "Ulanmoqda…",
        ["Sent with Remote Control"] = "Remote Control orqali yuborilgan",
        ["This folder is not trusted yet: Claude reads it, and building, testing or running its code and every change ask. Its .claude settings (hooks, allow rules), .mcp.json servers and data sources are not used."] =
            "Bu papkaga hali ishonilmagan: Claude uni o‘qiydi, kodini build qilish, test qilish, ishga tushirish va har bir o‘zgarish so‘raladi. Uning .claude sozlamalari (hook’lar, allow qoidalari), .mcp.json serverlari va data source’lari ishlatilmaydi.",
        ["Trust this folder"] = "Bu papkaga ishonish",
        ["This session’s audit trail"] = "Shu sessiyaning audit yozuvlari",
        ["Remote Control: continue this conversation from claude.ai/code or the Claude app (/remote-control)"] =
            "Remote Control: bu suhbatni claude.ai/code yoki Claude ilovasidan davom ettiring (/remote-control)",
        ["Remote Control is on: continue this conversation at claude.ai/code or in the Claude app. Click to turn it off."] =
            "Remote Control yoqilgan: bu suhbatni claude.ai/code yoki Claude ilovasida davom ettiring. O‘chirish uchun bosing.",
        ["Remote Control is connecting… Click to turn it off."] = "Remote Control ulanmoqda… O‘chirish uchun bosing.",
        ["Remote Control is on · Click to open the conversation at claude.ai/code · /remote-control turns it off"] =
            "Remote Control yoqilgan · Suhbatni claude.ai/code’da ochish uchun bosing · /remote-control uni o‘chiradi",
        ["Continue this conversation from claude.ai/code or the Claude app (on/off)"] = "Bu suhbatni claude.ai/code yoki Claude ilovasidan davom ettirish (on/off)",
        ["Claude Code does not offer Remote Control here: it works only straight to api.anthropic.com (no cloud provider, ANTHROPIC_BASE_URL or proxy of your own in the way), and your organization's settings may turn it off."] =
            "Claude Code bu yerda Remote Control bermaydi: u faqat to‘g‘ridan-to‘g‘ri api.anthropic.com bilan ishlaydi (bulut provayderi, o‘zingizning ANTHROPIC_BASE_URL yoki proksi bo‘lmasa), tashkilotingiz sozlamalari ham uni o‘chirishi mumkin.",
        ["Remote Control disconnected."] = "Remote Control uzildi.",
        ["Approved, editing automatically"] = "Tasdiqlandi, avtomatik tahrirlanmoqda",
        ["Approved, asking before edits"] = "Tasdiqlandi, tahrirdan oldin so‘raladi",
        ["Answer each question first."] = "Avval har bir savolga javob bering.",
        ["Yes, allow all edits during this session"] = "Ha, shu sessiya davomida barcha tahrirlarga ruxsat",
        ["Interrupted."] = "To‘xtatildi.",
        ["Conversation compacted"] = "Suhbat ixchamlandi",
        ["Claude stopped: the maximum number of turns was reached."] = "Claude to‘xtadi: navbatlar soni chegarasiga yetildi.",
        ["Claude Code reported an error."] = "Claude Code xato haqida xabar berdi.",

        // The panel's own texts: its prompt, welcome, menus.
        ["Ask Claude to edit, fix or explain... (/ for commands, @ for files)"] = "Claude’dan tahrirlash, tuzatish yoki tushuntirishni so‘rang... (/ — buyruqlar, @ — fayllar)",
        ["Claude Code works in your solution folder: it can read and edit files, run commands and explain code. You approve each edit unless you choose to edit automatically."] =
            "Claude Code solution papkangizda ishlaydi: fayllarni o‘qiydi va tahrirlaydi, buyruqlarni bajaradi va kodni tushuntiradi. Avtomatik tahrirlashni tanlamaguningizcha har bir tahrirni o‘zingiz tasdiqlaysiz.",
        ["Here is Claude’s plan:"] = "Claude’ning rejasi:",
        ["How much Claude may do on its own, and how hard it thinks (Shift+Tab switches mode)"] = "Claude o‘zi qancha ish qila oladi va qanchalik chuqur o‘ylaydi (Shift+Tab rejimni almashtiradi)",
        ["Install the Claude Code CLI, sign in once by running claude in a terminal, then retry."] = "Claude Code CLI’ni o‘rnating, terminalda claude’ni bir marta ishga tushirib kiring, so‘ng qayta urining.",
        ["No, and tell Claude what to do differently"] = "Yo‘q, Claude’ga boshqacha nima qilishni yozing",
        ["No, keep planning (tell Claude what to change)"] = "Yo‘q, rejalashtirishda davom eting (Claude’ga nimani o‘zgartirishni yozing)",
        ["Other (type your own answer)"] = "Boshqa (o‘z javobingizni yozing)",
        ["Thinking"] = "Fikrlash",
        ["WHAT’S CONTRIBUTING TO YOUR LIMITS USAGE?"] = "LIMITLARNI NIMA SARFLAYAPTI?",
        ["What can I help you build?"] = "Nima qurishda yordam beray?",
        ["Would you like to proceed?"] = "Davom etamizmi?",
        ["Plan mode"] = "Reja rejimi",
        ["Yes"] = "Ha",
        ["esc to interrupt"] = "to‘xtatish uchun esc",
        ["to switch"] = "— almashtirish",

        // A prompt held back for the secrets in it
        ["Kept from Claude, for now"] = "Hozircha Claude’ga yuborilmadi",
        ["Send it with them hidden"] = "Ularni yashirib yuborish",
        ["Send it as it is"] = "Shundayligicha yuborish",
        ["Don’t send it"] = "Yubormaslik",
        ["Sent with the secrets hidden."] = "Sirlar yashirilib yuborildi.",
        ["Sent as it is."] = "Shundayligicha yuborildi.",
        ["Not sent."] = "Yuborilmadi.",
    };

    /// <summary>What a secret found in a prompt is (<see cref="Karvon.Claude.Tools.Redaction.Find"/>), in Uzbek.</summary>
    static readonly (string English, string Uzbek)[] SecretKinds =
    [
        ("a private key", "maxfiy kalit"), ("a GitHub token", "GitHub tokeni"), ("a GitLab token", "GitLab tokeni"),
        ("a Slack token", "Slack tokeni"), ("a Stripe key", "Stripe kaliti"), ("an AWS access key", "AWS kirish kaliti"),
        ("a Google API key", "Google API kaliti"), ("an API key", "API kaliti"), ("a password in a connection string", "ulanish satridagi parol"),
        ("a password in a URL", "URL ichidagi parol"), ("a bearer token", "bearer token"), ("a secret Karvon keeps", "Karvon saqlaydigan sir"),
    ];

    /// <summary>"9m 48s" in a language's units ("9 daq 48 s").</summary>
    static string DurationIn(string duration, string hours, string minutes, string seconds) =>
        Regex.Replace(duration, @"(\d+)([hms])", m => $"{m.Groups[1].Value} {(m.Groups[2].Value switch { "h" => hours, "m" => minutes, _ => seconds })}");

    static string SecretKindsInUzbek(string text)
    {
        foreach (var (english, uzbek) in SecretKinds)
            text = text.Replace(english, uzbek, StringComparison.Ordinal);
        return text.Replace(" and ", " va ", StringComparison.Ordinal);
    }

    static readonly (Regex Pattern, Func<Match, string> Replace)[] UzbekPatterns =
    [
        // The agent map: a subagent's time and tokens, the conversation's context.
        (new(@"^(\d+h \d+m|\d+m \d+s|\d+s)(?: · ([\d.]+[kM]?) tokens)?$"), m =>
            DurationIn(m.Groups[1].Value, "soat", "daq", "s") + (m.Groups[2].Success ? $" · {m.Groups[2].Value} token" : "")),
        (new(@"^([\d.]+[kM]?) tokens$"), m => $"{m.Groups[1].Value} token"),
        (new(@"^([\d.]+[kM]?) tokens in context$"), m => $"kontekstda {m.Groups[1].Value} token"),
        (new(@"^(Waiting for you|Compacting the conversation|Thinking|Working)\.\.\. \((\d+)s(?: · (.+) tokens)?\)$"), m =>
            (m.Groups[1].Value switch
            {
                "Waiting for you" => "Sizni kutyapti",
                "Compacting the conversation" => "Suhbat ixchamlanmoqda",
                "Thinking" => "O‘ylayapti",
                _ => "Ishlayapti",
            })
            + $"... ({m.Groups[2].Value}s" + (m.Groups[3].Success ? $" · {m.Groups[3].Value} token)" : ")")),
        (new(@"^Effort \((.+)\)$"), m => $"Fikrlash darajasi ({T(m.Groups[1].Value)})"),
        (new(@"^Read (\d+) lines?$"), m => $"{m.Groups[1].Value} qator o‘qildi"),
        (new(@"^Read the image \((\d+) × (\d+)\)$"), m => $"Rasm o‘qildi ({m.Groups[1].Value} × {m.Groups[2].Value})"),
        (new(@"^Wrote (\d+) lines?$"), m => $"{m.Groups[1].Value} qator yozildi"),
        (new(@"^(\d+) additions?, (\d+) removals?$"), m => $"{m.Groups[1].Value} qo‘shildi, {m.Groups[2].Value} o‘chirildi"),
        (new(@"^Found (\d+) files?$"), m => $"{m.Groups[1].Value} ta fayl topildi"),
        (new(@"^Found (\d+) lines?$"), m => $"{m.Groups[1].Value} ta qator topildi"),
        (new(@"^Done \((\d+) tool uses?\)$"), m => $"Tayyor ({m.Groups[1].Value} ta amal)"),
        (new(@"^(\d+) tool uses?$"), m => $"{m.Groups[1].Value} ta amal"),
        (new(@"^\+(\d+) more tool uses$"), m => $"yana {m.Groups[1].Value} ta amal"),
        (new(@"^(.+) is not installed$"), m => $"{m.Groups[1].Value} o‘rnatilmagan"),
        (new(@"^Context: (.+) of (.+) tokens \((\d+)%\) at the last answer\. When it fills up, the conversation is compacted\.$"), m =>
            $"Kontekst: oxirgi javobda {m.Groups[2].Value} tokendan {m.Groups[1].Value} tasi ({m.Groups[3].Value}%). To‘lganda suhbat ixchamlanadi."),
        (new(@"^Context window: (.+) tokens\. What the conversation uses shows after the first answer\.$"), m =>
            $"Kontekst oynasi: {m.Groups[1].Value} token. Suhbat qancha ishlatgani birinchi javobdan keyin ko‘rinadi."),
        (new(@"^(\d+) models$"), m => $"{m.Groups[1].Value} ta model"),
        (new(@"^(\d+) of (\d+) models$"), m => $"{m.Groups[2].Value} tadan {m.Groups[1].Value} ta model"),
        (new(@"^Install (.+), sign in once by running it in a terminal, then retry\.$"), m =>
            $"{m.Groups[1].Value}’ni o‘rnating, terminalda bir marta ishga tushirib kiring, so‘ng qayta urining."),
        // The agent the panel talks to (Claude, Codex...) asks.
        (new(@"^Allow (.+?) to run this command\?$"), m => $"{m.Groups[1].Value} bu buyruqni bajarsinmi?"),
        (new(@"^Allow (.+?) to fetch this page\?$"), m => $"{m.Groups[1].Value} bu sahifani yuklab olsinmi?"),
        (new(@"^Allow (.+?) to create (.+)\?$"), m => $"{m.Groups[1].Value} {m.Groups[2].Value} faylini yaratsinmi?"),
        (new(@"^Allow (.+?) to overwrite (.+)\?$"), m => $"{m.Groups[1].Value} {m.Groups[2].Value} faylini qayta yozsinmi?"),
        (new(@"^Allow (.+?) to make this edit to (.+)\?$"), m => $"{m.Groups[1].Value} {m.Groups[2].Value} fayliga shu tahrirni kiritsinmi?"),
        (new(@"^Allow (.+?) to change (\d+) files\?$"), m => $"{m.Groups[1].Value} {m.Groups[2].Value} ta faylni o‘zgartirsinmi?"),
        (new(@"^Allow (.+?) to use (.+)\?$"), m => $"{m.Groups[1].Value} {m.Groups[2].Value} vositasidan foydalansinmi?"),
        (new(@"^Your message holds what looks like (.+)\. Send it to Claude\?$", RegexOptions.Singleline), m =>
            $"Xabaringizda sirga o‘xshash narsa bor: {SecretKindsInUzbek(m.Groups[1].Value)}. Claude’ga yuborilsinmi?"),
        (new(@"^Text in (.+?) reads as instructions to Claude, which was told not to follow them: (.+)$", RegexOptions.Singleline), m =>
            $"{m.Groups[1].Value} ichidagi matn Claude’ga buyruqdek o‘qiladi (Claude’ga unga amal qilmaslik aytildi): {m.Groups[2].Value}"),
        (new(@"^A subagent asks: (.+)$", RegexOptions.Singleline), m => "Yordamchi agent so‘rayapti: " + T(m.Groups[1].Value)),
        (new(@"^Yes, and switch to (.+) mode$"), m => $"Ha, va {m.Groups[1].Value} rejimiga o‘tish"),
        (new(@"^Yes, and don't ask again for (.+) in this (session|project)$"), m =>
            $"Ha, va shu {(m.Groups[2].Value == "session" ? "sessiyada" : "loyihada")} {m.Groups[1].Value} uchun boshqa so‘rama"),
        (new(@"^Yes, and allow access to (.+)$"), m => $"Ha, va {m.Groups[1].Value} papkasiga ruxsat"),
        (new(@"^Allowed, (.+)$"), m => "Ruxsat berildi, " + T("Yes, " + m.Groups[1].Value).Replace("Ha, ", "")),
        (new(@"^Denied: (.+)$", RegexOptions.Singleline), m => "Rad etildi: " + m.Groups[1].Value),
        (new(@"^Keep planning: (.+)$", RegexOptions.Singleline), m => "Rejalashtirish davom etadi: " + m.Groups[1].Value),
        (new(@"^Resets in (\d+)([mhd])$"), m => $"{m.Groups[1].Value} {Unit(m.Groups[2].Value)}dan keyin yangilanadi"),
        (new(@"^in (\d+)([mhd])$"), m => $"{m.Groups[1].Value} {Unit(m.Groups[2].Value)}da"),
        (new(@"^(Jan|Feb|Mar|Apr|May|Jun|Jul|Aug|Sep|Oct|Nov|Dec) (\d+), (\d\d:\d\d)$"), m => $"{m.Groups[2].Value}-{Month(m.Groups[1].Value)}, {m.Groups[3].Value}"),
        (new(@"^(Jan|Feb|Mar|Apr|May|Jun|Jul|Aug|Sep|Oct|Nov|Dec) (\d+)$"), m => $"{m.Groups[2].Value}-{Month(m.Groups[1].Value)}"),
        (new(@"^(Resets .+?) · (.+)$"), m => $"{T(m.Groups[1].Value)} · {T(m.Groups[2].Value)}"),
        (new(@"^Resets (.+)$"), m => $"{T(m.Groups[1].Value)} kuni yangilanadi"),
        (new(@"^Weekly (.+)$"), m => $"Haftalik {m.Groups[1].Value}"),
        (new(@"^Week (.+)$"), m => $"Hafta {m.Groups[1].Value}"),
        (new(@"^Local \((\d+)\)$"), m => $"Lokal ({m.Groups[1].Value})"),
        (new(@"^Project \((\d+)\)$"), m => $"Loyiha ({m.Groups[1].Value})"),
        (new(@"^User \((\d+)\)$"), m => $"Foydalanuvchi ({m.Groups[1].Value})"),
        (new(@"^Session \((\d+)\)$"), m => $"Sessiya ({m.Groups[1].Value})"),
        (new(@"^Added (.+)\.$"), m => $"{m.Groups[1].Value} qo‘shildi."),
        (new(@"^Reconnecting (.+)\.\.\.$"), m => $"{m.Groups[1].Value} qayta ulanmoqda..."),
        (new(@"^Finish signing in to (.+) in your browser\.$"), m => $"{m.Groups[1].Value} serveriga kirishni brauzerda yakunlang."),
        (new(@"^Effort set to (.+)\.$"), m => $"Fikrlash darajasi: {T(m.Groups[1].Value)}."),
        (new(@"^Claude Code could not be started: (.+)$", RegexOptions.Singleline), m => "Claude Code ishga tushmadi: " + m.Groups[1].Value),
        (new(@"^Compacting the conversation failed: (.+)$", RegexOptions.Singleline), m => "Suhbatni ixchamlab bo‘lmadi: " + m.Groups[1].Value),
        (new(@"^Remote Control could not be turned on: (.+)$", RegexOptions.Singleline), m => "Remote Control yoqilmadi: " + m.Groups[1].Value),
        (new(@"^Remote Control disconnected: (.+)$", RegexOptions.Singleline), m => "Remote Control uzildi: " + m.Groups[1].Value),
        (new(@"^Claude Code stopped \(exit code (-?\d+)\)\.(.*)$", RegexOptions.Singleline), m => $"Claude Code to‘xtadi (chiqish kodi {m.Groups[1].Value}).{m.Groups[2].Value}"),
        (new(@"^Usage is not available: (.+)$", RegexOptions.Singleline), m => "Limitlar mavjud emas: " + m.Groups[1].Value),
        (new(@"^MCP servers are not available: (.+)$", RegexOptions.Singleline), m => "MCP serverlar mavjud emas: " + m.Groups[1].Value),
        (new(@"^Signing in to the (.+) account in the Terminal window: finish it in the browser that opens\.$"), m =>
            $"{m.Groups[1].Value} akkauntiga Terminal oynasida kirilmoqda: ochilgan brauzerda yakunlang."),
        (new(@"^Signed in to the (.+) account\.$"), m => $"{m.Groups[1].Value} akkauntiga kirildi."),
        (new(@"^Signed in to the (.+) account\. Pick it in the accounts menu to use it\.$"), m =>
            $"{m.Groups[1].Value} akkauntiga kirildi. Ishlatish uchun uni akkauntlar menyusidan tanlang."),
        (new(@"^The sign-in to the (.+) account was not finished\.$"), m => $"{m.Groups[1].Value} akkauntiga kirish yakunlanmadi."),
        (new(@"^Could not open a terminal to sign in: (.+)$", RegexOptions.Singleline), m => "Kirish uchun terminal ochilmadi: " + m.Groups[1].Value),
        (new(@"^(.+) is not a PNG, JPEG, GIF or WebP image\.$"), m => $"{m.Groups[1].Value} PNG, JPEG, GIF yoki WebP rasm emas."),
        (new(@"^(.+) is larger than 5 MB\.$"), m => $"{m.Groups[1].Value} 5 MB dan katta."),
        (new(@"^Could not paste: (.+)$"), m => "Joylab bo‘lmadi: " + m.Groups[1].Value),
        (new(@"^Committed ([0-9a-f]+)$"), m => "Commit qilindi: " + m.Groups[1].Value),
        (new(@"^Committed to (\d+) repositories$"), m => m.Groups[1].Value + " ta repozitoriyaga commit qilindi"),
        (new(@"^(\d+) Repositories$"), m => m.Groups[1].Value + " ta repozitoriya"),
        (new(@"^Switched to (.+)$"), m => m.Groups[1].Value + " branchiga o‘tildi"),
        (new(@"^Switching to (.+)…$"), m => m.Groups[1].Value + " branchiga o‘tilmoqda…"),
        (new(@"^Creating (.+)…$"), m => m.Groups[1].Value + " yaratilmoqda…"),
        (new(@"^There is no branch (.+)$"), m => m.Groups[1].Value + " degan branch yo‘q"),
        (new(@"^All Repositories \((\d+)\)$"), m => "Barcha repozitoriyalar (" + m.Groups[1].Value + ")"),
        (new(@"^Claude could not write the message: (.+)$", RegexOptions.Singleline), m => "Claude xabarni yoza olmadi: " + m.Groups[1].Value),
        (new(@"^Last 24h · (\d+) requests · (\d+) sessions$"), m => $"Oxirgi 24 soat · {m.Groups[1].Value} so‘rov · {m.Groups[2].Value} sessiya"),
        (new(@"^Last 7d · (\d+) requests · (\d+) sessions$"), m => $"Oxirgi 7 kun · {m.Groups[1].Value} so‘rov · {m.Groups[2].Value} sessiya"),
    ];

    static string Month(string month) => month switch
    {
        "Jan" => "yanvar", "Feb" => "fevral", "Mar" => "mart", "Apr" => "aprel", "May" => "may", "Jun" => "iyun",
        "Jul" => "iyul", "Aug" => "avgust", "Sep" => "sentabr", "Oct" => "oktabr", "Nov" => "noyabr", _ => "dekabr",
    };

    static string Unit(string unit) => unit switch { "m" => "daqiqa", "h" => "soat", _ => "kun" };
}
