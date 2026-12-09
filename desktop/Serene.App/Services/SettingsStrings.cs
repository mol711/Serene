#nullable enable
using System.Globalization;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Serene.Desktop;

// Holds all user-facing Settings window strings loaded from Strings/Settings.ja.json.
// Missing or broken entries safely fall back to built-in defaults so UI rendering never crashes.
internal sealed record SettingsStrings
{
    public const string DefaultRelativePath = "Strings/Settings.ja.json";

    public static SettingsStrings Default { get; } = new();

    public string WindowTitle { get; init; } = "Serene の設定";
    public string NavStatus { get; init; } = "状態";
    public string NavAiConnection { get; init; } = "AI の接続";
    public string NavModelsPersonas { get; init; } = "モデルと人格";
    public string NavMcpServers { get; init; } = "MCP サーバー";
    public string NavDeveloper { get; init; } = "開発者向け";
    public string ComingSoonMessage { get; init; } = "準備中";

    public string StatusSectionTitle { get; init; } = "状態";
    public string StatusAgentLabel { get; init; } = "AI 処理（Agent）";
    public string StatusUnityLabel { get; init; } = "3D 表示（Unity）";
    public string StatusAiConnectionLabel { get; init; } = "AI の接続先";
    public string StatusMcpServersLabel { get; init; } = "MCP サーバー";
    public string StatusPersonaModelLabel { get; init; } = "いまの人格・モデル";
    public string StatusLastErrorLabel { get; init; } = "直近のエラー";

    public string StatusAgentConnected { get; init; } = "接続中";
    public string StatusAgentStarting { get; init; } = "起動中";
    public string StatusAgentReconnecting { get; init; } = "再起動中";
    public string StatusAgentStopped { get; init; } = "停止";
    public string StatusAgentFailed { get; init; } = "停止（起動失敗）";
    public string StatusAgentVersionMismatch { get; init; } = "版不一致";

    public string StatusUnityConnected { get; init; } = "接続中";
    public string StatusUnityConnectedWithVersion { get; init; } = "接続中・{version}";
    public string StatusUnityStopped { get; init; } = "停止";

    public string StatusAiProviderGemini { get; init; } = "Gemini";
    public string StatusAiConnectionTemplate { get; init; } = "{provider} / {model}";
    public string StatusAiConnectionErrorTemplate { get; init; } = "{provider} / {model}（最後の生成に失敗）";

    public string StatusMcpNotConfigured { get; init; } = "MCP は未設定";
    public string StatusMcpCountTemplate { get; init; } = "{total} 件中 {running} 件起動中";

    public string StatusPersonaModelTemplate { get; init; } = "{persona} / {model}";
    public string StatusModelUnavailable { get; init; } = "未接続";
    public string ModelDisplayNameMogana { get; init; } = "もがな";
    public string ModelDisplayNameSendagayaShino { get; init; } = "千駄ヶ谷 篠";

    public string StatusLastErrorNone { get; init; } = "なし";
    public string StatusLastErrorTemplate { get; init; } = "{time} {message}";

    public string OpenLogFolderButton { get; init; } = "ログのフォルダーを開く";
    public string RestartAgentButton { get; init; } = "AI 処理を再起動";

    public string ErrorAgentDisconnected { get; init; } = "AI 処理が切断されました。";
    public string ErrorAgentFailed { get; init; } = "AI 処理を起動できません。";
    public string ErrorAgentVersionMismatch { get; init; } = "AI 処理の版が合いません。";
    public string ErrorUnityDisconnected { get; init; } = "3D 表示との接続が切れました。";
    public string ErrorUnityVersionMismatch { get; init; } = "3D 表示の版が合いません。";
    public string ErrorRendererStartFailed { get; init; } = "3D 表示を起動できませんでした。";
    public string ErrorRendererExitedTemplate { get; init; } = "3D 表示が異常終了しました（終了コード {exitCode}）。";
    public string ErrorOpenFolderFailed { get; init; } = "フォルダーを開けませんでした。";

