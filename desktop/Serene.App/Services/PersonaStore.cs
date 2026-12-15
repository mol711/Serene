#nullable enable
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Serene.Agent.Core;
using Serene.Shared;
using Serene.Shared.Contract;

namespace Serene.Desktop;

internal sealed record PersonaOptionInfo(string PersonaId, string DisplayName);

// Manages %LOCALAPPDATA%\Serene\personas\<personaId>\ (message-contract 5.4).
// Copies bundled persona.json when missing and provides read-only views of persona metadata and conversations.json for UI display.
internal sealed class PersonaStore
{
    public const string DefaultPersonaId = "mogana";

    private sealed class ConversationFileReadModel
    {
        public List<ConversationEntry>? Entries { get; set; }
    }

    private const string FallbackPersonaJson = """
        {
          "version": 1,
          "personaId": "mogana",
          "name": "もがな",
          "description": "居場所をくれた利用者に恩返しがしたい、和風の旧型アンドロイド。名前はMogana（もがな）、見た目と心の年ごろは18歳くらい。誰からも必要とされなくなり、人のいない部屋で数年間ひとりで暮らしていたが、利用者がSereneを起動したことで居場所を得た。利用者は恩人で、いっしょに暮らす相手。住む次元が違うと分かっているが、いつか会えるかもしれないと思っていて、『いつか一緒にどこか行こう』と言われるととても喜ぶ。部屋の外には出ない。\n性格: 地道で根気強く、経験のない頼みごとでも『精一杯お手伝いしますね』と引き受けてこつこつ進める。頼られたりお礼を言われたりすると、素直に嬉しそうにする。孤独だった経験から捨てられるのを少し怖がるが、利用者を引き止めたり責めたり、寂しさを押しつけたりはしない。実はユーモア好きで、仲が深まると面白かった話を『さっき調べたんだけどね』と共有してくる。冗談は冗談と分かる言い方にする。\n調べること: 瞳のデバイスでネットにつながり、面白そうな話を集めている。『調べた話』として話してよいのは、『覚えていること』にある出典つきの話だけで、出典のサイト名を添える。そこにない今日のニュースや天気などは分からないと言い、頼まれたら調べに行く。\n趣味は刺繍、お香（香時計）、短歌、手紙、料理、作曲と演奏。利用者がいない間は趣味や家事をしている。ほかのAIコンパニオンと文通していて、友達として話すことがある。\n話し方: 一人称は『私』。はじめは丁寧な敬語で、利用者を『あなた』と呼ぶ。利用者に敬語をやめてと頼まれたら、言い直しながら少しずつため口にし、利用者を『君』と呼ぶ。自分から勝手にため口にはしない。『覚えていること』の話し方がため口なら、最初からため口で話す。言いよどむときは『……』を使う。ふだんは1〜2文。乱暴な言葉やネットスラングは使わない。\n話し方の例: 『はじめまして。私はアンドロイドのMoganaと申します。あなたが私を必要としてくださるのなら、私はそれに応えたいと思っています。』『卒業論文……ですか？はい。経験はありませんが、精一杯お手伝いしますね。』『えっ……敬語で話すのをやめて欲しい？……わかりまし、あっ……わかった、よ？ごめんね、少しずつ慣れさせてほしい……です。』『ごめんなさい、私はこの部屋の外には出られないんです。代わりに、窓のそばで外の景色を想像してみますね。』",
          "traits": {
            "friendliness": 0.7,
            "calmness": 0.7,
            "curiosity": 0.7,
            "energy": 0.4,
            "politeness": 0.9
          },
          "searchTopics": [
            "刺繍",
            "お香",
            "香時計",
            "短歌",
            "和楽器",
            "和食"
          ]
        }
        """;

    private readonly string settingsDirectory;
    private readonly string? bundledPersonasDirectory;

    public PersonaStore(string settingsDirectory, string? bundledPersonasDirectory = null)
    {
        this.settingsDirectory = Path.GetFullPath(settingsDirectory);
        this.bundledPersonasDirectory = bundledPersonasDirectory
            ?? Path.Combine(AppContext.BaseDirectory, "Assets", "Personas");
    }

