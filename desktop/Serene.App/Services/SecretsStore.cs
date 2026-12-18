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
    private const string McpEnvPrefix = "mcpEnv.";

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
            JObject root = ReadRootForWriteLocked(log);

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

    public static string BuildMcpEnvKey(string serverId, string envName) =>
        $"{McpEnvPrefix}{serverId}.{envName}";

    // Loads DPAPI-encrypted MCP server environment variable values (mcpEnv.<id>.<name>).
    // Values are returned only in memory and never logged.
    public SecretLoadStatus TryLoadMcpEnvValues(
        string serverId,
        IEnumerable<string>? envNames,
        out Dictionary<string, string> values,
        Action<string>? log = null)
    {
        values = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(serverId))
            return SecretLoadStatus.NotFound;

        lock (fileGate)
        {
            if (!File.Exists(secretsPath))
                return SecretLoadStatus.NotFound;

            JObject? root = TryReadDecryptedObject(log);
            if (root is null)
                return SecretLoadStatus.Corrupted;

            if (envNames is not null)
            {
                foreach (string envName in envNames)
                {
                    string trimmedName = (envName ?? string.Empty).Trim();
                    if (string.IsNullOrEmpty(trimmedName)) continue;

                    string propKey = BuildMcpEnvKey(serverId, trimmedName);
                    if (root.TryGetValue(propKey, StringComparison.Ordinal, out JToken? token) &&
                        token.Type == JTokenType.String)
                    {
                        string? value = (string?)token;
                        if (value is not null)
                            values[trimmedName] = value;
                    }
                }
            }

            return SecretLoadStatus.Loaded;
        }
    }

    public bool HasMcpEnvSecret(string serverId, string envName, Action<string>? log = null)
    {
        if (string.IsNullOrWhiteSpace(serverId) || string.IsNullOrWhiteSpace(envName))
            return false;

        lock (fileGate)
        {
            if (!File.Exists(secretsPath))
                return false;

            JObject? root = TryReadDecryptedObject(log);
            if (root is null)
                return false;

            string propKey = BuildMcpEnvKey(serverId, envName.Trim());
            return root.TryGetValue(propKey, StringComparison.Ordinal, out JToken? token) &&
                token.Type == JTokenType.String &&
                !string.IsNullOrEmpty((string?)token);
        }
    }

    // Saves/updates mcpEnv.<serverId>.<envName> entries while preserving aiApiKey and other servers' secrets.
    // If keepEnvNames is specified, removes any mcpEnv.<serverId>.* entries not present in keepEnvNames.
    public void SaveMcpEnvValues(
        string serverId,
        IReadOnlyDictionary<string, string?>? updates,
        IReadOnlyCollection<string>? keepEnvNames = null,
        Action<string>? log = null)
    {
        if (string.IsNullOrWhiteSpace(serverId))
            throw new ArgumentException("Server ID is required.", nameof(serverId));
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("DPAPI secret storage requires Windows.");

        lock (fileGate)
        {
            JObject root = ReadRootForWriteLocked(log);

            string serverPrefix = $"{McpEnvPrefix}{serverId}.";
            if (keepEnvNames is not null)
            {
                var keepSet = new HashSet<string>(
                    keepEnvNames.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()),
                    StringComparer.Ordinal);
                foreach (string propName in root.Properties().Select(p => p.Name).ToList())
                {
                    if (!propName.StartsWith(serverPrefix, StringComparison.Ordinal))
                        continue;
                    string envName = propName[serverPrefix.Length..];
                    if (!keepSet.Contains(envName))
                        root.Remove(propName);
                }
            }

            if (updates is not null)
            {
                foreach (KeyValuePair<string, string?> kv in updates)
                {
                    string envName = (kv.Key ?? string.Empty).Trim();
                    if (string.IsNullOrEmpty(envName)) continue;
                    string propKey = BuildMcpEnvKey(serverId, envName);
                    if (string.IsNullOrEmpty(kv.Value))
                    {
                        root.Remove(propKey);
                    }
                    else
                    {
                        root[propKey] = kv.Value;
                    }
                }
            }

            WriteRootLocked(root);
        }
    }

    // Removes all stored mcpEnv.<serverId>.* secrets when an MCP server is deleted.
    public void DeleteMcpServerSecrets(string serverId, Action<string>? log = null)
    {
        if (string.IsNullOrWhiteSpace(serverId))
            return;

        lock (fileGate)
        {
            if (!File.Exists(secretsPath))
                return;

            JObject? root = TryReadDecryptedObject(log, rethrowIoErrors: true);
            if (root is null)
                return;

            string serverPrefix = $"{McpEnvPrefix}{serverId}.";
            bool changed = false;
            foreach (string propName in root.Properties().Select(p => p.Name).ToList())
            {
                if (propName.StartsWith(serverPrefix, StringComparison.Ordinal))
                {
                    root.Remove(propName);
                    changed = true;
                }
            }

            if (changed)
                WriteRootLocked(root);
        }
    }

    // Returns all stored non-empty secret values in memory strictly for log/UI redaction.
    public IReadOnlyList<string> GetAllSecretValuesForRedaction(Action<string>? log = null)
    {
        lock (fileGate)
        {
            if (!File.Exists(secretsPath))
                return Array.Empty<string>();

            JObject? root = TryReadDecryptedObject(log);
            if (root is null)
                return Array.Empty<string>();

            var results = new List<string>();
            foreach (JProperty prop in root.Properties())
            {
                if (prop.Value.Type == JTokenType.String)
                {
                    string? val = (string?)prop.Value;
                    if (!string.IsNullOrWhiteSpace(val))
                        results.Add(val);
                }
            }
            return results;
        }
    }

    private void WriteRootLocked(JObject root)
    {
        if (root.Count == 0)
        {
            if (File.Exists(secretsPath))
            {
                File.Delete(secretsPath);
            }
            return;
        }

        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("DPAPI secret storage requires Windows.");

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

    private JObject ReadRootForWriteLocked(Action<string>? log)
    {
        if (!File.Exists(secretsPath))
            return new JObject();
        return TryReadDecryptedObject(log, rethrowIoErrors: true) ?? new JObject();
    }

    private JObject? TryReadDecryptedObject(Action<string>? log, bool rethrowIoErrors = false)
    {
        if (!OperatingSystem.IsWindows())
        {
            log?.Invoke("SecretsStore requires Windows DPAPI; ignoring secrets.dat.");
            return null;
        }

        byte[]? plainBytes = null;
        try
        {
            byte[] cipherBytes = ReadAllBytesWithRetry(secretsPath);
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
        catch (Exception ex) when (rethrowIoErrors && ex is IOException or UnauthorizedAccessException)
        {
            throw;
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

    private static byte[] ReadAllBytesWithRetry(string path)
    {
        const int maxAttempts = 5;
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var ms = new MemoryStream();
                stream.CopyTo(ms);
                return ms.ToArray();
            }
            catch (IOException) when (attempt < maxAttempts && File.Exists(path))
            {
                Thread.Sleep(40);
            }
        }
    }

    [SupportedOSPlatform("windows")]
    private static byte[] ProtectWindows(byte[] plainBytes) =>
        ProtectedData.Protect(plainBytes, optionalEntropy: null, DataProtectionScope.CurrentUser);

    [SupportedOSPlatform("windows")]
    private static byte[] UnprotectWindows(byte[] cipherBytes) =>
        ProtectedData.Unprotect(cipherBytes, optionalEntropy: null, DataProtectionScope.CurrentUser);
}