    public string DevSectionTitle { get; init; } = "開発者向け";
    public string DevRendererGroupTitle { get; init; } = "3D 表示";
    public string DevExpressionGroupTitle { get; init; } = "表情のテスト";
    public string DevWallpaperGroupTitle { get; init; } = "壁紙（Lively）";
    public string DevImageGroupTitle { get; init; } = "表示画像";
    public string DevFolderGroupTitle { get; init; } = "設定フォルダー";
    public string DevStartRendererButton { get; init; } = "3Dを起動";
    public string DevStopRendererButton { get; init; } = "3Dを終了";
    public string DevSmileButton { get; init; } = "笑顔にする";
    public string DevResetSmileButton { get; init; } = "笑顔を解除";
    public string DevApplyWallpaperButton { get; init; } = "壁紙を適用";
    public string DevCloseWallpaperButton { get; init; } = "壁紙を解除";
    public string DevChooseImageButton { get; init; } = "画像を選ぶ";
    public string DevOpenSettingsFolderButton { get; init; } = "設定のフォルダーを開く";

    public string DevRendererStopped { get; init; } = "3Dは停止中";
    public string DevRendererRunning { get; init; } = "3Dプロセスが実行中";
    public string DevRendererExitedTemplate { get; init; } = "3Dが終了しました（終了コード {exitCode}）";
    public string DevRendererStartFailed { get; init; } = "3Dを起動できませんでした";
    public string DevRendererStartFailedDialogTemplate { get; init; } = "3Dを起動できませんでした。\n{detail}";
    public string DevRendererStopWaiting { get; init; } = "3Dの終了を待っています";
    public string DevRendererCheckWindow { get; init; } = "Unityのウィンドウを確認してください";
    public string DevRendererStopRequestFailed { get; init; } = "3Dに終了を要求できませんでした";
    public string DevRendererFileDialogTitle { get; init; } = "Unityでビルドした描画アプリを選ぶ";
    public string DevRendererFileDialogFilter { get; init; } = "実行ファイル (*.exe)|*.exe";
    public string DevCloseBeforeExitMessage { get; init; } = "アプリを閉じる前に、3Dを終了してください。";

    public string DevUnityConnected { get; init; } = "Unityと接続中";
    public string DevUnityWaiting { get; init; } = "Unityの接続を待っています";
    public string DevExpressionSending { get; init; } = "Unityに送信中…";
    public string DevExpressionSmiled { get; init; } = "笑顔にしました";
    public string DevExpressionReset { get; init; } = "笑顔を解除しました";
    public string DevExpressionUnityUnavailable { get; init; } = "Unityが接続していません。3Dを起動してください";
    public string DevExpressionFailedTemplate { get; init; } = "Unityが実行しませんでした（{status} / {reason}）";
    public string DevExpressionTimeout { get; init; } = "Unityからの応答がタイムアウトしました";

    public string DevWallpaperStopRendererFirst { get; init; } = "先に通常ウィンドウの3Dを終了してください";
    public string DevWallpaperSending { get; init; } = "Livelyに指示を送っています…";

    public string DevImageDialogTitle { get; init; } = "表示する画像を選ぶ";
    public string DevImageDialogFilter { get; init; } = "画像ファイル (*.png;*.jpg;*.jpeg)|*.png;*.jpg;*.jpeg";
    public string DevImageLoadFailed { get; init; } = "画像を読み込めませんでした。";
    public string DevImageSaveFailed { get; init; } = "画像は表示できましたが、設定を保存できませんでした。";

    public string DevIntentResultTemplate { get; init; } = "Intent結果: {status}{reason}{seat}";

    public static SettingsStrings LoadDefault(string? baseDirectory = null, Action<string>? log = null)
    {
        string root = string.IsNullOrWhiteSpace(baseDirectory) ? AppContext.BaseDirectory : baseDirectory;
        string path = Path.Combine(root, "Strings", "Settings.ja.json");
        return LoadFromFile(path, log);
    }

