#nullable enable
using System.IO;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Serene.Desktop;

internal enum SecretLoadStatus
{
    Loaded,
    NotFound,
    Corrupted
}

internal sealed record SecretLoadResult(SecretLoadStatus Status, string? AiApiKey);

internal enum ApiKeySource
{
    None,
    Stored,
    Environment
}

internal sealed record ResolvedApiKey(string? Value, ApiKeySource Source, bool DecryptionFailed);

// Single reader/writer for %LOCALAPPDATA%\Serene\secrets.dat encrypted with Windows DPAPI
// (DataProtectionScope.CurrentUser). Plaintext is never written to disk, logs or exceptions.
// Preserves unknown JSON keys so U4 can store MCP secrets in the same encrypted file.
internal sealed class SecretsStore
{
    public const string FileName = "secrets.dat";
    private const string AiApiKeyProperty = "aiApiKey";

    private static readonly UTF8Encoding Utf8NoBomStrict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private readonly string secretsPath;
    private readonly object fileGate = new();

    public SecretsStore(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
            throw new ArgumentException("Directory is required.", nameof(directory));
        secretsPath = Path.Combine(directory, FileName);
    }

    public string SecretsPath => secretsPath;

    public SecretLoadResult LoadAiApiKey(Action<string>? log = null)
    {
        lock (fileGate)
        {
            if (!File.Exists(secretsPath))
                return new SecretLoadResult(SecretLoadStatus.NotFound, null);

            JObject? root = TryReadDecryptedObject(log);
            if (root is null)
                return new SecretLoadResult(SecretLoadStatus.Corrupted, null);

            if (root.TryGetValue(AiApiKeyProperty, StringComparison.Ordinal, out JToken? token) &&
                token.Type == JTokenType.String)
            {
                string? raw = (string?)token;
                string? trimmed = string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();
                return new SecretLoadResult(SecretLoadStatus.Loaded, trimmed);
            }

            return new SecretLoadResult(SecretLoadStatus.Loaded, null);
        }
    }

    // Priority (U2 §2): stored key -> SERENE_GEMINI_API_KEY (Gemini only).
    public ResolvedApiKey ResolveApiKey(string providerId, Action<string>? log = null)
    {
        SecretLoadResult stored = LoadAiApiKey(log);
        bool decryptionFailed = stored.Status == SecretLoadStatus.Corrupted;
        if (stored.Status == SecretLoadStatus.Loaded && !string.IsNullOrWhiteSpace(stored.AiApiKey))
        {
            return new ResolvedApiKey(stored.AiApiKey, ApiKeySource.Stored, DecryptionFailed: false);
        }

        if (string.Equals(AiProviderIds.Normalize(providerId), AiProviderIds.Gemini, StringComparison.Ordinal))
        {
            string? envKey = Environment.GetEnvironmentVariable(GeminiModelProvider.ApiKeyEnvironmentVariable);
            if (!string.IsNullOrWhiteSpace(envKey))
            {
                return new ResolvedApiKey(envKey.Trim(), ApiKeySource.Environment, DecryptionFailed: decryptionFailed);
            }
        }

        return new ResolvedApiKey(null, ApiKeySource.None, DecryptionFailed: decryptionFailed);
    }

    public void SaveAiApiKey(string? apiKey, Action<string>? log = null)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("DPAPI secret storage requires Windows.");

        lock (fileGate)
        {
            JObject root = File.Exists(secretsPath)
                ? (TryReadDecryptedObject(log) ?? new JObject())
                : new JObject();

            string? trimmed = string.IsNullOrWhiteSpace(apiKey) ? null : apiKey.Trim();
            if (trimmed is null)
            {
                root.Remove(AiApiKeyProperty);
            }
            else
            {
                root[AiApiKeyProperty] = trimmed;
            }

            if (root.Count == 0)
            {
                if (File.Exists(secretsPath))
                {
                    File.Delete(secretsPath);
                }
                return;
            }

            byte[] plainBytes = Utf8NoBomStrict.GetBytes(root.ToString(Formatting.None));
            try
            {
                byte[] protectedBytes = ProtectWindows(plainBytes);
                Serene.Shared.AtomicFile.WriteBytes(secretsPath, protectedBytes, backup: false);
            }
            finally
            {
                Array.Clear(plainBytes, 0, plainBytes.Length);
            }
        }
    }

    private JObject? TryReadDecryptedObject(Action<string>? log)
    {
        if (!OperatingSystem.IsWindows())
        {
            log?.Invoke("SecretsStore requires Windows DPAPI; ignoring secrets.dat.");
            return null;
        }

        byte[]? plainBytes = null;
        try
        {
            byte[] cipherBytes = File.ReadAllBytes(secretsPath);
            if (cipherBytes.Length == 0)
            {
                log?.Invoke("SecretsStore secrets.dat is empty.");
                return null;
            }

            plainBytes = UnprotectWindows(cipherBytes);
            string json = Utf8NoBomStrict.GetString(plainBytes);
            var token = JToken.Parse(json);
            if (token is JObject obj)
                return obj;

            log?.Invoke("SecretsStore decrypted payload is not a JSON object.");
            return null;
        }
        catch (Exception ex) when (
            ex is CryptographicException or IOException or UnauthorizedAccessException or
                JsonException or DecoderFallbackException or PlatformNotSupportedException)
        {
            log?.Invoke($"SecretsStore failed to read secrets.dat ({ex.GetType().Name}).");
            return null;
        }
        finally
        {
            if (plainBytes is not null)
                Array.Clear(plainBytes, 0, plainBytes.Length);
        }
    }

    [SupportedOSPlatform("windows")]
    private static byte[] ProtectWindows(byte[] plainBytes) =>
        ProtectedData.Protect(plainBytes, optionalEntropy: null, DataProtectionScope.CurrentUser);

    [SupportedOSPlatform("windows")]
    private static byte[] UnprotectWindows(byte[] cipherBytes) =>
        ProtectedData.Unprotect(cipherBytes, optionalEntropy: null, DataProtectionScope.CurrentUser);
}