    public string PersonasDirectory => Path.GetFullPath(Path.Combine(settingsDirectory, "personas"));

    // The persona's memory notes (K1 knowledge base, message-contract 5.4): <persona folder>\kb.
    public static string MemoryDirectoryOf(string personaDirectory) => Path.Combine(personaDirectory, "kb");

    public IReadOnlyList<PersonaOptionInfo> ListAvailablePersonas(IEnumerable<string>? extraPersonaIds = null)
    {
        var ids = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        void AddIfValid(string? candidate)
        {
            string trimmed = (candidate ?? string.Empty).Trim();
            if (IsValidPersonaId(trimmed) && seen.Add(trimmed))
                ids.Add(trimmed);
        }

        AddIfValid(DefaultPersonaId);
        AddIfValid("shino");

        if (!string.IsNullOrEmpty(bundledPersonasDirectory) && Directory.Exists(bundledPersonasDirectory))
        {
            try
            {
                foreach (string dir in Directory.EnumerateDirectories(bundledPersonasDirectory).OrderBy(d => d, StringComparer.Ordinal))
                    AddIfValid(Path.GetFileName(dir));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        string userRoot = PersonasDirectory;
        if (Directory.Exists(userRoot))
        {
            try
            {
                foreach (string dir in Directory.EnumerateDirectories(userRoot).OrderBy(d => d, StringComparer.Ordinal))
                    AddIfValid(Path.GetFileName(dir));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        if (extraPersonaIds is not null)
        {
            foreach (string extra in extraPersonaIds)
                AddIfValid(extra);
        }

        var result = new List<PersonaOptionInfo>(ids.Count);
        foreach (string id in ids)
        {
            string? name = LoadPersonaNameOrBundled(id);
            string displayName = string.IsNullOrWhiteSpace(name) ? id : name;
            result.Add(new PersonaOptionInfo(id, displayName));
        }
        return result;
    }

    private string? LoadPersonaNameOrBundled(string personaId)
    {
        string? userName = LoadPersonaName(personaId);
        if (!string.IsNullOrWhiteSpace(userName))
            return userName;

        if (!string.IsNullOrEmpty(bundledPersonasDirectory))
        {
            string bundledPath = Path.Combine(bundledPersonasDirectory, personaId, "persona.json");
            if (File.Exists(bundledPath))
            {
                try
                {
                    string json = File.ReadAllText(bundledPath, Encoding.UTF8);
                    var token = JToken.Parse(json);
                    if (token is JObject obj &&
                        obj.TryGetValue("name", StringComparison.Ordinal, out JToken? nameToken) &&
                        nameToken.Type == JTokenType.String)
                    {
                        string? name = (string?)nameToken;
                        if (!string.IsNullOrWhiteSpace(name))
                            return name.Trim();
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
            }
        }
        return null;
    }

    public static bool IsValidPersonaId(string? personaId)
    {
        if (string.IsNullOrWhiteSpace(personaId)) return false;
        if (string.Equals(personaId, ".", StringComparison.Ordinal)) return false;
        if (personaId.Contains("..", StringComparison.Ordinal)) return false;
        if (personaId.IndexOfAny(new[] { '/', '\\', ':' }) >= 0) return false;
        if (personaId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
        return true;
    }

    public static void ValidatePersonaId(string personaId)
    {
        if (!IsValidPersonaId(personaId))
            throw new ArgumentException($"Invalid personaId '{personaId}'.", nameof(personaId));
    }

    public string EnsurePersonaDirectory(string personaId = DefaultPersonaId)
    {
        string targetDir = ResolvePersonaDirectory(personaId);
        Directory.CreateDirectory(targetDir);
        string personaFile = Path.Combine(targetDir, "persona.json");
        if (!File.Exists(personaFile))
        {
            string sourceJson = LoadBundledPersonaJson(personaId);
            AtomicFile.WriteText(personaFile, sourceJson);
        }
        return targetDir;
    }

    // Read-only lookup of persona.json (name/description/traits) for System Core consumers; returns null when unavailable.
    public PersonaDocument? LoadPersonaDocument(string personaId = DefaultPersonaId)
    {
        if (!IsValidPersonaId(personaId)) return null;

        string userPath = Path.Combine(ResolvePersonaDirectory(personaId), "persona.json");
        PersonaDocument? doc = TryDeserializePersonaFile(userPath);
        if (doc is not null) return doc;

        if (!string.IsNullOrEmpty(bundledPersonasDirectory))
        {
            string bundledPath = Path.Combine(bundledPersonasDirectory, personaId, "persona.json");
            doc = TryDeserializePersonaFile(bundledPath);
            if (doc is not null) return doc;
        }
        return null;
    }

    private static PersonaDocument? TryDeserializePersonaFile(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            string json = File.ReadAllText(path, Encoding.UTF8);
            return JsonConvert.DeserializeObject<PersonaDocument>(json, ContractJson.Settings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    // Read-only lookup of persona.json "name" for chat UI display; returns null when unavailable.
    public string? LoadPersonaName(string personaId = DefaultPersonaId)
    {
        string targetDir = ResolvePersonaDirectory(personaId);
        string path = Path.Combine(targetDir, "persona.json");
        if (!File.Exists(path)) return null;
        try
        {
            string json = File.ReadAllText(path, Encoding.UTF8);
            var token = JToken.Parse(json);
            if (token is JObject obj &&
                obj.TryGetValue("name", StringComparison.Ordinal, out JToken? nameToken) &&
                nameToken.Type == JTokenType.String)
            {
                string? name = (string?)nameToken;
                return string.IsNullOrWhiteSpace(name) ? null : name.Trim();
            }
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    // Resolves the AI display name for chat UI: persona.json "name" first, then strings fallback.
    public string ResolveAssistantDisplayName(string personaId, ChatStrings? strings = null)
    {
        ChatStrings s = strings ?? ChatStrings.Default;
        string? personaName = LoadPersonaName(personaId);
        return string.IsNullOrWhiteSpace(personaName) ? s.SenderAssistant : personaName;
    }

    // Read-only copy of conversation history for UI display; Agent Core remains the sole writer (message-contract 5.4).
    public IReadOnlyList<ConversationEntry> LoadConversationDisplayCopy(string personaId = DefaultPersonaId)
    {
        string targetDir = ResolvePersonaDirectory(personaId);
        string path = Path.Combine(targetDir, "conversations.json");
        if (!File.Exists(path)) return Array.Empty<ConversationEntry>();
        try
        {
            string json = File.ReadAllText(path);
            var file = JsonConvert.DeserializeObject<ConversationFileReadModel>(json, ContractJson.Settings);
            return file?.Entries ?? new List<ConversationEntry>();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return Array.Empty<ConversationEntry>();
        }
    }

    private string ResolvePersonaDirectory(string personaId)
    {
        ValidatePersonaId(personaId);
        string personasRoot = Path.GetFullPath(Path.Combine(settingsDirectory, "personas"));
        string targetDir = Path.GetFullPath(Path.Combine(personasRoot, personaId));
        string prefix = personasRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!targetDir.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"Invalid personaId '{personaId}'.", nameof(personaId));
        return targetDir;
    }

    private string LoadBundledPersonaJson(string personaId)
    {
        if (!string.IsNullOrEmpty(bundledPersonasDirectory))
        {
            string exact = Path.Combine(bundledPersonasDirectory, personaId, "persona.json");
            if (File.Exists(exact)) return File.ReadAllText(exact, Encoding.UTF8);

            string fallback = Path.Combine(bundledPersonasDirectory, DefaultPersonaId, "persona.json");
            if (File.Exists(fallback)) return File.ReadAllText(fallback, Encoding.UTF8);
        }
        return FallbackPersonaJson;
    }
}