    public static SettingsStrings LoadFromFile(string path, Action<string>? log = null)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            log?.Invoke($"Settings strings file not found; using defaults ({Path.GetFileName(path)}).");
            return Default;
        }

        try
        {
            string json = File.ReadAllText(path, Encoding.UTF8);
            return LoadFromJson(json, log);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log?.Invoke($"Could not read settings strings file; using defaults ({ex.GetType().Name}).");
            return Default;
        }
    }

    public static SettingsStrings LoadFromJson(string? json, Action<string>? log = null)
    {
        if (string.IsNullOrWhiteSpace(json)) return Default;

        try
        {
            var token = JToken.Parse(json);
            if (token is not JObject obj)
            {
                log?.Invoke("Settings strings JSON root is not an object; using defaults.");
                return Default;
            }

            return new SettingsStrings
            {
                WindowTitle = ReadString(obj, "windowTitle", Default.WindowTitle),
                NavStatus = ReadString(obj, "navStatus", Default.NavStatus),
                NavAiConnection = ReadString(obj, "navAiConnection", Default.NavAiConnection),
                NavModelsPersonas = ReadString(obj, "navModelsPersonas", Default.NavModelsPersonas),
                NavMcpServers = ReadString(obj, "navMcpServers", Default.NavMcpServers),
                NavDeveloper = ReadString(obj, "navDeveloper", Default.NavDeveloper),
                ComingSoonMessage = ReadString(obj, "comingSoonMessage", Default.ComingSoonMessage),

                StatusSectionTitle = ReadString(obj, "statusSectionTitle", Default.StatusSectionTitle),
                StatusAgentLabel = ReadString(obj, "statusAgentLabel", Default.StatusAgentLabel),
                StatusUnityLabel = ReadString(obj, "statusUnityLabel", Default.StatusUnityLabel),
                StatusAiConnectionLabel = ReadString(obj, "statusAiConnectionLabel", Default.StatusAiConnectionLabel),
                StatusMcpServersLabel = ReadString(obj, "statusMcpServersLabel", Default.StatusMcpServersLabel),
                StatusPersonaModelLabel = ReadString(obj, "statusPersonaModelLabel", Default.StatusPersonaModelLabel),
                StatusLastErrorLabel = ReadString(obj, "statusLastErrorLabel", Default.StatusLastErrorLabel),

                StatusAgentConnected = ReadString(obj, "statusAgentConnected", Default.StatusAgentConnected),
                StatusAgentStarting = ReadString(obj, "statusAgentStarting", Default.StatusAgentStarting),
                StatusAgentReconnecting = ReadString(obj, "statusAgentReconnecting", Default.StatusAgentReconnecting),
                StatusAgentStopped = ReadString(obj, "statusAgentStopped", Default.StatusAgentStopped),
                StatusAgentFailed = ReadString(obj, "statusAgentFailed", Default.StatusAgentFailed),
                StatusAgentVersionMismatch = ReadString(obj, "statusAgentVersionMismatch", Default.StatusAgentVersionMismatch),

                StatusUnityConnected = ReadString(obj, "statusUnityConnected", Default.StatusUnityConnected),
                StatusUnityConnectedWithVersion = ReadString(obj, "statusUnityConnectedWithVersion", Default.StatusUnityConnectedWithVersion),
                StatusUnityStopped = ReadString(obj, "statusUnityStopped", Default.StatusUnityStopped),

                StatusAiProviderGemini = ReadString(obj, "statusAiProviderGemini", Default.StatusAiProviderGemini),
                StatusAiConnectionTemplate = ReadString(obj, "statusAiConnectionTemplate", Default.StatusAiConnectionTemplate),
                StatusAiConnectionErrorTemplate = ReadString(obj, "statusAiConnectionErrorTemplate", Default.StatusAiConnectionErrorTemplate),

                StatusMcpNotConfigured = ReadString(obj, "statusMcpNotConfigured", Default.StatusMcpNotConfigured),
                StatusMcpCountTemplate = ReadString(obj, "statusMcpCountTemplate", Default.StatusMcpCountTemplate),

                StatusPersonaModelTemplate = ReadString(obj, "statusPersonaModelTemplate", Default.StatusPersonaModelTemplate),
                StatusModelUnavailable = ReadString(obj, "statusModelUnavailable", Default.StatusModelUnavailable),
                ModelDisplayNameMogana = ReadString(obj, "modelDisplayNameMogana", Default.ModelDisplayNameMogana),
                ModelDisplayNameSendagayaShino = ReadString(obj, "modelDisplayNameSendagayaShino", Default.ModelDisplayNameSendagayaShino),

                StatusLastErrorNone = ReadString(obj, "statusLastErrorNone", Default.StatusLastErrorNone),
                StatusLastErrorTemplate = ReadString(obj, "statusLastErrorTemplate", Default.StatusLastErrorTemplate),

                OpenLogFolderButton = ReadString(obj, "openLogFolderButton", Default.OpenLogFolderButton),
                RestartAgentButton = ReadString(obj, "restartAgentButton", Default.RestartAgentButton),

                ErrorAgentDisconnected = ReadString(obj, "errorAgentDisconnected", Default.ErrorAgentDisconnected),
                ErrorAgentFailed = ReadString(obj, "errorAgentFailed", Default.ErrorAgentFailed),
                ErrorAgentVersionMismatch = ReadString(obj, "errorAgentVersionMismatch", Default.ErrorAgentVersionMismatch),
                ErrorUnityDisconnected = ReadString(obj, "errorUnityDisconnected", Default.ErrorUnityDisconnected),
                ErrorUnityVersionMismatch = ReadString(obj, "errorUnityVersionMismatch", Default.ErrorUnityVersionMismatch),
                ErrorRendererStartFailed = ReadString(obj, "errorRendererStartFailed", Default.ErrorRendererStartFailed),
                ErrorRendererExitedTemplate = ReadString(obj, "errorRendererExitedTemplate", Default.ErrorRendererExitedTemplate),
                ErrorOpenFolderFailed = ReadString(obj, "errorOpenFolderFailed", Default.ErrorOpenFolderFailed),

                DevSectionTitle = ReadString(obj, "devSectionTitle", Default.DevSectionTitle),
                DevRendererGroupTitle = ReadString(obj, "devRendererGroupTitle", Default.DevRendererGroupTitle),
                DevExpressionGroupTitle = ReadString(obj, "devExpressionGroupTitle", Default.DevExpressionGroupTitle),
                DevWallpaperGroupTitle = ReadString(obj, "devWallpaperGroupTitle", Default.DevWallpaperGroupTitle),
                DevImageGroupTitle = ReadString(obj, "devImageGroupTitle", Default.DevImageGroupTitle),
                DevFolderGroupTitle = ReadString(obj, "devFolderGroupTitle", Default.DevFolderGroupTitle),
                DevStartRendererButton = ReadString(obj, "devStartRendererButton", Default.DevStartRendererButton),
                DevStopRendererButton = ReadString(obj, "devStopRendererButton", Default.DevStopRendererButton),
                DevSmileButton = ReadString(obj, "devSmileButton", Default.DevSmileButton),
                DevResetSmileButton = ReadString(obj, "devResetSmileButton", Default.DevResetSmileButton),
                DevApplyWallpaperButton = ReadString(obj, "devApplyWallpaperButton", Default.DevApplyWallpaperButton),
                DevCloseWallpaperButton = ReadString(obj, "devCloseWallpaperButton", Default.DevCloseWallpaperButton),
                DevChooseImageButton = ReadString(obj, "devChooseImageButton", Default.DevChooseImageButton),
                DevOpenSettingsFolderButton = ReadString(obj, "devOpenSettingsFolderButton", Default.DevOpenSettingsFolderButton),

                DevRendererStopped = ReadString(obj, "devRendererStopped", Default.DevRendererStopped),
                DevRendererRunning = ReadString(obj, "devRendererRunning", Default.DevRendererRunning),
                DevRendererExitedTemplate = ReadString(obj, "devRendererExitedTemplate", Default.DevRendererExitedTemplate),
                DevRendererStartFailed = ReadString(obj, "devRendererStartFailed", Default.DevRendererStartFailed),
                DevRendererStartFailedDialogTemplate = ReadString(obj, "devRendererStartFailedDialogTemplate", Default.DevRendererStartFailedDialogTemplate),
                DevRendererStopWaiting = ReadString(obj, "devRendererStopWaiting", Default.DevRendererStopWaiting),
                DevRendererCheckWindow = ReadString(obj, "devRendererCheckWindow", Default.DevRendererCheckWindow),
                DevRendererStopRequestFailed = ReadString(obj, "devRendererStopRequestFailed", Default.DevRendererStopRequestFailed),
                DevRendererFileDialogTitle = ReadString(obj, "devRendererFileDialogTitle", Default.DevRendererFileDialogTitle),
                DevRendererFileDialogFilter = ReadString(obj, "devRendererFileDialogFilter", Default.DevRendererFileDialogFilter),
                DevCloseBeforeExitMessage = ReadString(obj, "devCloseBeforeExitMessage", Default.DevCloseBeforeExitMessage),

                DevUnityConnected = ReadString(obj, "devUnityConnected", Default.DevUnityConnected),
                DevUnityWaiting = ReadString(obj, "devUnityWaiting", Default.DevUnityWaiting),
                DevExpressionSending = ReadString(obj, "devExpressionSending", Default.DevExpressionSending),
                DevExpressionSmiled = ReadString(obj, "devExpressionSmiled", Default.DevExpressionSmiled),
                DevExpressionReset = ReadString(obj, "devExpressionReset", Default.DevExpressionReset),
                DevExpressionUnityUnavailable = ReadString(obj, "devExpressionUnityUnavailable", Default.DevExpressionUnityUnavailable),
                DevExpressionFailedTemplate = ReadString(obj, "devExpressionFailedTemplate", Default.DevExpressionFailedTemplate),
                DevExpressionTimeout = ReadString(obj, "devExpressionTimeout", Default.DevExpressionTimeout),

                DevWallpaperStopRendererFirst = ReadString(obj, "devWallpaperStopRendererFirst", Default.DevWallpaperStopRendererFirst),
                DevWallpaperSending = ReadString(obj, "devWallpaperSending", Default.DevWallpaperSending),

                DevImageDialogTitle = ReadString(obj, "devImageDialogTitle", Default.DevImageDialogTitle),
                DevImageDialogFilter = ReadString(obj, "devImageDialogFilter", Default.DevImageDialogFilter),
                DevImageLoadFailed = ReadString(obj, "devImageLoadFailed", Default.DevImageLoadFailed),
                DevImageSaveFailed = ReadString(obj, "devImageSaveFailed", Default.DevImageSaveFailed),

                DevIntentResultTemplate = ReadString(obj, "devIntentResultTemplate", Default.DevIntentResultTemplate)
            };
        }
        catch (JsonException ex)
        {
            log?.Invoke($"Invalid settings strings JSON; using defaults ({ex.Message}).");
            return Default;
        }
    }

    public string FormatRendererExited(int exitCode) =>
        DevRendererExitedTemplate.Replace("{exitCode}", exitCode.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);

    public string FormatErrorRendererExited(int exitCode) =>
        ErrorRendererExitedTemplate.Replace("{exitCode}", exitCode.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);

    public string FormatRendererStartFailedDialog(string detail) =>
        DevRendererStartFailedDialogTemplate.Replace("{detail}", detail ?? string.Empty, StringComparison.Ordinal);

    public string FormatExpressionFailed(string? status, string? reason) =>
        DevExpressionFailedTemplate
            .Replace("{status}", status ?? string.Empty, StringComparison.Ordinal)
            .Replace("{reason}", reason ?? string.Empty, StringComparison.Ordinal);

    public string FormatIntentResult(string? status, string? reason, string? furnitureId)
    {
        string reasonPart = string.IsNullOrEmpty(reason) ? string.Empty : $" / {reason}";
        string seatPart = string.IsNullOrEmpty(furnitureId) ? string.Empty : $" ({furnitureId})";
        return DevIntentResultTemplate
            .Replace("{status}", status ?? string.Empty, StringComparison.Ordinal)
            .Replace("{reason}", reasonPart, StringComparison.Ordinal)
            .Replace("{seat}", seatPart, StringComparison.Ordinal);
    }

    public string ResolveModelDisplayName(string? modelId)
    {
        if (string.IsNullOrWhiteSpace(modelId))
            return StatusModelUnavailable;

        string trimmed = modelId.Trim();
        return trimmed switch
        {
            "mogana" => ModelDisplayNameMogana,
            "sendagaya-shino" => ModelDisplayNameSendagayaShino,
            _ => trimmed
        };
    }

    private static string ReadString(JObject obj, string key, string fallback)
    {
        if (obj.TryGetValue(key, StringComparison.Ordinal, out JToken? token) &&
            token.Type == JTokenType.String)
        {
            string? value = (string?)token;
            if (!string.IsNullOrWhiteSpace(value))
                return value;
        }
        return fallback;
    }
}
