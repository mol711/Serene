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
    public string StatusAiProviderOpenAiCompatible { get; init; } = "OpenAI 互換";
    public string StatusAiProviderClaudeCli { get; init; } = "Claude（CLI・ログイン）";
    public string StatusAiProviderCodexCli { get; init; } = "Codex（CLI・ログイン）";
    public string StatusAiProviderAntigravityCli { get; init; } = "Antigravity（CLI・ログイン）";
    public string StatusAiModelCliDefault { get; init; } = "CLI の既定モデル";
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
    public string ErrorRendererRestartLimit { get; init; } = "3D 表示が短い間に何度も異常終了したため、自動での再起動を止めました。「3Dを起動」で再開できます。";
    public string ErrorUnexpected { get; init; } = "予期しないエラーが起きました。内容は crash.log に記録しました。";
    public string FatalErrorDialogTemplate { get; init; } = "予期しないエラーが続いたため、Serene を終了します。\n記録: {path}";
    public string ErrorOpenFolderFailed { get; init; } = "フォルダーを開けませんでした。";
    public string ErrorSecretsDecryptionFailed { get; init; } = "保存したキーを読めませんでした。入れ直してください";

    public string AiSectionTitle { get; init; } = "AI の接続";
    public string AiProviderLabel { get; init; } = "接続先の種類";
    public string AiProviderOptionGemini { get; init; } = "Gemini";
    public string AiProviderOptionOpenAiCompatible { get; init; } = "OpenAI 互換（クラウド / Ollama など）";
    public string AiProviderOptionClaudeCli { get; init; } = "Claude Code CLI（ログインで使う・API キー不要）";
    public string AiProviderOptionCodexCli { get; init; } = "Codex CLI（ChatGPT のログインで使う・API キー不要）";
    public string AiProviderOptionAntigravityCli { get; init; } = "Antigravity CLI（Google のログインで使う・API キー不要）";
    public string AiCliHintClaude { get; init; } = "この PC の Claude Code（claude）に、Claude のアカウントでログインした状態で使います。API キーは要りません。まだならターミナルで「claude auth login」を実行してください。返事には数秒〜十数秒かかるので、待ち時間の上限は 60 秒以上にしてください。";
    public string AiCliHintCodex { get; init; } = "この PC の Codex CLI（codex）に、ChatGPT のアカウントでログインした状態で使います。API キーは要りません。まだならターミナルで「codex login」を実行してください。返事には数秒〜十数秒かかるので、待ち時間の上限は 60 秒以上にしてください。";
    public string AiCliHintAntigravity { get; init; } = "この PC の Antigravity CLI（agy）に、Google のアカウントでログインした状態で使います。API キーは要りません。まだならターミナルで「agy login」を実行してください。返事には数秒〜十数秒かかるので、待ち時間の上限は 60 秒以上にしてください。";
    public string AiEndpointLabel { get; init; } = "エンドポイント";
    public string AiEndpointHintGemini { get; init; } = "空欄のままにすると既定の Gemini API を使います。https:// のほか、localhost・Tailscale（100.64.0.0/10・*.ts.net）だけ http:// を使えます。";
    public string AiEndpointHintOpenAi { get; init; } = "例: http://<MagicDNS の名前>.ts.net:11434/v1。https:// のほか、localhost・Tailscale（100.64.0.0/10・*.ts.net）だけ http:// を使えます。";
    public string AiModelLabel { get; init; } = "モデル名";
    public string AiModelHintGemini { get; init; } = "空欄のままにすると既定のモデルを使います。";
    public string AiModelHintOpenAi { get; init; } = "接続先で使うモデル名を入れてください（空欄なら既定値を使います）。";
    public string AiModelHintClaudeCli { get; init; } = "空欄なら Claude Code の既定のモデルを使います。例: haiku（速い）、sonnet。";
    public string AiModelHintCodexCli { get; init; } = "空欄なら Codex の既定のモデルを使います。";
    public string AiModelHintAntigravityCli { get; init; } = "空欄なら Antigravity の既定のモデルを使います。使えるモデルはターミナルの「agy models」で確認できます。";
    public string AiApiKeyLabel { get; init; } = "API キー";
    public string AiApiKeyStatusStored { get; init; } = "保存済み・暗号化";
    public string AiApiKeyStatusEnvironment { get; init; } = "環境変数から";
    public string AiApiKeyStatusNotSet { get; init; } = "未設定";
    public string AiApiKeyStatusOptional { get; init; } = "未設定（OpenAI 互換では空でよい）";
    public string AiApiKeyStatusPendingNew { get; init; } = "新しいキーを入力中（保存で暗号化されます）";
    public string AiApiKeyStatusPendingClear { get; init; } = "保存すると保存済みのキーを削除します";
    public string AiApiKeyStatusDecryptionFailed { get; init; } = "保存したキーを読めませんでした。入れ直してください";
    public string AiApiKeyClearButton { get; init; } = "保存済みキーを削除";
    public string AiTimeoutLabel { get; init; } = "待ち時間の上限";
    public string AiTimeoutUnit { get; init; } = "秒";
    public string AiTestButton { get; init; } = "接続テスト";
    public string AiTestingButton { get; init; } = "テスト中…";
    public string AiSaveButton { get; init; } = "保存";
    public string AiRevertButton { get; init; } = "元に戻す";
    public string AiSavedMessage { get; init; } = "保存しました。次の会話から新しい設定を使います。";
    public string AiRevertedMessage { get; init; } = "保存前の値に戻しました。";
    public string AiSaveFailedMessage { get; init; } = "設定を保存できませんでした。";
    public string AiErrorEndpointInvalidUrl { get; init; } = "有効な URL（https:// または http://）を入力してください。";
    public string AiErrorEndpointCredentialsNotAllowed { get; init; } = "URL にユーザー名やパスワードを含めることはできません。";
    public string AiErrorEndpointUnsupportedScheme { get; init; } = "URL は https:// または許可された http:// だけ指定できます。";
    public string AiErrorEndpointInsecureHttp { get; init; } = "http:// は localhost・127.0.0.0/8・::1・Tailscale（100.64.0.0/10・*.ts.net）だけ使えます。それ以外は https:// にしてください。";
    public string AiErrorTimeoutInvalid { get; init; } = "1〜600 の整数（秒）を入力してください。";
    public string AiTimeoutRestartRequiredNotice { get; init; } = "AI 処理を再起動すると反映されます";
    public string AiTestSuccessFormatOkTemplate { get; init; } = "応答 {elapsedMs} ms・返事の形 OK";
    public string AiTestSuccessFormatBrokenTemplate { get; init; } = "応答 {elapsedMs} ms・返事の形が崩れています";
    public string AiTestFailedAuth { get; init; } = "認証に失敗しました（auth_failed）。API キーを確認してもう一度試してください。";
    public string AiTestFailedQuota { get; init; } = "利用枠の上限に達しました（quota_exceeded）。利用状況を確認して時間をおいて試してください。";
    public string AiTestFailedRateLimit { get; init; } = "短時間に呼びすぎました（rate_limited）。少し待ってからもう一度試してください。";
    public string AiTestFailedSafety { get; init; } = "安全フィルターで止められました（blocked_by_safety）。設定を確認してもう一度試してください。";
    public string AiTestFailedTimeout { get; init; } = "時間内に応答がありませんでした（timeout）。待ち時間の上限を伸ばすか接続先を確認してください。";
    public string AiTestFailedNetwork { get; init; } = "接続先に届きませんでした（network）。エンドポイント URL や Tailscale・ネットワーク接続を確認してください。";
    public string AiTestFailedModelNotFound { get; init; } = "指定したモデルが見つかりません（provider_error / model_not_found）。モデル名を確認してください。";
    public string AiTestFailedInvalidEndpoint { get; init; } = "エンドポイント URL が許可されていません（provider_error）。URL を確認してください。";
    public string AiTestFailedProvider { get; init; } = "接続先側でエラーが起きました（provider_error）。エンドポイントやモデル名を確認してもう一度試してください。";
    public string AiTestFailedCliNotFound { get; init; } = "{cli} が見つかりません（provider_error / cli_not_found）。インストールされているか確認してください。";
    public string AiTestFailedCliNotLoggedIn { get; init; } = "{cli} にログインしていません（auth_failed）。ターミナルで「{command}」を実行してログインしてから、もう一度試してください。";
    public string AiTestFailedCancelled { get; init; } = "接続テストを中断しました（cancelled）。";
    public string TasksSectionTitle { get; init; } = "作業";
    public string TasksEnableCheck { get; init; } = "作業を頼めるようにする";
    public string TasksEnableHint { get; init; } = "会話から、作業フォルダのファイルを読む・要約する・Web で調べる作業を任せられます（書き込みやコマンドは実行しません）。作業を始める前に毎回確認カードが出ます。";
    public string TasksIdleSearchCheck { get; init; } = "留守の間に話題を集める";
    public string TasksIdleSearchHint { get; init; } = "会話の入力が 30 分以上ないとき、キャラクターが興味のある話題を1日に最大3回まで Web で調べて覚えます。利用者の発言や個人情報は検索に使いません。";
    public string TasksCliLabel { get; init; } = "作業に使う CLI";
    public string TasksCliOptionAntigravity { get; init; } = "Antigravity CLI（agy・Google ログインが必要）";
    public string TasksCliHint { get; init; } = "Antigravity CLI（agy）にログインしている必要があります。まだならターミナルで「agy login」を実行してください。作業ごとの会話は終わった後に自動で消去されます。";
    public string TasksWorkspaceLabel { get; init; } = "作業フォルダ";
    public string TasksWorkspaceHint { get; init; } = "読んでほしいファイルはこのフォルダに入れてから話しかけてください。このフォルダの外のファイルは読めません。別のフォルダを選ぶと、AI はその中のすべてのファイルを読めるようになります。";
    public string TasksOpenWorkspaceButton { get; init; } = "フォルダを開く";
    public string TasksSavedMessage { get; init; } = "作業の設定を保存しました。";

    public string TasksWorkspaceRejectedMessage(WorkspaceCheck check) => check switch
    {
        WorkspaceCheck.NotFound => TasksWorkspaceNotFound,
        WorkspaceCheck.DriveRoot => TasksWorkspaceDriveRoot,
        WorkspaceCheck.SereneFolder => TasksWorkspaceSereneFolder,
        WorkspaceCheck.ProtectedFolder => TasksWorkspaceProtectedFolder,
        WorkspaceCheck.HasGitOrAgents => TasksWorkspaceHasGitOrAgents,
        _ => TasksWorkspaceNotAbsolute,
    };
    public string TasksSaveFailedMessage { get; init; } = "作業の設定を保存できませんでした。";
    public string TasksRestartRequiredNotice { get; init; } = "AI 処理を再起動すると反映されます";

    public string DevSectionTitle { get; init; } = "開発者向け";
    public string DevRendererGroupTitle { get; init; } = "3D 表示";
    public string DevImageGroupTitle { get; init; } = "マスコットのときの壁紙";
    public string DevImageHint { get; init; } = "マスコットに切り替えたとき、Serene が Windows の壁紙にする部屋の画像です（キャラクターは写りません）。3D がマスコットに切り替わるたびに撮り直します。";
    public string DevImageNone { get; init; } = "まだありません。3D をマスコットに切り替えると、ここに表示します。";
    public string DevFolderGroupTitle { get; init; } = "設定フォルダー";
    public string DevStartRendererButton { get; init; } = "3Dを起動";
    public string DevStopRendererButton { get; init; } = "3Dを終了";
    public string DevChooseImageButton { get; init; } = "画像を選ぶ";
    public string DevOpenSettingsFolderButton { get; init; } = "設定のフォルダーを開く";

    public string DevRendererStopped { get; init; } = "3Dは停止中";
    public string DevRendererRunning { get; init; } = "3Dプロセスが実行中";
    public string DevRendererExitedTemplate { get; init; } = "3Dが終了しました（終了コード {exitCode}）";
    public string DevRendererStartFailed { get; init; } = "3Dを起動できませんでした";
    public string DevRendererRestartingTemplate { get; init; } = "3Dが異常終了しました。{seconds} 秒後に再起動します";
    public string DevRendererRestartStopped { get; init; } = "3Dの自動再起動を止めました（異常終了が続いたため）";
    public string DevRendererStartFailedDialogTemplate { get; init; } = "3Dを起動できませんでした。\n{detail}";
    public string DevRendererStopWaiting { get; init; } = "3Dの終了を待っています";
    public string DevRendererCheckWindow { get; init; } = "Unityのウィンドウを確認してください";
    public string DevRendererStopRequestFailed { get; init; } = "3Dに終了を要求できませんでした";
    public string DevRendererFileDialogTitle { get; init; } = "Unityでビルドした描画アプリを選ぶ";
    public string DevRendererFileDialogFilter { get; init; } = "実行ファイル (*.exe)|*.exe";
    public string NavResident { get; init; } = "起動と終了";
    public string ResidentSectionTitle { get; init; } = "起動と終了";
    public string ResidentStartWithWindows { get; init; } = "Windows にサインインしたら Serene を起動する";
    public string ResidentStartWithWindowsHint { get; init; } = "タスクトレイにしまった状態で起動します。フォルダーを移したときは、次に Serene を起動したときに登録先を直します。";
    public string ResidentCloseToTray { get; init; } = "閉じるボタンでタスクトレイにしまう";
    public string ResidentCloseToTrayHint { get; init; } = "オフにすると、閉じるボタンで Serene を終了します。オンのときは、タスクトレイのアイコンを右クリックして「Serene を終了」を選びます。";
    public string ResidentLaunchRenderer { get; init; } = "Serene の起動時に 3D も起動する";
    public string ResidentDisplayModeTitle { get; init; } = "3D の表示";
    public string ResidentDisplayRoom { get; init; } = "ウィンドウ（部屋を窓で表示する）";
    public string ResidentDisplayWallpaper { get; init; } = "壁紙（部屋をデスクトップ全体に表示する。デスクトップのアイコンは隠れます）";
    public string ResidentDisplayMascot { get; init; } = "マスコット（キャラクターだけをデスクトップの最前面に出す）";
    public string ResidentDisplayModeHint { get; init; } = "家具の編集（E キー）は「ウィンドウ」のときだけできます。壁紙・マスコットのときは、ウィンドウに切り替えてから編集してください。3D の起動中でも、起動し直さずに切り替わります。マスコットの間は、キャラクターのいない部屋の画像を Windows の壁紙にします。ウィンドウに戻すか、3D や Serene を終了すると、元の壁紙に戻します。マスコットは、ドラッグで移動、ホイールで拡大・縮小、クリックで反応し、返答を吹き出しでも表示します。";
    public string ResidentAutoMascot { get; init; } = "壁紙の上にほかのアプリのウィンドウが出たら、マスコットに切り替える（デスクトップが空いたら壁紙に戻す）";
    public string ResidentAutostartFailed { get; init; } = "Windows の起動設定を変更できませんでした。";
    public string ResidentSaveFailed { get; init; } = "設定を保存できませんでした。";
    public string ResidentSaved { get; init; } = "保存しました。";
    public string NavVoice { get; init; } = "音声";
    public string NavShortcuts { get; init; } = "ショートカットキー";
    public string ShortcutsSectionTitle { get; init; } = "ショートカットキー";
    public string ShortcutsIntro { get; init; } = "Serene と 3D で使えるキーとマウスの操作です。「使える条件」に合うときだけ効きます。";
    public string ShortcutsKeyHeader { get; init; } = "キー・操作";
    public string ShortcutsActionHeader { get; init; } = "できること";
    public string ShortcutsConditionHeader { get; init; } = "使える条件";
    public string VoiceSectionTitle { get; init; } = "音声";
    public string VoiceInputEnabled { get; init; } = "「話す」ボタンで音声入力を使う";
    public string VoiceInputHint { get; init; } = "ボタンを押して話し、もう一度押すと文字にして送ります（最大 30 秒）。声はこの PC の中だけで文字にし、外には送りません。";
    public string VoiceAsrReady { get; init; } = "音声認識のモデル: 準備できています。";
    public string VoiceAsrMissing { get; init; } = "音声認識のプログラムかモデルがありません。Serene のフォルダーで tools\\voice\\Get-VoiceModels.ps1 を実行して取得してください。";
    public string VoiceOutputEnabled { get; init; } = "返事を声で読み上げる（VOICEVOX）";
    public string VoiceOutputHint { get; init; } = "VOICEVOX を自分で入れて、起動しておいてください。Serene には VOICEVOX は入っていません。";
    public string VoiceVoicevoxChecking { get; init; } = "VOICEVOX に接続しています…";
    public string VoiceVoicevoxConnectedTemplate { get; init; } = "VOICEVOX に接続できました（声 {count} 種類）。";
    public string VoiceVoicevoxUnavailable { get; init; } = "VOICEVOX に接続できません。VOICEVOX を起動してから「再確認」を押してください。";
    public string VoiceRecheck { get; init; } = "再確認";
    public string VoiceStyleLabel { get; init; } = "声";
    public string VoiceStyleNone { get; init; } = "（選んでいません）";
    public string VoiceStyleUnknownTemplate { get; init; } = "番号 {id}（VOICEVOX につながると名前が出ます）";
    public string VoiceStyleRequired { get; init; } = "読み上げるには声を選んでください。";
    public string VoiceTestButton { get; init; } = "試しに聞く";
    public string VoiceTestSentence { get; init; } = "こんにちは。この声で読み上げます。";
    public string VoiceTestFailed { get; init; } = "試しの読み上げに失敗しました。VOICEVOX が起動しているか確かめてください。";
    public string VoiceCreditHint { get; init; } = "声ごとに利用規約があります。読み上げた声を動画などで公開するときは「VOICEVOX:キャラクター名」の表記が必要です。";
    public string VoiceLocationsTitle { get; init; } = "場所と接続先";
    public string VoiceAsrExecutableLabel { get; init; } = "音声認識のプログラム（crispasr.exe）";
    public string VoiceAsrModelLabel { get; init; } = "音声認識のモデル（.gguf）";
    public string VoiceAsrThreadsLabel { get; init; } = "音声認識のスレッド数（1〜16）";
    public string VoiceVoicevoxUrlLabel { get; init; } = "VOICEVOX ENGINE の接続先";
    public string VoiceBrowseButton { get; init; } = "選ぶ…";
    public string VoiceLocationsSaveButton { get; init; } = "保存";
    public string VoiceLocationsResetButton { get; init; } = "既定に戻す";
    public string VoiceLocationsHint { get; init; } = "プログラムとモデルの欄が空のときは、既定の場所（設定フォルダーの voice）を使います。接続先は http://127.0.0.1 か http://localhost だけです（音声をこの PC の外に送らないため）。";
    public string VoiceUrlInvalid { get; init; } = "接続先は http://127.0.0.1:ポート か http://localhost:ポート の形で入れてください。";
    public string VoiceThreadsInvalid { get; init; } = "スレッド数は 1〜16 の数で入れてください。";
    public string VoicePathInvalid { get; init; } = "プログラムとモデルは、ドライブ名から始まる場所（例: C:\\voice\\crispasr.exe）で入れてください。";
    public string VoiceExecutableFilter { get; init; } = "プログラム (*.exe)|*.exe";
    public string VoiceModelFilter { get; init; } = "音声認識のモデル (*.gguf)|*.gguf";
    public string TasksChooseWorkspaceButton { get; init; } = "フォルダを選ぶ…";
    public string TasksResetWorkspaceButton { get; init; } = "既定に戻す";
    public string TasksWorkspaceChosenMessage { get; init; } = "作業フォルダを変えました。次に頼む作業から使います。";
    public string TasksWorkspaceResetMessage { get; init; } = "作業フォルダを既定（Serene 専用のフォルダ）に戻しました。";
    public string TasksWorkspaceNotFound { get; init; } = "そのフォルダは見つかりません。";
    public string TasksWorkspaceNotAbsolute { get; init; } = "フォルダの場所が読めません。";
    public string TasksWorkspaceDriveRoot { get; init; } = "ドライブ全体は選べません。中のフォルダを選んでください。";
    public string TasksWorkspaceSereneFolder { get; init; } = "Serene の設定フォルダ（API キーや記憶が入っています）と、それを含むフォルダは選べません。";
    public string TasksWorkspaceProtectedFolder { get; init; } = "ユーザーフォルダ全体や、Windows・Program Files・ProgramData のフォルダは選べません。";
    public string TasksWorkspaceHasGitOrAgents { get; init; } = "中に .git か .agents があるフォルダ（Git で管理しているフォルダなど）は選べません。";
    public string VoiceSaved { get; init; } = "保存しました。すぐに反映されます。";
    public string VoiceSaveFailed { get; init; } = "音声の設定を保存できませんでした。";
    public string ResidentPowerTitle { get; init; } = "電源のアイコンを押したとき";
    public string ResidentPowerMenu { get; init; } = "メニューを出す（3D を閉じる・表示を切り替える・Serene を終了から選ぶ）";
    public string ResidentPowerCloseRenderer { get; init; } = "3D を閉じる";
    public string ResidentPowerQuit { get; init; } = "Serene を終了する";
    public string ResidentPowerToggle { get; init; } = "表示を切り替える（壁紙 ⇄ マスコット）";
    public string ResidentPowerHint { get; init; } = "壁紙のときは画面の左上、マスコットのときはキャラクターにカーソルを合わせると出る電源のアイコンの動きです。設定のアイコンで設定を、右下の吹き出しのアイコンで会話を開きます。3D を閉じる・Serene を終了するときは、キャラクターが「じゃあね」と手を振ってから閉じます。";
    public string DesktopIconPower { get; init; } = "電源";
    public string DesktopIconSettings { get; init; } = "設定を開く";
    public string DesktopIconChat { get; init; } = "会話を開く";
    public string PowerMenuCloseRenderer { get; init; } = "3D を閉じる";
    public string PowerMenuToggleDisplay { get; init; } = "表示を切り替える（壁紙 ⇄ マスコット）";
    public string PowerMenuMoveDisplay { get; init; } = "次のモニターへ移す（Ctrl + Alt + M）";
    public string PowerMenuQuit { get; init; } = "Serene を終了";
    public string ErrorRendererAutoStartNotFound { get; init; } = "3D の実行ファイルが見つからないため、自動では起動しませんでした。「開発者向け」の「3Dを起動」から選んでください。";
    public string TrayTooltip { get; init; } = "Serene";
    public string TrayOpenChat { get; init; } = "会話を開く";
    public string TrayOpenSettings { get; init; } = "設定を開く";
    public string TrayStartRenderer { get; init; } = "3Dを起動";
    public string TrayStopRenderer { get; init; } = "3Dを終了";
    public string TrayExit { get; init; } = "Serene を終了";
    public string TrayDisplayMenu { get; init; } = "表示";
    public string TrayDisplayRoom { get; init; } = "ウィンドウ";
    public string TrayDisplayWallpaper { get; init; } = "壁紙";
    public string TrayDisplayMascot { get; init; } = "マスコット";
    public string TrayMoveDisplay { get; init; } = "次のモニターへ移す（Ctrl + Alt + M）";
    public string TrayHiddenNoticeTitle { get; init; } = "Serene はタスクトレイで動いています";
    public string TrayHiddenNotice { get; init; } = "終了するときは、このアイコンを右クリックして「Serene を終了」を選んでください。";
    public string ExitWaitingRenderer { get; init; } = "3Dの終了を待っています…";


    public string DevImageDialogTitle { get; init; } = "表示する画像を選ぶ";
    public string DevImageDialogFilter { get; init; } = "画像ファイル (*.png;*.jpg;*.jpeg)|*.png;*.jpg;*.jpeg";
    public string DevImageLoadFailed { get; init; } = "画像を読み込めませんでした。";
    public string DevImageSaveFailed { get; init; } = "画像は表示できましたが、設定を保存できませんでした。";

    public string DevIntentResultTemplate { get; init; } = "Intent結果: {status}{reason}{seat}";

    public string McpSectionTitle { get; init; } = "MCP サーバー";
    public string McpSectionDescription { get; init; } = "AI が会話の中で使える道具（stdio の MCP サーバー）を登録します。登録したプログラムはこの PC で実行されるため、信頼できるものだけ追加してください。";
    public string McpAddServerButton { get; init; } = "サーバーを追加";
    public string McpServersEmptyMessage { get; init; } = "MCP サーバーはまだ登録されていません。";
    public string McpServerStatusRunning { get; init; } = "起動中";
    public string McpServerStatusStarting { get; init; } = "起動処理中…";
    public string McpServerStatusStopped { get; init; } = "停止";
    public string McpServerStatusError { get; init; } = "エラー";
    public string McpServerToolCountTemplate { get; init; } = "ツール {count} 件";
    public string McpServerEditButton { get; init; } = "編集";
    public string McpServerTestButton { get; init; } = "テスト";
    public string McpServerTestingButton { get; init; } = "テスト中…";
    public string McpServerRestartButton { get; init; } = "再起動";
    public string McpServerDeleteButton { get; init; } = "削除";
    public string McpServerTestSuccessTemplate { get; init; } = "正常（ツール {count} 件、応答 {elapsedMs} ms）";
    public string McpServerMessagesHeader { get; init; } = "サーバーのメッセージ";
    public string McpServerMessagesEmpty { get; init; } = "メッセージはまだありません。";
    public string McpServerLastToolFailureTemplate { get; init; } = "最後のツールの呼び出しが失敗しました（{toolName}、{time}）";
    public string McpServerDeleteConfirmTitle { get; init; } = "MCP サーバーを削除";
    public string McpServerDeleteConfirmTemplate { get; init; } = "サーバー「{name}」を削除しますか？\n保存した環境変数の値とツールごとの許可設定も削除されます。";
    public string McpToolsHeading { get; init; } = "ツールごとの許可";
    public string McpToolsDescription { get; init; } = "起動中のサーバーのツールごとに許可方針を選べます。「このセッション中は許可」は Serene を終了すると元に戻ります。";
    public string McpToolsEmptyMessage { get; init; } = "起動中のサーバーにツールがありません。";
    public string McpToolHintReadOnly { get; init; } = "読み取り専用申告";
    public string McpToolHintNotReadOnly { get; init; } = "書き込み等の可能性あり（既定: 使わせない）";
    public string McpPolicyAsk { get; init; } = "毎回たずねる";
    public string McpPolicyAllowForSession { get; init; } = "このセッション中は許可";
    public string McpPolicyDeny { get; init; } = "使わせない";
    public string McpEditorAddTitle { get; init; } = "MCP サーバーを追加";
    public string McpEditorEditTitle { get; init; } = "MCP サーバーを編集";
    public string McpEditorNameLabel { get; init; } = "名前";
    public string McpEditorNameHint { get; init; } = "英数字とハイフン（例: filesystem）";
    public string McpEditorCommandLabel { get; init; } = "コマンド";
    public string McpEditorCommandHint { get; init; } = "実行ファイル名またはパス（例: npx、python、dotnet）。\" % ! ^ & | < > と改行は使えません。";
    public string McpEditorArgsLabel { get; init; } = "引数（1行に1つ）";
    public string McpEditorArgsHint { get; init; } = "1行につき1つの引数として渡します。\" % ! ^ & | < > は使えません。";
    public string McpEditorEnvLabel { get; init; } = "秘密の環境変数（任意）";
    public string McpEditorEnvHint { get; init; } = "値は Windows DPAPI で暗号化して secrets.dat に保存され、画面や settings.json には出ません。";
    public string McpEditorEnvNamePlaceholder { get; init; } = "変数名（例: API_TOKEN）";
    public string McpEditorEnvStoredBadge { get; init; } = "保存済み・暗号化";
    public string McpEditorEnvAddButton { get; init; } = "環境変数を追加";
    public string McpEditorEnvRemoveButton { get; init; } = "削除";
    public string McpEditorEnabledCheck { get; init; } = "保存後に起動する（有効）";
    public string McpEditorSaveButton { get; init; } = "保存";
    public string McpEditorCancelButton { get; init; } = "キャンセル";
    public string McpEditorConfirmTitle { get; init; } = "起動コマンドの確認";
    public string McpEditorConfirmTemplate { get; init; } = "以下の内容で MCP サーバーを保存します。\n登録したプログラムはこの PC で実行されます。よろしいですか？\n\n名前: {name}\nコマンド全文:\n{commandLine}\n\n環境変数（名前のみ）:\n{envNames}";
    public string McpEditorEnvNone { get; init; } = "（なし）";
    public string McpErrorEmptyName { get; init; } = "サーバー名を入力してください。";
    public string McpErrorInvalidName { get; init; } = "サーバー名は英数字とハイフン（先頭は英数字）で入力してください。";
    public string McpErrorDuplicateName { get; init; } = "同じ名前のサーバーがすでに登録されています。";
    public string McpErrorEmptyCommand { get; init; } = "コマンドを入力してください。";
    public string McpErrorForbiddenChars { get; init; } = "コマンドや引数に \" % ! ^ & | < > および改行は使えません。";
    public string McpErrorInvalidEnvName { get; init; } = "環境変数の名前は英字または _ で始まり、英数字と _ だけにしてください。";
    public string McpErrorDuplicateEnvName { get; init; } = "同じ環境変数名が重複しています。";
    public string McpErrorSaveFailed { get; init; } = "MCP サーバーの設定を保存できませんでした。";
    public string McpErrorServerExitedWithCodeAndDetailTemplate { get; init; } = "サーバーが終了しました（終了コード {exitCode}）。下はサーバーが出した文です。\n{detail}";
    public string McpErrorServerExitedWithCodeTemplate { get; init; } = "サーバーが終了しました（終了コード {exitCode}）。";
    public string McpErrorServerExitedWithDetailTemplate { get; init; } = "サーバーが終了しました。下はサーバーが出した文です。\n{detail}";
    public string McpErrorServerExited { get; init; } = "サーバーが予期せず終了しました。";
    public string McpErrorStartFailedWithDetailTemplate { get; init; } = "サーバーを起動できませんでした。下はエラーの内容です。\n{detail}";
    public string McpErrorStartFailed { get; init; } = "サーバーを起動できませんでした。";
    public string McpErrorStartTimeoutTemplate { get; init; } = "起動が {seconds} 秒でタイムアウトしました。";
    public string McpErrorPingTimeoutTemplate { get; init; } = "起動後の応答確認（ping）が {seconds} 秒でタイムアウトしました。";

    public string ModelsSectionTitle { get; init; } = "モデルと人格";
    public string ModelsSectionDescription { get; init; } = "左の丸で表示するモデルを切り替えます（切り替えたモデルは次の起動時にも使われます）。モデルごとに会話する人格を選べます。";
    public string ModelsAddVrmButton { get; init; } = "VRM を追加";
    public string ModelsAddingVrmButton { get; init; } = "読み込み中…";
    public string ModelsOpenPersonasFolderButton { get; init; } = "人格の文章を開く";
    public string ModelsTypeBundled { get; init; } = "同梱";
    public string ModelsTypeAdded { get; init; } = "追加";
    public string ModelsActiveBadge { get; init; } = "表示中";
    public string ModelsStartupRadioTooltip { get; init; } = "このモデルを表示する（次の起動時にも使います）";
    public string ModelsPersonaLabel { get; init; } = "人格";
    public string ModelsDeleteButton { get; init; } = "削除";
    public string ModelsIconButton { get; init; } = "アイコン";
    public string ModelsIconClearButton { get; init; } = "アイコンを外す";
    public string ModelsIconTooltip { get; init; } = "このモデルを表示している間のアプリのアイコンにする画像を選ぶ（選ばなければ人格のアイコン）";
    public string ModelsIconDialogTitle { get; init; } = "アイコンにする画像を選ぶ";
    public string ModelsIconDialogFilter { get; init; } = "画像 (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.ico)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.ico";
    public string ModelsErrorInvalidIcon { get; init; } = "画像を読めませんでした。20 MB までの PNG・JPEG・BMP・GIF・ICO を選んでください";
    public string ModelsLookButton { get; init; } = "人格の設定";
    public string ModelsLookTooltip { get; init; } = "この人格の名前・説明・性格・話題と、配色・アイコン・顔・背景を変える";
    public string PersonaLookTitleTemplate { get; init; } = "{name} の設定";
    public string PersonaLookDescription { get; init; } = "人格の文章と見た目を設定します。人格フォルダ（persona.json・theme.json・icon.ico・face.png・background.png）に保存し、同じ人格を使うモデルすべてに効きます。";
    public string PersonaLookColorsHeading { get; init; } = "配色";
    public string PersonaLookPresetLabel { get; init; } = "テーマ";
    public string PersonaLookPresetDefault { get; init; } = "既定（シャンパンゴールド）";
    public string PersonaLookPresetYozakura { get; init; } = "夜桜";
    public string PersonaLookPresetDeepsea { get; init; } = "深海";
    public string PersonaLookPresetForest { get; init; } = "森";
    public string PersonaLookPresetSilver { get; init; } = "銀";
    public string PersonaLookPresetCustom { get; init; } = "カスタム";
    public string PersonaLookColorsHint { get; init; } = "#RRGGBB の形で入れます。空欄は既定の色です。";
    public string PersonaLookGoldLabel { get; init; } = "線・アイコン・見出し（2〜3 色のグラデーション）";
    public string PersonaLookBackgroundLabel { get; init; } = "会話の地（1〜2 色）";
    public string PersonaLookSidebarLabel { get; init; } = "サイドバー（1〜2 色）";
    public string PersonaLookBandLabel { get; init; } = "上の帯";
    public string PersonaLookOuterLabel { get; init; } = "外枠";
    public string PersonaLookIconsHeading { get; init; } = "アイコンの形";
    public string PersonaLookPowerIconLabel { get; init; } = "電源";
    public string PersonaLookSettingsIconLabel { get; init; } = "設定";
    public string PersonaLookChatIconLabel { get; init; } = "会話";
    public string PersonaLookShapeDefault { get; init; } = "既定";
    public string PersonaLookShapeMoon { get; init; } = "三日月";
    public string PersonaLookShapeStar { get; init; } = "星";
    public string PersonaLookShapeHeart { get; init; } = "ハート";
    public string PersonaLookShapeSparkle { get; init; } = "きらめき";
    public string PersonaLookShapeSliders { get; init; } = "つまみ";
    public string PersonaLookShapeRoundBubble { get; init; } = "丸い吹き出し";
    public string PersonaLookShapeLetter { get; init; } = "手紙";
    public string PersonaLookShapeCustom { get; init; } = "独自の形（パスデータ）";
    public string PersonaLookCustomPathHint { get; init; } = "24×24 の座標のパスデータ（M・L・C・A・Z と数字）。線で描きます。";
    public string PersonaLookPicturesHeading { get; init; } = "画像";
    public string PersonaLookAppIconLabel { get; init; } = "アプリのアイコン";
    public string PersonaLookAppIconHint { get; init; } = "トレイとウィンドウのアイコンです。追加した VRM に専用のアイコンがあるときは、そちらが優先されます。";
    public string PersonaLookFaceLabel { get; init; } = "返信の横の顔";
    public string PersonaLookFaceHint { get; init; } = "なければアプリのアイコンを使います。";
    public string PersonaLookBackgroundImageLabel { get; init; } = "会話の背景画像";
    public string PersonaLookOpacityLabel { get; init; } = "背景画像の濃さ";
    public string PersonaLookChooseButton { get; init; } = "画像を選ぶ";
    public string PersonaLookRemoveButton { get; init; } = "外す";
    public string PersonaLookPictureNone { get; init; } = "なし";
    public string PersonaLookPictureUser { get; init; } = "設定済み";
    public string PersonaLookPictureBundled { get; init; } = "同梱のもの";
    public string PersonaLookPictureNew { get; init; } = "新しい画像（保存すると反映）";
    public string PersonaLookPictureRemoved { get; init; } = "外す（保存すると反映）";
    public string PersonaLookPreviewHeading { get; init; } = "プレビュー";
    public string PersonaLookPreviewMessage { get; init; } = "おかえりなさい。今日はどんな一日でしたか？";
    public string PersonaLookPreviewSidebar { get; init; } = "会話";
    public string PersonaLookResetButton { get; init; } = "見た目を既定に戻す";
    public string PersonaLookSaveButton { get; init; } = "保存";
    public string PersonaLookCancelButton { get; init; } = "キャンセル";
    public string PersonaLookErrorGold { get; init; } = "線・アイコンの色は 2〜4 色を #RRGGBB の形で入れてください。";
    public string PersonaLookErrorBackground { get; init; } = "会話の地の色を #RRGGBB の形で入れてください。";
    public string PersonaLookErrorSidebar { get; init; } = "サイドバーの色を #RRGGBB の形で入れてください。";
    public string PersonaLookErrorBand { get; init; } = "上の帯の色を #RRGGBB の形で入れてください。";
    public string PersonaLookErrorOuter { get; init; } = "外枠の色を #RRGGBB の形で入れてください。";
    public string PersonaLookErrorIconTemplate { get; init; } = "{name}のアイコンの形を読めませんでした。M・L・C・A・Z と数字だけのパスデータにしてください。";
    public string PersonaLookErrorSaveFailed { get; init; } = "保存できませんでした。人格フォルダに書き込めるか確認してください。";
    public string PersonaProfileHeading { get; init; } = "人格";
    public string PersonaProfileNameLabel { get; init; } = "名前";
    public string PersonaProfileDescriptionLabel { get; init; } = "人格の説明";
    public string PersonaProfileDescriptionHint { get; init; } = "AI に渡す人格の文章です。生い立ち・性格・話し方・話し方の例などを書きます。保存すると、次の返事から使われます。";
    public string PersonaProfileTraitsLabel { get; init; } = "性格の数値";
    public string PersonaProfileTraitsHint { get; init; } = "チェックした項目だけを AI に渡します（0〜1）。";
    public string PersonaTraitFriendliness { get; init; } = "親しみやすさ";
    public string PersonaTraitCalmness { get; init; } = "落ち着き";
    public string PersonaTraitCuriosity { get; init; } = "好奇心";
    public string PersonaTraitEnergy { get; init; } = "元気さ";
    public string PersonaTraitPoliteness { get; init; } = "丁寧さ";
    public string PersonaProfileTopicsLabel { get; init; } = "調べる話題";
    public string PersonaProfileTopicsHint { get; init; } = "手が空いたときに調べる話題です。1 行に 1 つ、30 文字まで、20 個まで。";
    public string PersonaProfileLoadBundledButton { get; init; } = "同梱の内容を読み込む";
    public string PersonaProfileLoadBundledHint { get; init; } = "Serene に同梱の人格の文章を欄に入れます（保存するまで書き込みません）。";
    public string PersonaMemoryLabel { get; init; } = "記憶";
    public string PersonaMemoryOpenButton { get; init; } = "記憶のフォルダーを開く";
    public string PersonaMemoryHint { get; init; } = "この人格が会話で覚えたこと（notes の .md ファイル）が入っています。ファイルを消すと、次に人格を読み込んだとき（Serene の再起動や人格の切り替え）から忘れます。";
    public string PersonaProfileErrorName { get; init; } = "名前を 1〜40 文字で入れてください。";
    public string PersonaProfileErrorDescription { get; init; } = "人格の説明は 8000 文字までにしてください。";
    public string PersonaProfileErrorTopics { get; init; } = "調べる話題は 1 つ 30 文字まで、20 個までにしてください。";
    public string PersonaProfileErrorSaveFailed { get; init; } = "人格の文章を保存できませんでした。人格フォルダに書き込めるか確認してください。";
    public string PersonaLookAppearanceHeading { get; init; } = "見た目";
    public string ModelsUnityStoppedNote { get; init; } = "3D 表示が止まっています";
    public string ModelsOfflineStartupSavedMessage { get; init; } = "3D を開くとこのモデルで始まります";
    public string ModelsBusyMessage { get; init; } = "前の操作が終わるまでお待ちください";
    public string ModelsAddDialogTitle { get; init; } = "追加する VRM ファイルを選ぶ";
    public string ModelsAddDialogFilter { get; init; } = "VRM ファイル (*.vrm)|*.vrm";
    public string ModelsNameDialogTitle { get; init; } = "モデルの表示名";
    public string ModelsNameDialogLabel { get; init; } = "表示名";
    public string ModelsNameDialogHint { get; init; } = "一覧や状態画面に表示する名前を入力してください。";
    public string ModelsNameDialogOkButton { get; init; } = "追加";
    public string ModelsNameDialogCancelButton { get; init; } = "キャンセル";
    public string ModelsNameDialogEmptyError { get; init; } = "表示名を入力してください。";
    public string ModelsDeleteConfirmTitle { get; init; } = "モデルを削除";
    public string ModelsDeleteConfirmTemplate { get; init; } = "{name} を一覧から外し、Serene が取り込んだコピーを消します。元のファイルは消しません";
    public string ModelsErrorFileNotFound { get; init; } = "VRM ファイルが見つかりませんでした。";
    public string ModelsErrorInvalidVrm { get; init; } = "有効な VRM ファイルとして読み込めませんでした。";
    public string ModelsErrorNotHumanoid { get; init; } = "Humanoid 骨格（Avatar）のない VRM のため追加できません。";
    public string ModelsErrorTooLarge { get; init; } = "ファイルサイズが上限（200 MB）を超えています。";
    public string ModelsErrorDuplicateId { get; init; } = "同じモデル ID がすでに登録されています。";
    public string ModelsErrorUnityTimeout { get; init; } = "3D 表示（Unity）の応答が時間内に終わりませんでした。";
    public string ModelsErrorUnsupportedUnity { get; init; } = "接続中の 3D 表示（Unity）の版が古いためモデルの一覧を送れません。";
    public string ModelsErrorUnityProtocol { get; init; } = "3D 表示（Unity）とのやり取りに失敗しました。";
    public string ModelsErrorCannotRemoveBundled { get; init; } = "同梱のモデルは削除できません。";
    public string ModelsErrorFileCopyFailed { get; init; } = "VRM ファイルのコピーに失敗しました。";
    public string ModelsErrorSaveFailed { get; init; } = "モデルの設定を保存できませんでした。";
    public string ModelsErrorSwitchNotPossible { get; init; } = "いまはモデルを切り替えられません。立って待機している状態（Idle）のときにお試しください。";
    public string ModelsErrorSwitchUnityUnavailable { get; init; } = "3D 表示との接続が切れたためモデルを切り替えられませんでした。";
    public string ModelsErrorSwitchFailed { get; init; } = "モデルを切り替えられませんでした。";
    public string ModelsLoadFailedPrefixTemplate { get; init; } = "読み込み失敗: {reason}";

    // Desktop companions (2026-12-17): the text editor of the desk papers, greetings, the timer window.
    public string ResidentTextEditorTitle { get; init; } = "机の上の紙を押したときに開くテキストエディター";
    public string ResidentTextEditorHint { get; init; } = "壁紙のとき、部屋の机の上の紙を押すと開きます。既定は Obsidian（obsidian://open。Obsidian が入っていないと開けません）。メモ帳なら notepad、ほかのアプリは「参照」で exe を選ぶか、パスを入力して Enter を押します。空にすると既定に戻ります。";
    public string ResidentTextEditorBrowse { get; init; } = "参照…";
    public string ResidentTextEditorReset { get; init; } = "既定に戻す";
    public string ResidentTextEditorFileDialogTitle { get; init; } = "テキストエディターを選ぶ";
    public string ResidentTextEditorFileFilter { get; init; } = "プログラム (*.exe)|*.exe|すべてのファイル (*.*)|*.*";
    public string ResidentClockHint { get; init; } = "壁紙のとき、部屋の時計を押すとタイマー（ポモドーロ・タイマー・ストップウォッチ）が開きます。出し方は「タイマーの表示」で選べます。";
    public string CompanionGreetingMorning { get; init; } = "おはよう";
    public string CompanionGreetingDay { get; init; } = "こんにちは";
    public string CompanionGreetingEvening { get; init; } = "こんばんは";
    public string CompanionFarewell { get; init; } = "じゃあね";
    public string CompanionEditorFailed { get; init; } = "テキストエディターを開けなかったよ。設定の「起動と終了」で確かめてね。";
    public string CompanionTimerDone { get; init; } = "時間だよ";
    public string CompanionPomodoroBreak { get; init; } = "おつかれさま。少し休もう";
    public string CompanionPomodoroFinished { get; init; } = "おつかれさま。全部のセットが終わったよ";
    public string CompanionPomodoroWork { get; init; } = "休憩おしまい。また始めよう";
    public string TimerWindowTitle { get; init; } = "タイマー";
    public string TimerTabPomodoro { get; init; } = "ポモドーロ";
    public string TimerTabCountdown { get; init; } = "タイマー";
    public string TimerTabStopwatch { get; init; } = "ストップウォッチ";
    public string TimerStart { get; init; } = "開始";
    public string TimerPause { get; init; } = "一時停止";
    public string TimerResume { get; init; } = "再開";
    public string TimerReset { get; init; } = "リセット";
    public string TimerSkip { get; init; } = "次へ";
    public string TimerLap { get; init; } = "ラップ";
    public string TimerPhaseWork { get; init; } = "作業";
    public string TimerPhaseBreak { get; init; } = "休憩";
    public string TimerPhaseFinished { get; init; } = "完了";
    public string TimerPomodoroCountTemplate { get; init; } = "終えた作業：{count} 回";
    public string TimerWorkMinutes { get; init; } = "作業（分）";
    public string TimerBreakMinutes { get; init; } = "休憩（分）";
    public string TimerSetCount { get; init; } = "セット回数";
    public string TimerMinutes { get; init; } = "分";
    public string TimerSeconds { get; init; } = "秒";
    public string TimerLapTemplate { get; init; } = "ラップ {n}　{time}";
    public string ResidentTimerDisplayTitle { get; init; } = "タイマーの表示";
    public string ResidentTimerWallpaperLabel { get; init; } = "壁紙のとき";
    public string ResidentTimerMascotLabel { get; init; } = "マスコットのとき";
    public string ResidentTimerOverlay { get; init; } = "3D の上に表示する";
    public string ResidentTimerWindow { get; init; } = "ウィンドウで表示する";
    public string ResidentTimerDisplayHint { get; init; } = "「3D の上」にすると、壁紙のときは画面の右上、マスコットのときはマスコットのいる画面の右上に、小さなタイマーを出します。両端の矢印で、ポモドーロ・タイマー・ストップウォッチを切り替えます。壁紙のタイマーはほかのウィンドウの下になり、マスコットのタイマーはいちばん手前に出ます。マスコットのタイマーは、小さく表示する・ウィンドウで表示する・消すを選べます。消したタイマーは、部屋の時計を押すか、作業と休憩の切り替わりやタイマーの終わりでまた出ます。作業・休憩の時間とセット回数は、「詳細」からウィンドウを開いて変えます。ウィンドウを開いている間は、3D の上のタイマーは隠れます。「ウィンドウで表示する」（部屋を窓で表示しているときも）は、タイマーのウィンドウを開きます。";
    public string TimerOpenWindow { get; init; } = "詳細";
    public string TimerHide { get; init; } = "消す";
    public string TimerPreviousPage { get; init; } = "前のタイマー";
    public string TimerNextPage { get; init; } = "次のタイマー";
    public string TimerMinusMinute { get; init; } = "1 分減らす";
    public string TimerPlusMinute { get; init; } = "1 分増やす";
    public string TimerToOverlay { get; init; } = "3D の上に表示する";
    public string TimerMinimize { get; init; } = "小さく表示する";
    public string TimerRestore { get; init; } = "元の大きさに戻す";
    public string TimerToWindow { get; init; } = "ウィンドウで表示する";
    public string TimerSetsTemplate { get; init; } = "{done} / {every} セット";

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
                StatusAiProviderOpenAiCompatible = ReadString(obj, "statusAiProviderOpenAiCompatible", Default.StatusAiProviderOpenAiCompatible),
                StatusAiProviderClaudeCli = ReadString(obj, "statusAiProviderClaudeCli", Default.StatusAiProviderClaudeCli),
                StatusAiProviderCodexCli = ReadString(obj, "statusAiProviderCodexCli", Default.StatusAiProviderCodexCli),
                StatusAiProviderAntigravityCli = ReadString(obj, "statusAiProviderAntigravityCli", Default.StatusAiProviderAntigravityCli),
                StatusAiModelCliDefault = ReadString(obj, "statusAiModelCliDefault", Default.StatusAiModelCliDefault),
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
                ErrorRendererRestartLimit = ReadString(obj, "errorRendererRestartLimit", Default.ErrorRendererRestartLimit),
                ErrorUnexpected = ReadString(obj, "errorUnexpected", Default.ErrorUnexpected),
                FatalErrorDialogTemplate = ReadString(obj, "fatalErrorDialogTemplate", Default.FatalErrorDialogTemplate),
                ErrorOpenFolderFailed = ReadString(obj, "errorOpenFolderFailed", Default.ErrorOpenFolderFailed),
                ErrorSecretsDecryptionFailed = ReadString(obj, "errorSecretsDecryptionFailed", Default.ErrorSecretsDecryptionFailed),

                AiSectionTitle = ReadString(obj, "aiSectionTitle", Default.AiSectionTitle),
                AiProviderLabel = ReadString(obj, "aiProviderLabel", Default.AiProviderLabel),
                AiProviderOptionGemini = ReadString(obj, "aiProviderOptionGemini", Default.AiProviderOptionGemini),
                AiProviderOptionOpenAiCompatible = ReadString(obj, "aiProviderOptionOpenAiCompatible", Default.AiProviderOptionOpenAiCompatible),
                AiProviderOptionClaudeCli = ReadString(obj, "aiProviderOptionClaudeCli", Default.AiProviderOptionClaudeCli),
                AiProviderOptionCodexCli = ReadString(obj, "aiProviderOptionCodexCli", Default.AiProviderOptionCodexCli),
                AiProviderOptionAntigravityCli = ReadString(obj, "aiProviderOptionAntigravityCli", Default.AiProviderOptionAntigravityCli),
                AiCliHintClaude = ReadString(obj, "aiCliHintClaude", Default.AiCliHintClaude),
                AiCliHintCodex = ReadString(obj, "aiCliHintCodex", Default.AiCliHintCodex),
                AiCliHintAntigravity = ReadString(obj, "aiCliHintAntigravity", Default.AiCliHintAntigravity),
                AiEndpointLabel = ReadString(obj, "aiEndpointLabel", Default.AiEndpointLabel),
                AiEndpointHintGemini = ReadString(obj, "aiEndpointHintGemini", Default.AiEndpointHintGemini),
                AiEndpointHintOpenAi = ReadString(obj, "aiEndpointHintOpenAi", Default.AiEndpointHintOpenAi),
                AiModelLabel = ReadString(obj, "aiModelLabel", Default.AiModelLabel),
                AiModelHintGemini = ReadString(obj, "aiModelHintGemini", Default.AiModelHintGemini),
                AiModelHintOpenAi = ReadString(obj, "aiModelHintOpenAi", Default.AiModelHintOpenAi),
                AiModelHintClaudeCli = ReadString(obj, "aiModelHintClaudeCli", Default.AiModelHintClaudeCli),
                AiModelHintCodexCli = ReadString(obj, "aiModelHintCodexCli", Default.AiModelHintCodexCli),
                AiModelHintAntigravityCli = ReadString(obj, "aiModelHintAntigravityCli", Default.AiModelHintAntigravityCli),
                AiApiKeyLabel = ReadString(obj, "aiApiKeyLabel", Default.AiApiKeyLabel),
                AiApiKeyStatusStored = ReadString(obj, "aiApiKeyStatusStored", Default.AiApiKeyStatusStored),
                AiApiKeyStatusEnvironment = ReadString(obj, "aiApiKeyStatusEnvironment", Default.AiApiKeyStatusEnvironment),
                AiApiKeyStatusNotSet = ReadString(obj, "aiApiKeyStatusNotSet", Default.AiApiKeyStatusNotSet),
                AiApiKeyStatusOptional = ReadString(obj, "aiApiKeyStatusOptional", Default.AiApiKeyStatusOptional),
                AiApiKeyStatusPendingNew = ReadString(obj, "aiApiKeyStatusPendingNew", Default.AiApiKeyStatusPendingNew),
                AiApiKeyStatusPendingClear = ReadString(obj, "aiApiKeyStatusPendingClear", Default.AiApiKeyStatusPendingClear),
                AiApiKeyStatusDecryptionFailed = ReadString(obj, "aiApiKeyStatusDecryptionFailed", Default.AiApiKeyStatusDecryptionFailed),
                AiApiKeyClearButton = ReadString(obj, "aiApiKeyClearButton", Default.AiApiKeyClearButton),
                AiTimeoutLabel = ReadString(obj, "aiTimeoutLabel", Default.AiTimeoutLabel),
                AiTimeoutUnit = ReadString(obj, "aiTimeoutUnit", Default.AiTimeoutUnit),
                AiTestButton = ReadString(obj, "aiTestButton", Default.AiTestButton),
                AiTestingButton = ReadString(obj, "aiTestingButton", Default.AiTestingButton),
                AiSaveButton = ReadString(obj, "aiSaveButton", Default.AiSaveButton),
                AiRevertButton = ReadString(obj, "aiRevertButton", Default.AiRevertButton),
                AiSavedMessage = ReadString(obj, "aiSavedMessage", Default.AiSavedMessage),
                AiRevertedMessage = ReadString(obj, "aiRevertedMessage", Default.AiRevertedMessage),
                AiSaveFailedMessage = ReadString(obj, "aiSaveFailedMessage", Default.AiSaveFailedMessage),
                AiErrorEndpointInvalidUrl = ReadString(obj, "aiErrorEndpointInvalidUrl", Default.AiErrorEndpointInvalidUrl),
                AiErrorEndpointCredentialsNotAllowed = ReadString(obj, "aiErrorEndpointCredentialsNotAllowed", Default.AiErrorEndpointCredentialsNotAllowed),
                AiErrorEndpointUnsupportedScheme = ReadString(obj, "aiErrorEndpointUnsupportedScheme", Default.AiErrorEndpointUnsupportedScheme),
                AiErrorEndpointInsecureHttp = ReadString(obj, "aiErrorEndpointInsecureHttp", Default.AiErrorEndpointInsecureHttp),
                AiErrorTimeoutInvalid = ReadString(obj, "aiErrorTimeoutInvalid", Default.AiErrorTimeoutInvalid),
                AiTimeoutRestartRequiredNotice = ReadString(obj, "aiTimeoutRestartRequiredNotice", Default.AiTimeoutRestartRequiredNotice),
                AiTestSuccessFormatOkTemplate = ReadString(obj, "aiTestSuccessFormatOkTemplate", Default.AiTestSuccessFormatOkTemplate),
                AiTestSuccessFormatBrokenTemplate = ReadString(obj, "aiTestSuccessFormatBrokenTemplate", Default.AiTestSuccessFormatBrokenTemplate),
                AiTestFailedAuth = ReadString(obj, "aiTestFailedAuth", Default.AiTestFailedAuth),
                AiTestFailedQuota = ReadString(obj, "aiTestFailedQuota", Default.AiTestFailedQuota),
                AiTestFailedRateLimit = ReadString(obj, "aiTestFailedRateLimit", Default.AiTestFailedRateLimit),
                AiTestFailedSafety = ReadString(obj, "aiTestFailedSafety", Default.AiTestFailedSafety),
                AiTestFailedTimeout = ReadString(obj, "aiTestFailedTimeout", Default.AiTestFailedTimeout),
                AiTestFailedNetwork = ReadString(obj, "aiTestFailedNetwork", Default.AiTestFailedNetwork),
                AiTestFailedModelNotFound = ReadString(obj, "aiTestFailedModelNotFound", Default.AiTestFailedModelNotFound),
                AiTestFailedInvalidEndpoint = ReadString(obj, "aiTestFailedInvalidEndpoint", Default.AiTestFailedInvalidEndpoint),
                AiTestFailedProvider = ReadString(obj, "aiTestFailedProvider", Default.AiTestFailedProvider),
                AiTestFailedCliNotFound = ReadString(obj, "aiTestFailedCliNotFound", Default.AiTestFailedCliNotFound),
                AiTestFailedCliNotLoggedIn = ReadString(obj, "aiTestFailedCliNotLoggedIn", Default.AiTestFailedCliNotLoggedIn),
                AiTestFailedCancelled = ReadString(obj, "aiTestFailedCancelled", Default.AiTestFailedCancelled),
                TasksSectionTitle = ReadString(obj, "tasksSectionTitle", Default.TasksSectionTitle),
                TasksEnableCheck = ReadString(obj, "tasksEnableCheck", Default.TasksEnableCheck),
                TasksEnableHint = ReadString(obj, "tasksEnableHint", Default.TasksEnableHint),
                TasksIdleSearchCheck = ReadString(obj, "tasksIdleSearchCheck", Default.TasksIdleSearchCheck),
                TasksIdleSearchHint = ReadString(obj, "tasksIdleSearchHint", Default.TasksIdleSearchHint),
                TasksCliLabel = ReadString(obj, "tasksCliLabel", Default.TasksCliLabel),
                TasksCliOptionAntigravity = ReadString(obj, "tasksCliOptionAntigravity", Default.TasksCliOptionAntigravity),
                TasksCliHint = ReadString(obj, "tasksCliHint", Default.TasksCliHint),
                TasksWorkspaceLabel = ReadString(obj, "tasksWorkspaceLabel", Default.TasksWorkspaceLabel),
                TasksWorkspaceHint = ReadString(obj, "tasksWorkspaceHint", Default.TasksWorkspaceHint),
                TasksOpenWorkspaceButton = ReadString(obj, "tasksOpenWorkspaceButton", Default.TasksOpenWorkspaceButton),
                TasksSavedMessage = ReadString(obj, "tasksSavedMessage", Default.TasksSavedMessage),
                TasksSaveFailedMessage = ReadString(obj, "tasksSaveFailedMessage", Default.TasksSaveFailedMessage),
                TasksRestartRequiredNotice = ReadString(obj, "tasksRestartRequiredNotice", Default.TasksRestartRequiredNotice),

                DevSectionTitle = ReadString(obj, "devSectionTitle", Default.DevSectionTitle),
                DevRendererGroupTitle = ReadString(obj, "devRendererGroupTitle", Default.DevRendererGroupTitle),
                DevImageGroupTitle = ReadString(obj, "devImageGroupTitle", Default.DevImageGroupTitle),
                DevImageHint = ReadString(obj, "devImageHint", Default.DevImageHint),
                DevImageNone = ReadString(obj, "devImageNone", Default.DevImageNone),
                DevFolderGroupTitle = ReadString(obj, "devFolderGroupTitle", Default.DevFolderGroupTitle),
                DevStartRendererButton = ReadString(obj, "devStartRendererButton", Default.DevStartRendererButton),
                DevStopRendererButton = ReadString(obj, "devStopRendererButton", Default.DevStopRendererButton),
                DevChooseImageButton = ReadString(obj, "devChooseImageButton", Default.DevChooseImageButton),
                DevOpenSettingsFolderButton = ReadString(obj, "devOpenSettingsFolderButton", Default.DevOpenSettingsFolderButton),

                DevRendererStopped = ReadString(obj, "devRendererStopped", Default.DevRendererStopped),
                DevRendererRunning = ReadString(obj, "devRendererRunning", Default.DevRendererRunning),
                DevRendererExitedTemplate = ReadString(obj, "devRendererExitedTemplate", Default.DevRendererExitedTemplate),
                DevRendererStartFailed = ReadString(obj, "devRendererStartFailed", Default.DevRendererStartFailed),
                DevRendererRestartingTemplate = ReadString(obj, "devRendererRestartingTemplate", Default.DevRendererRestartingTemplate),
                DevRendererRestartStopped = ReadString(obj, "devRendererRestartStopped", Default.DevRendererRestartStopped),
                DevRendererStartFailedDialogTemplate = ReadString(obj, "devRendererStartFailedDialogTemplate", Default.DevRendererStartFailedDialogTemplate),
                DevRendererStopWaiting = ReadString(obj, "devRendererStopWaiting", Default.DevRendererStopWaiting),
                DevRendererCheckWindow = ReadString(obj, "devRendererCheckWindow", Default.DevRendererCheckWindow),
                DevRendererStopRequestFailed = ReadString(obj, "devRendererStopRequestFailed", Default.DevRendererStopRequestFailed),
                DevRendererFileDialogTitle = ReadString(obj, "devRendererFileDialogTitle", Default.DevRendererFileDialogTitle),
                DevRendererFileDialogFilter = ReadString(obj, "devRendererFileDialogFilter", Default.DevRendererFileDialogFilter),
                NavResident = ReadString(obj, "navResident", Default.NavResident),
                ResidentSectionTitle = ReadString(obj, "residentSectionTitle", Default.ResidentSectionTitle),
                ResidentStartWithWindows = ReadString(obj, "residentStartWithWindows", Default.ResidentStartWithWindows),
                ResidentStartWithWindowsHint = ReadString(obj, "residentStartWithWindowsHint", Default.ResidentStartWithWindowsHint),
                ResidentCloseToTray = ReadString(obj, "residentCloseToTray", Default.ResidentCloseToTray),
                ResidentCloseToTrayHint = ReadString(obj, "residentCloseToTrayHint", Default.ResidentCloseToTrayHint),
                ResidentLaunchRenderer = ReadString(obj, "residentLaunchRenderer", Default.ResidentLaunchRenderer),
                ResidentDisplayModeTitle = ReadString(obj, "residentDisplayModeTitle", Default.ResidentDisplayModeTitle),
                ResidentDisplayRoom = ReadString(obj, "residentDisplayRoom", Default.ResidentDisplayRoom),
                ResidentDisplayWallpaper = ReadString(obj, "residentDisplayWallpaper", Default.ResidentDisplayWallpaper),
                ResidentDisplayMascot = ReadString(obj, "residentDisplayMascot", Default.ResidentDisplayMascot),
                ResidentDisplayModeHint = ReadString(obj, "residentDisplayModeHint", Default.ResidentDisplayModeHint),
                ResidentAutoMascot = ReadString(obj, "residentAutoMascot", Default.ResidentAutoMascot),
                ResidentAutostartFailed = ReadString(obj, "residentAutostartFailed", Default.ResidentAutostartFailed),
                ResidentSaveFailed = ReadString(obj, "residentSaveFailed", Default.ResidentSaveFailed),
                ResidentSaved = ReadString(obj, "residentSaved", Default.ResidentSaved),
                NavVoice = ReadString(obj, "navVoice", Default.NavVoice),
                NavShortcuts = ReadString(obj, "navShortcuts", Default.NavShortcuts),
                ShortcutsSectionTitle = ReadString(obj, "shortcutsSectionTitle", Default.ShortcutsSectionTitle),
                ShortcutsIntro = ReadString(obj, "shortcutsIntro", Default.ShortcutsIntro),
                ShortcutsKeyHeader = ReadString(obj, "shortcutsKeyHeader", Default.ShortcutsKeyHeader),
                ShortcutsActionHeader = ReadString(obj, "shortcutsActionHeader", Default.ShortcutsActionHeader),
                ShortcutsConditionHeader = ReadString(obj, "shortcutsConditionHeader", Default.ShortcutsConditionHeader),
                VoiceSectionTitle = ReadString(obj, "voiceSectionTitle", Default.VoiceSectionTitle),
                VoiceInputEnabled = ReadString(obj, "voiceInputEnabled", Default.VoiceInputEnabled),
                VoiceInputHint = ReadString(obj, "voiceInputHint", Default.VoiceInputHint),
                VoiceAsrReady = ReadString(obj, "voiceAsrReady", Default.VoiceAsrReady),
                VoiceAsrMissing = ReadString(obj, "voiceAsrMissing", Default.VoiceAsrMissing),
                VoiceOutputEnabled = ReadString(obj, "voiceOutputEnabled", Default.VoiceOutputEnabled),
                VoiceOutputHint = ReadString(obj, "voiceOutputHint", Default.VoiceOutputHint),
                VoiceVoicevoxChecking = ReadString(obj, "voiceVoicevoxChecking", Default.VoiceVoicevoxChecking),
                VoiceVoicevoxConnectedTemplate = ReadString(obj, "voiceVoicevoxConnectedTemplate", Default.VoiceVoicevoxConnectedTemplate),
                VoiceVoicevoxUnavailable = ReadString(obj, "voiceVoicevoxUnavailable", Default.VoiceVoicevoxUnavailable),
                VoiceRecheck = ReadString(obj, "voiceRecheck", Default.VoiceRecheck),
                VoiceStyleLabel = ReadString(obj, "voiceStyleLabel", Default.VoiceStyleLabel),
                VoiceStyleNone = ReadString(obj, "voiceStyleNone", Default.VoiceStyleNone),
                VoiceStyleUnknownTemplate = ReadString(obj, "voiceStyleUnknownTemplate", Default.VoiceStyleUnknownTemplate),
                VoiceStyleRequired = ReadString(obj, "voiceStyleRequired", Default.VoiceStyleRequired),
                VoiceTestButton = ReadString(obj, "voiceTestButton", Default.VoiceTestButton),
                VoiceTestSentence = ReadString(obj, "voiceTestSentence", Default.VoiceTestSentence),
                VoiceTestFailed = ReadString(obj, "voiceTestFailed", Default.VoiceTestFailed),
                VoiceCreditHint = ReadString(obj, "voiceCreditHint", Default.VoiceCreditHint),
                VoiceLocationsTitle = ReadString(obj, "voiceLocationsTitle", Default.VoiceLocationsTitle),
                VoiceAsrExecutableLabel = ReadString(obj, "voiceAsrExecutableLabel", Default.VoiceAsrExecutableLabel),
                VoiceAsrModelLabel = ReadString(obj, "voiceAsrModelLabel", Default.VoiceAsrModelLabel),
                VoiceAsrThreadsLabel = ReadString(obj, "voiceAsrThreadsLabel", Default.VoiceAsrThreadsLabel),
                VoiceVoicevoxUrlLabel = ReadString(obj, "voiceVoicevoxUrlLabel", Default.VoiceVoicevoxUrlLabel),
                VoiceBrowseButton = ReadString(obj, "voiceBrowseButton", Default.VoiceBrowseButton),
                VoiceLocationsSaveButton = ReadString(obj, "voiceLocationsSaveButton", Default.VoiceLocationsSaveButton),
                VoiceLocationsResetButton = ReadString(obj, "voiceLocationsResetButton", Default.VoiceLocationsResetButton),
                VoiceLocationsHint = ReadString(obj, "voiceLocationsHint", Default.VoiceLocationsHint),
                VoiceUrlInvalid = ReadString(obj, "voiceUrlInvalid", Default.VoiceUrlInvalid),
                VoiceThreadsInvalid = ReadString(obj, "voiceThreadsInvalid", Default.VoiceThreadsInvalid),
                VoicePathInvalid = ReadString(obj, "voicePathInvalid", Default.VoicePathInvalid),
                VoiceExecutableFilter = ReadString(obj, "voiceExecutableFilter", Default.VoiceExecutableFilter),
                VoiceModelFilter = ReadString(obj, "voiceModelFilter", Default.VoiceModelFilter),
                TasksChooseWorkspaceButton = ReadString(obj, "tasksChooseWorkspaceButton", Default.TasksChooseWorkspaceButton),
                TasksResetWorkspaceButton = ReadString(obj, "tasksResetWorkspaceButton", Default.TasksResetWorkspaceButton),
                TasksWorkspaceChosenMessage = ReadString(obj, "tasksWorkspaceChosenMessage", Default.TasksWorkspaceChosenMessage),
                TasksWorkspaceResetMessage = ReadString(obj, "tasksWorkspaceResetMessage", Default.TasksWorkspaceResetMessage),
                TasksWorkspaceNotFound = ReadString(obj, "tasksWorkspaceNotFound", Default.TasksWorkspaceNotFound),
                TasksWorkspaceNotAbsolute = ReadString(obj, "tasksWorkspaceNotAbsolute", Default.TasksWorkspaceNotAbsolute),
                TasksWorkspaceDriveRoot = ReadString(obj, "tasksWorkspaceDriveRoot", Default.TasksWorkspaceDriveRoot),
                TasksWorkspaceSereneFolder = ReadString(obj, "tasksWorkspaceSereneFolder", Default.TasksWorkspaceSereneFolder),
                TasksWorkspaceProtectedFolder = ReadString(obj, "tasksWorkspaceProtectedFolder", Default.TasksWorkspaceProtectedFolder),
                TasksWorkspaceHasGitOrAgents = ReadString(obj, "tasksWorkspaceHasGitOrAgents", Default.TasksWorkspaceHasGitOrAgents),
                VoiceSaved = ReadString(obj, "voiceSaved", Default.VoiceSaved),
                VoiceSaveFailed = ReadString(obj, "voiceSaveFailed", Default.VoiceSaveFailed),
                ResidentPowerTitle = ReadString(obj, "residentPowerTitle", Default.ResidentPowerTitle),
                ResidentPowerMenu = ReadString(obj, "residentPowerMenu", Default.ResidentPowerMenu),
                ResidentPowerCloseRenderer = ReadString(obj, "residentPowerCloseRenderer", Default.ResidentPowerCloseRenderer),
                ResidentPowerQuit = ReadString(obj, "residentPowerQuit", Default.ResidentPowerQuit),
                ResidentPowerToggle = ReadString(obj, "residentPowerToggle", Default.ResidentPowerToggle),
                ResidentPowerHint = ReadString(obj, "residentPowerHint", Default.ResidentPowerHint),
                DesktopIconPower = ReadString(obj, "desktopIconPower", Default.DesktopIconPower),
                DesktopIconSettings = ReadString(obj, "desktopIconSettings", Default.DesktopIconSettings),
                DesktopIconChat = ReadString(obj, "desktopIconChat", Default.DesktopIconChat),
                ResidentTextEditorTitle = ReadString(obj, "residentTextEditorTitle", Default.ResidentTextEditorTitle),
                ResidentTextEditorHint = ReadString(obj, "residentTextEditorHint", Default.ResidentTextEditorHint),
                ResidentTextEditorBrowse = ReadString(obj, "residentTextEditorBrowse", Default.ResidentTextEditorBrowse),
                ResidentTextEditorReset = ReadString(obj, "residentTextEditorReset", Default.ResidentTextEditorReset),
                ResidentTextEditorFileDialogTitle = ReadString(obj, "residentTextEditorFileDialogTitle", Default.ResidentTextEditorFileDialogTitle),
                ResidentTextEditorFileFilter = ReadString(obj, "residentTextEditorFileFilter", Default.ResidentTextEditorFileFilter),
                ResidentClockHint = ReadString(obj, "residentClockHint", Default.ResidentClockHint),
                CompanionGreetingMorning = ReadString(obj, "companionGreetingMorning", Default.CompanionGreetingMorning),
                CompanionGreetingDay = ReadString(obj, "companionGreetingDay", Default.CompanionGreetingDay),
                CompanionGreetingEvening = ReadString(obj, "companionGreetingEvening", Default.CompanionGreetingEvening),
                CompanionFarewell = ReadString(obj, "companionFarewell", Default.CompanionFarewell),
                CompanionEditorFailed = ReadString(obj, "companionEditorFailed", Default.CompanionEditorFailed),
                CompanionTimerDone = ReadString(obj, "companionTimerDone", Default.CompanionTimerDone),
                CompanionPomodoroBreak = ReadString(obj, "companionPomodoroBreak", Default.CompanionPomodoroBreak),
                CompanionPomodoroFinished = ReadString(obj, "companionPomodoroFinished", Default.CompanionPomodoroFinished),
                CompanionPomodoroWork = ReadString(obj, "companionPomodoroWork", Default.CompanionPomodoroWork),
                TimerWindowTitle = ReadString(obj, "timerWindowTitle", Default.TimerWindowTitle),
                TimerTabPomodoro = ReadString(obj, "timerTabPomodoro", Default.TimerTabPomodoro),
                TimerTabCountdown = ReadString(obj, "timerTabCountdown", Default.TimerTabCountdown),
                TimerTabStopwatch = ReadString(obj, "timerTabStopwatch", Default.TimerTabStopwatch),
                TimerStart = ReadString(obj, "timerStart", Default.TimerStart),
                TimerPause = ReadString(obj, "timerPause", Default.TimerPause),
                TimerResume = ReadString(obj, "timerResume", Default.TimerResume),
                TimerReset = ReadString(obj, "timerReset", Default.TimerReset),
                TimerSkip = ReadString(obj, "timerSkip", Default.TimerSkip),
                TimerLap = ReadString(obj, "timerLap", Default.TimerLap),
                TimerPhaseWork = ReadString(obj, "timerPhaseWork", Default.TimerPhaseWork),
                TimerPhaseBreak = ReadString(obj, "timerPhaseBreak", Default.TimerPhaseBreak),
                TimerPhaseFinished = ReadString(obj, "timerPhaseFinished", Default.TimerPhaseFinished),
                TimerPomodoroCountTemplate = ReadString(obj, "timerPomodoroCountTemplate", Default.TimerPomodoroCountTemplate),
                TimerWorkMinutes = ReadString(obj, "timerWorkMinutes", Default.TimerWorkMinutes),
                TimerBreakMinutes = ReadString(obj, "timerBreakMinutes", Default.TimerBreakMinutes),
                TimerSetCount = ReadString(obj, "timerSetCount", Default.TimerSetCount),
                TimerMinutes = ReadString(obj, "timerMinutes", Default.TimerMinutes),
                TimerSeconds = ReadString(obj, "timerSeconds", Default.TimerSeconds),
                TimerLapTemplate = ReadString(obj, "timerLapTemplate", Default.TimerLapTemplate),
                ResidentTimerDisplayTitle = ReadString(obj, "residentTimerDisplayTitle", Default.ResidentTimerDisplayTitle),
                ResidentTimerWallpaperLabel = ReadString(obj, "residentTimerWallpaperLabel", Default.ResidentTimerWallpaperLabel),
                ResidentTimerMascotLabel = ReadString(obj, "residentTimerMascotLabel", Default.ResidentTimerMascotLabel),
                ResidentTimerOverlay = ReadString(obj, "residentTimerOverlay", Default.ResidentTimerOverlay),
                ResidentTimerWindow = ReadString(obj, "residentTimerWindow", Default.ResidentTimerWindow),
                ResidentTimerDisplayHint = ReadString(obj, "residentTimerDisplayHint", Default.ResidentTimerDisplayHint),
                TimerOpenWindow = ReadString(obj, "timerOpenWindow", Default.TimerOpenWindow),
                TimerHide = ReadString(obj, "timerHide", Default.TimerHide),
                TimerPreviousPage = ReadString(obj, "timerPreviousPage", Default.TimerPreviousPage),
                TimerNextPage = ReadString(obj, "timerNextPage", Default.TimerNextPage),
                TimerMinusMinute = ReadString(obj, "timerMinusMinute", Default.TimerMinusMinute),
                TimerPlusMinute = ReadString(obj, "timerPlusMinute", Default.TimerPlusMinute),
                TimerToOverlay = ReadString(obj, "timerToOverlay", Default.TimerToOverlay),
                TimerMinimize = ReadString(obj, "timerMinimize", Default.TimerMinimize),
                TimerRestore = ReadString(obj, "timerRestore", Default.TimerRestore),
                TimerToWindow = ReadString(obj, "timerToWindow", Default.TimerToWindow),
                TimerSetsTemplate = ReadString(obj, "timerSetsTemplate", Default.TimerSetsTemplate),
                PowerMenuCloseRenderer = ReadString(obj, "powerMenuCloseRenderer", Default.PowerMenuCloseRenderer),
                PowerMenuToggleDisplay = ReadString(obj, "powerMenuToggleDisplay", Default.PowerMenuToggleDisplay),
                PowerMenuMoveDisplay = ReadString(obj, "powerMenuMoveDisplay", Default.PowerMenuMoveDisplay),
                PowerMenuQuit = ReadString(obj, "powerMenuQuit", Default.PowerMenuQuit),
                ErrorRendererAutoStartNotFound = ReadString(obj, "errorRendererAutoStartNotFound", Default.ErrorRendererAutoStartNotFound),
                TrayTooltip = ReadString(obj, "trayTooltip", Default.TrayTooltip),
                TrayOpenChat = ReadString(obj, "trayOpenChat", Default.TrayOpenChat),
                TrayOpenSettings = ReadString(obj, "trayOpenSettings", Default.TrayOpenSettings),
                TrayStartRenderer = ReadString(obj, "trayStartRenderer", Default.TrayStartRenderer),
                TrayStopRenderer = ReadString(obj, "trayStopRenderer", Default.TrayStopRenderer),
                TrayExit = ReadString(obj, "trayExit", Default.TrayExit),
                TrayDisplayMenu = ReadString(obj, "trayDisplayMenu", Default.TrayDisplayMenu),
                TrayDisplayRoom = ReadString(obj, "trayDisplayRoom", Default.TrayDisplayRoom),
                TrayDisplayWallpaper = ReadString(obj, "trayDisplayWallpaper", Default.TrayDisplayWallpaper),
                TrayDisplayMascot = ReadString(obj, "trayDisplayMascot", Default.TrayDisplayMascot),
                TrayMoveDisplay = ReadString(obj, "trayMoveDisplay", Default.TrayMoveDisplay),
                TrayHiddenNoticeTitle = ReadString(obj, "trayHiddenNoticeTitle", Default.TrayHiddenNoticeTitle),
                TrayHiddenNotice = ReadString(obj, "trayHiddenNotice", Default.TrayHiddenNotice),
                ExitWaitingRenderer = ReadString(obj, "exitWaitingRenderer", Default.ExitWaitingRenderer),


                DevImageDialogTitle = ReadString(obj, "devImageDialogTitle", Default.DevImageDialogTitle),
                DevImageDialogFilter = ReadString(obj, "devImageDialogFilter", Default.DevImageDialogFilter),
                DevImageLoadFailed = ReadString(obj, "devImageLoadFailed", Default.DevImageLoadFailed),
                DevImageSaveFailed = ReadString(obj, "devImageSaveFailed", Default.DevImageSaveFailed),

                DevIntentResultTemplate = ReadString(obj, "devIntentResultTemplate", Default.DevIntentResultTemplate),

                McpSectionTitle = ReadString(obj, "mcpSectionTitle", Default.McpSectionTitle),
                McpSectionDescription = ReadString(obj, "mcpSectionDescription", Default.McpSectionDescription),
                McpAddServerButton = ReadString(obj, "mcpAddServerButton", Default.McpAddServerButton),
                McpServersEmptyMessage = ReadString(obj, "mcpServersEmptyMessage", Default.McpServersEmptyMessage),
                McpServerStatusRunning = ReadString(obj, "mcpServerStatusRunning", Default.McpServerStatusRunning),
                McpServerStatusStarting = ReadString(obj, "mcpServerStatusStarting", Default.McpServerStatusStarting),
                McpServerStatusStopped = ReadString(obj, "mcpServerStatusStopped", Default.McpServerStatusStopped),
                McpServerStatusError = ReadString(obj, "mcpServerStatusError", Default.McpServerStatusError),
                McpServerToolCountTemplate = ReadString(obj, "mcpServerToolCountTemplate", Default.McpServerToolCountTemplate),
                McpServerEditButton = ReadString(obj, "mcpServerEditButton", Default.McpServerEditButton),
                McpServerTestButton = ReadString(obj, "mcpServerTestButton", Default.McpServerTestButton),
                McpServerTestingButton = ReadString(obj, "mcpServerTestingButton", Default.McpServerTestingButton),
                McpServerRestartButton = ReadString(obj, "mcpServerRestartButton", Default.McpServerRestartButton),
                McpServerDeleteButton = ReadString(obj, "mcpServerDeleteButton", Default.McpServerDeleteButton),
                McpServerTestSuccessTemplate = ReadString(obj, "mcpServerTestSuccessTemplate", Default.McpServerTestSuccessTemplate),
                McpServerMessagesHeader = ReadString(obj, "mcpServerMessagesHeader", Default.McpServerMessagesHeader),
                McpServerMessagesEmpty = ReadString(obj, "mcpServerMessagesEmpty", Default.McpServerMessagesEmpty),
                McpServerLastToolFailureTemplate = ReadString(obj, "mcpServerLastToolFailureTemplate", Default.McpServerLastToolFailureTemplate),
                McpServerDeleteConfirmTitle = ReadString(obj, "mcpServerDeleteConfirmTitle", Default.McpServerDeleteConfirmTitle),
                McpServerDeleteConfirmTemplate = ReadString(obj, "mcpServerDeleteConfirmTemplate", Default.McpServerDeleteConfirmTemplate),
                McpToolsHeading = ReadString(obj, "mcpToolsHeading", Default.McpToolsHeading),
                McpToolsDescription = ReadString(obj, "mcpToolsDescription", Default.McpToolsDescription),
                McpToolsEmptyMessage = ReadString(obj, "mcpToolsEmptyMessage", Default.McpToolsEmptyMessage),
                McpToolHintReadOnly = ReadString(obj, "mcpToolHintReadOnly", Default.McpToolHintReadOnly),
                McpToolHintNotReadOnly = ReadString(obj, "mcpToolHintNotReadOnly", Default.McpToolHintNotReadOnly),
                McpPolicyAsk = ReadString(obj, "mcpPolicyAsk", Default.McpPolicyAsk),
                McpPolicyAllowForSession = ReadString(obj, "mcpPolicyAllowForSession", Default.McpPolicyAllowForSession),
                McpPolicyDeny = ReadString(obj, "mcpPolicyDeny", Default.McpPolicyDeny),
                McpEditorAddTitle = ReadString(obj, "mcpEditorAddTitle", Default.McpEditorAddTitle),
                McpEditorEditTitle = ReadString(obj, "mcpEditorEditTitle", Default.McpEditorEditTitle),
                McpEditorNameLabel = ReadString(obj, "mcpEditorNameLabel", Default.McpEditorNameLabel),
                McpEditorNameHint = ReadString(obj, "mcpEditorNameHint", Default.McpEditorNameHint),
                McpEditorCommandLabel = ReadString(obj, "mcpEditorCommandLabel", Default.McpEditorCommandLabel),
                McpEditorCommandHint = ReadString(obj, "mcpEditorCommandHint", Default.McpEditorCommandHint),
                McpEditorArgsLabel = ReadString(obj, "mcpEditorArgsLabel", Default.McpEditorArgsLabel),
                McpEditorArgsHint = ReadString(obj, "mcpEditorArgsHint", Default.McpEditorArgsHint),
                McpEditorEnvLabel = ReadString(obj, "mcpEditorEnvLabel", Default.McpEditorEnvLabel),
                McpEditorEnvHint = ReadString(obj, "mcpEditorEnvHint", Default.McpEditorEnvHint),
                McpEditorEnvNamePlaceholder = ReadString(obj, "mcpEditorEnvNamePlaceholder", Default.McpEditorEnvNamePlaceholder),
                McpEditorEnvStoredBadge = ReadString(obj, "mcpEditorEnvStoredBadge", Default.McpEditorEnvStoredBadge),
                McpEditorEnvAddButton = ReadString(obj, "mcpEditorEnvAddButton", Default.McpEditorEnvAddButton),
                McpEditorEnvRemoveButton = ReadString(obj, "mcpEditorEnvRemoveButton", Default.McpEditorEnvRemoveButton),
                McpEditorEnabledCheck = ReadString(obj, "mcpEditorEnabledCheck", Default.McpEditorEnabledCheck),
                McpEditorSaveButton = ReadString(obj, "mcpEditorSaveButton", Default.McpEditorSaveButton),
                McpEditorCancelButton = ReadString(obj, "mcpEditorCancelButton", Default.McpEditorCancelButton),
                McpEditorConfirmTitle = ReadString(obj, "mcpEditorConfirmTitle", Default.McpEditorConfirmTitle),
                McpEditorConfirmTemplate = ReadString(obj, "mcpEditorConfirmTemplate", Default.McpEditorConfirmTemplate),
                McpEditorEnvNone = ReadString(obj, "mcpEditorEnvNone", Default.McpEditorEnvNone),
                McpErrorEmptyName = ReadString(obj, "mcpErrorEmptyName", Default.McpErrorEmptyName),
                McpErrorInvalidName = ReadString(obj, "mcpErrorInvalidName", Default.McpErrorInvalidName),
                McpErrorDuplicateName = ReadString(obj, "mcpErrorDuplicateName", Default.McpErrorDuplicateName),
                McpErrorEmptyCommand = ReadString(obj, "mcpErrorEmptyCommand", Default.McpErrorEmptyCommand),
                McpErrorForbiddenChars = ReadString(obj, "mcpErrorForbiddenChars", Default.McpErrorForbiddenChars),
                McpErrorInvalidEnvName = ReadString(obj, "mcpErrorInvalidEnvName", Default.McpErrorInvalidEnvName),
                McpErrorDuplicateEnvName = ReadString(obj, "mcpErrorDuplicateEnvName", Default.McpErrorDuplicateEnvName),
                McpErrorSaveFailed = ReadString(obj, "mcpErrorSaveFailed", Default.McpErrorSaveFailed),
                McpErrorServerExitedWithCodeAndDetailTemplate = ReadString(obj, "mcpErrorServerExitedWithCodeAndDetailTemplate", Default.McpErrorServerExitedWithCodeAndDetailTemplate),
                McpErrorServerExitedWithCodeTemplate = ReadString(obj, "mcpErrorServerExitedWithCodeTemplate", Default.McpErrorServerExitedWithCodeTemplate),
                McpErrorServerExitedWithDetailTemplate = ReadString(obj, "mcpErrorServerExitedWithDetailTemplate", Default.McpErrorServerExitedWithDetailTemplate),
                McpErrorServerExited = ReadString(obj, "mcpErrorServerExited", Default.McpErrorServerExited),
                McpErrorStartFailedWithDetailTemplate = ReadString(obj, "mcpErrorStartFailedWithDetailTemplate", Default.McpErrorStartFailedWithDetailTemplate),
                McpErrorStartFailed = ReadString(obj, "mcpErrorStartFailed", Default.McpErrorStartFailed),
                McpErrorStartTimeoutTemplate = ReadString(obj, "mcpErrorStartTimeoutTemplate", Default.McpErrorStartTimeoutTemplate),
                McpErrorPingTimeoutTemplate = ReadString(obj, "mcpErrorPingTimeoutTemplate", Default.McpErrorPingTimeoutTemplate),

                ModelsSectionTitle = ReadString(obj, "modelsSectionTitle", Default.ModelsSectionTitle),
                ModelsSectionDescription = ReadString(obj, "modelsSectionDescription", Default.ModelsSectionDescription),
                ModelsAddVrmButton = ReadString(obj, "modelsAddVrmButton", Default.ModelsAddVrmButton),
                ModelsAddingVrmButton = ReadString(obj, "modelsAddingVrmButton", Default.ModelsAddingVrmButton),
                ModelsOpenPersonasFolderButton = ReadString(obj, "modelsOpenPersonasFolderButton", Default.ModelsOpenPersonasFolderButton),
                ModelsTypeBundled = ReadString(obj, "modelsTypeBundled", Default.ModelsTypeBundled),
                ModelsTypeAdded = ReadString(obj, "modelsTypeAdded", Default.ModelsTypeAdded),
                ModelsActiveBadge = ReadString(obj, "modelsActiveBadge", Default.ModelsActiveBadge),
                ModelsStartupRadioTooltip = ReadString(obj, "modelsStartupRadioTooltip", Default.ModelsStartupRadioTooltip),
                ModelsPersonaLabel = ReadString(obj, "modelsPersonaLabel", Default.ModelsPersonaLabel),
                ModelsDeleteButton = ReadString(obj, "modelsDeleteButton", Default.ModelsDeleteButton),
                ModelsIconButton = ReadString(obj, "modelsIconButton", Default.ModelsIconButton),
                ModelsIconClearButton = ReadString(obj, "modelsIconClearButton", Default.ModelsIconClearButton),
                ModelsIconTooltip = ReadString(obj, "modelsIconTooltip", Default.ModelsIconTooltip),
                ModelsIconDialogTitle = ReadString(obj, "modelsIconDialogTitle", Default.ModelsIconDialogTitle),
                ModelsIconDialogFilter = ReadString(obj, "modelsIconDialogFilter", Default.ModelsIconDialogFilter),
                ModelsErrorInvalidIcon = ReadString(obj, "modelsErrorInvalidIcon", Default.ModelsErrorInvalidIcon),
                ModelsLookButton = ReadString(obj, "modelsLookButton", Default.ModelsLookButton),
                ModelsLookTooltip = ReadString(obj, "modelsLookTooltip", Default.ModelsLookTooltip),
                PersonaLookTitleTemplate = ReadString(obj, "personaLookTitleTemplate", Default.PersonaLookTitleTemplate),
                PersonaLookDescription = ReadString(obj, "personaLookDescription", Default.PersonaLookDescription),
                PersonaLookColorsHeading = ReadString(obj, "personaLookColorsHeading", Default.PersonaLookColorsHeading),
                PersonaLookPresetLabel = ReadString(obj, "personaLookPresetLabel", Default.PersonaLookPresetLabel),
                PersonaLookPresetDefault = ReadString(obj, "personaLookPresetDefault", Default.PersonaLookPresetDefault),
                PersonaLookPresetYozakura = ReadString(obj, "personaLookPresetYozakura", Default.PersonaLookPresetYozakura),
                PersonaLookPresetDeepsea = ReadString(obj, "personaLookPresetDeepsea", Default.PersonaLookPresetDeepsea),
                PersonaLookPresetForest = ReadString(obj, "personaLookPresetForest", Default.PersonaLookPresetForest),
                PersonaLookPresetSilver = ReadString(obj, "personaLookPresetSilver", Default.PersonaLookPresetSilver),
                PersonaLookPresetCustom = ReadString(obj, "personaLookPresetCustom", Default.PersonaLookPresetCustom),
                PersonaLookColorsHint = ReadString(obj, "personaLookColorsHint", Default.PersonaLookColorsHint),
                PersonaLookGoldLabel = ReadString(obj, "personaLookGoldLabel", Default.PersonaLookGoldLabel),
                PersonaLookBackgroundLabel = ReadString(obj, "personaLookBackgroundLabel", Default.PersonaLookBackgroundLabel),
                PersonaLookSidebarLabel = ReadString(obj, "personaLookSidebarLabel", Default.PersonaLookSidebarLabel),
                PersonaLookBandLabel = ReadString(obj, "personaLookBandLabel", Default.PersonaLookBandLabel),
                PersonaLookOuterLabel = ReadString(obj, "personaLookOuterLabel", Default.PersonaLookOuterLabel),
                PersonaLookIconsHeading = ReadString(obj, "personaLookIconsHeading", Default.PersonaLookIconsHeading),
                PersonaLookPowerIconLabel = ReadString(obj, "personaLookPowerIconLabel", Default.PersonaLookPowerIconLabel),
                PersonaLookSettingsIconLabel = ReadString(obj, "personaLookSettingsIconLabel", Default.PersonaLookSettingsIconLabel),
                PersonaLookChatIconLabel = ReadString(obj, "personaLookChatIconLabel", Default.PersonaLookChatIconLabel),
                PersonaLookShapeDefault = ReadString(obj, "personaLookShapeDefault", Default.PersonaLookShapeDefault),
                PersonaLookShapeMoon = ReadString(obj, "personaLookShapeMoon", Default.PersonaLookShapeMoon),
                PersonaLookShapeStar = ReadString(obj, "personaLookShapeStar", Default.PersonaLookShapeStar),
                PersonaLookShapeHeart = ReadString(obj, "personaLookShapeHeart", Default.PersonaLookShapeHeart),
                PersonaLookShapeSparkle = ReadString(obj, "personaLookShapeSparkle", Default.PersonaLookShapeSparkle),
                PersonaLookShapeSliders = ReadString(obj, "personaLookShapeSliders", Default.PersonaLookShapeSliders),
                PersonaLookShapeRoundBubble = ReadString(obj, "personaLookShapeRoundBubble", Default.PersonaLookShapeRoundBubble),
                PersonaLookShapeLetter = ReadString(obj, "personaLookShapeLetter", Default.PersonaLookShapeLetter),
                PersonaLookShapeCustom = ReadString(obj, "personaLookShapeCustom", Default.PersonaLookShapeCustom),
                PersonaLookCustomPathHint = ReadString(obj, "personaLookCustomPathHint", Default.PersonaLookCustomPathHint),
                PersonaLookPicturesHeading = ReadString(obj, "personaLookPicturesHeading", Default.PersonaLookPicturesHeading),
                PersonaLookAppIconLabel = ReadString(obj, "personaLookAppIconLabel", Default.PersonaLookAppIconLabel),
                PersonaLookAppIconHint = ReadString(obj, "personaLookAppIconHint", Default.PersonaLookAppIconHint),
                PersonaLookFaceLabel = ReadString(obj, "personaLookFaceLabel", Default.PersonaLookFaceLabel),
                PersonaLookFaceHint = ReadString(obj, "personaLookFaceHint", Default.PersonaLookFaceHint),
                PersonaLookBackgroundImageLabel = ReadString(obj, "personaLookBackgroundImageLabel", Default.PersonaLookBackgroundImageLabel),
                PersonaLookOpacityLabel = ReadString(obj, "personaLookOpacityLabel", Default.PersonaLookOpacityLabel),
                PersonaLookChooseButton = ReadString(obj, "personaLookChooseButton", Default.PersonaLookChooseButton),
                PersonaLookRemoveButton = ReadString(obj, "personaLookRemoveButton", Default.PersonaLookRemoveButton),
                PersonaLookPictureNone = ReadString(obj, "personaLookPictureNone", Default.PersonaLookPictureNone),
                PersonaLookPictureUser = ReadString(obj, "personaLookPictureUser", Default.PersonaLookPictureUser),
                PersonaLookPictureBundled = ReadString(obj, "personaLookPictureBundled", Default.PersonaLookPictureBundled),
                PersonaLookPictureNew = ReadString(obj, "personaLookPictureNew", Default.PersonaLookPictureNew),
                PersonaLookPictureRemoved = ReadString(obj, "personaLookPictureRemoved", Default.PersonaLookPictureRemoved),
                PersonaLookPreviewHeading = ReadString(obj, "personaLookPreviewHeading", Default.PersonaLookPreviewHeading),
                PersonaLookPreviewMessage = ReadString(obj, "personaLookPreviewMessage", Default.PersonaLookPreviewMessage),
                PersonaLookPreviewSidebar = ReadString(obj, "personaLookPreviewSidebar", Default.PersonaLookPreviewSidebar),
                PersonaLookResetButton = ReadString(obj, "personaLookResetButton", Default.PersonaLookResetButton),
                PersonaLookSaveButton = ReadString(obj, "personaLookSaveButton", Default.PersonaLookSaveButton),
                PersonaLookCancelButton = ReadString(obj, "personaLookCancelButton", Default.PersonaLookCancelButton),
                PersonaLookErrorGold = ReadString(obj, "personaLookErrorGold", Default.PersonaLookErrorGold),
                PersonaLookErrorBackground = ReadString(obj, "personaLookErrorBackground", Default.PersonaLookErrorBackground),
                PersonaLookErrorSidebar = ReadString(obj, "personaLookErrorSidebar", Default.PersonaLookErrorSidebar),
                PersonaLookErrorBand = ReadString(obj, "personaLookErrorBand", Default.PersonaLookErrorBand),
                PersonaLookErrorOuter = ReadString(obj, "personaLookErrorOuter", Default.PersonaLookErrorOuter),
                PersonaLookErrorIconTemplate = ReadString(obj, "personaLookErrorIconTemplate", Default.PersonaLookErrorIconTemplate),
                PersonaLookErrorSaveFailed = ReadString(obj, "personaLookErrorSaveFailed", Default.PersonaLookErrorSaveFailed),
                PersonaProfileHeading = ReadString(obj, "personaProfileHeading", Default.PersonaProfileHeading),
                PersonaProfileNameLabel = ReadString(obj, "personaProfileNameLabel", Default.PersonaProfileNameLabel),
                PersonaProfileDescriptionLabel = ReadString(obj, "personaProfileDescriptionLabel", Default.PersonaProfileDescriptionLabel),
                PersonaProfileDescriptionHint = ReadString(obj, "personaProfileDescriptionHint", Default.PersonaProfileDescriptionHint),
                PersonaProfileTraitsLabel = ReadString(obj, "personaProfileTraitsLabel", Default.PersonaProfileTraitsLabel),
                PersonaProfileTraitsHint = ReadString(obj, "personaProfileTraitsHint", Default.PersonaProfileTraitsHint),
                PersonaTraitFriendliness = ReadString(obj, "personaTraitFriendliness", Default.PersonaTraitFriendliness),
                PersonaTraitCalmness = ReadString(obj, "personaTraitCalmness", Default.PersonaTraitCalmness),
                PersonaTraitCuriosity = ReadString(obj, "personaTraitCuriosity", Default.PersonaTraitCuriosity),
                PersonaTraitEnergy = ReadString(obj, "personaTraitEnergy", Default.PersonaTraitEnergy),
                PersonaTraitPoliteness = ReadString(obj, "personaTraitPoliteness", Default.PersonaTraitPoliteness),
                PersonaProfileTopicsLabel = ReadString(obj, "personaProfileTopicsLabel", Default.PersonaProfileTopicsLabel),
                PersonaProfileTopicsHint = ReadString(obj, "personaProfileTopicsHint", Default.PersonaProfileTopicsHint),
                PersonaProfileLoadBundledButton = ReadString(obj, "personaProfileLoadBundledButton", Default.PersonaProfileLoadBundledButton),
                PersonaProfileLoadBundledHint = ReadString(obj, "personaProfileLoadBundledHint", Default.PersonaProfileLoadBundledHint),
                PersonaMemoryLabel = ReadString(obj, "personaMemoryLabel", Default.PersonaMemoryLabel),
                PersonaMemoryOpenButton = ReadString(obj, "personaMemoryOpenButton", Default.PersonaMemoryOpenButton),
                PersonaMemoryHint = ReadString(obj, "personaMemoryHint", Default.PersonaMemoryHint),
                PersonaProfileErrorName = ReadString(obj, "personaProfileErrorName", Default.PersonaProfileErrorName),
                PersonaProfileErrorDescription = ReadString(obj, "personaProfileErrorDescription", Default.PersonaProfileErrorDescription),
                PersonaProfileErrorTopics = ReadString(obj, "personaProfileErrorTopics", Default.PersonaProfileErrorTopics),
                PersonaProfileErrorSaveFailed = ReadString(obj, "personaProfileErrorSaveFailed", Default.PersonaProfileErrorSaveFailed),
                PersonaLookAppearanceHeading = ReadString(obj, "personaLookAppearanceHeading", Default.PersonaLookAppearanceHeading),
                ModelsUnityStoppedNote = ReadString(obj, "modelsUnityStoppedNote", Default.ModelsUnityStoppedNote),
                ModelsOfflineStartupSavedMessage = ReadString(obj, "modelsOfflineStartupSavedMessage", Default.ModelsOfflineStartupSavedMessage),
                ModelsBusyMessage = ReadString(obj, "modelsBusyMessage", Default.ModelsBusyMessage),
                ModelsAddDialogTitle = ReadString(obj, "modelsAddDialogTitle", Default.ModelsAddDialogTitle),
                ModelsAddDialogFilter = ReadString(obj, "modelsAddDialogFilter", Default.ModelsAddDialogFilter),
                ModelsNameDialogTitle = ReadString(obj, "modelsNameDialogTitle", Default.ModelsNameDialogTitle),
                ModelsNameDialogLabel = ReadString(obj, "modelsNameDialogLabel", Default.ModelsNameDialogLabel),
                ModelsNameDialogHint = ReadString(obj, "modelsNameDialogHint", Default.ModelsNameDialogHint),
                ModelsNameDialogOkButton = ReadString(obj, "modelsNameDialogOkButton", Default.ModelsNameDialogOkButton),
                ModelsNameDialogCancelButton = ReadString(obj, "modelsNameDialogCancelButton", Default.ModelsNameDialogCancelButton),
                ModelsNameDialogEmptyError = ReadString(obj, "modelsNameDialogEmptyError", Default.ModelsNameDialogEmptyError),
                ModelsDeleteConfirmTitle = ReadString(obj, "modelsDeleteConfirmTitle", Default.ModelsDeleteConfirmTitle),
                ModelsDeleteConfirmTemplate = ReadString(obj, "modelsDeleteConfirmTemplate", Default.ModelsDeleteConfirmTemplate),
                ModelsErrorFileNotFound = ReadString(obj, "modelsErrorFileNotFound", Default.ModelsErrorFileNotFound),
                ModelsErrorInvalidVrm = ReadString(obj, "modelsErrorInvalidVrm", Default.ModelsErrorInvalidVrm),
                ModelsErrorNotHumanoid = ReadString(obj, "modelsErrorNotHumanoid", Default.ModelsErrorNotHumanoid),
                ModelsErrorTooLarge = ReadString(obj, "modelsErrorTooLarge", Default.ModelsErrorTooLarge),
                ModelsErrorDuplicateId = ReadString(obj, "modelsErrorDuplicateId", Default.ModelsErrorDuplicateId),
                ModelsErrorUnityTimeout = ReadString(obj, "modelsErrorUnityTimeout", Default.ModelsErrorUnityTimeout),
                ModelsErrorUnsupportedUnity = ReadString(obj, "modelsErrorUnsupportedUnity", Default.ModelsErrorUnsupportedUnity),
                ModelsErrorUnityProtocol = ReadString(obj, "modelsErrorUnityProtocol", Default.ModelsErrorUnityProtocol),
                ModelsErrorCannotRemoveBundled = ReadString(obj, "modelsErrorCannotRemoveBundled", Default.ModelsErrorCannotRemoveBundled),
                ModelsErrorFileCopyFailed = ReadString(obj, "modelsErrorFileCopyFailed", Default.ModelsErrorFileCopyFailed),
                ModelsErrorSaveFailed = ReadString(obj, "modelsErrorSaveFailed", Default.ModelsErrorSaveFailed),
                ModelsErrorSwitchNotPossible = ReadString(obj, "modelsErrorSwitchNotPossible", Default.ModelsErrorSwitchNotPossible),
                ModelsErrorSwitchUnityUnavailable = ReadString(obj, "modelsErrorSwitchUnityUnavailable", Default.ModelsErrorSwitchUnityUnavailable),
                ModelsErrorSwitchFailed = ReadString(obj, "modelsErrorSwitchFailed", Default.ModelsErrorSwitchFailed),
                ModelsLoadFailedPrefixTemplate = ReadString(obj, "modelsLoadFailedPrefixTemplate", Default.ModelsLoadFailedPrefixTemplate)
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

    public string FormatRendererRestarting(TimeSpan delay) =>
        DevRendererRestartingTemplate.Replace("{seconds}",
            Math.Max(1, (int)Math.Ceiling(delay.TotalSeconds)).ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);

    public string FormatFatalErrorDialog(string path) =>
        FatalErrorDialogTemplate.Replace("{path}", path, StringComparison.Ordinal);

    public string FormatErrorRendererExited(int exitCode) =>
        ErrorRendererExitedTemplate.Replace("{exitCode}", exitCode.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);

    public string FormatRendererStartFailedDialog(string detail) =>
        DevRendererStartFailedDialogTemplate.Replace("{detail}", detail ?? string.Empty, StringComparison.Ordinal);

    public string FormatIntentResult(string? status, string? reason, string? furnitureId)
    {
        string reasonPart = string.IsNullOrEmpty(reason) ? string.Empty : $" / {reason}";
        string seatPart = string.IsNullOrEmpty(furnitureId) ? string.Empty : $" ({furnitureId})";
        return DevIntentResultTemplate
            .Replace("{status}", status ?? string.Empty, StringComparison.Ordinal)
            .Replace("{reason}", reasonPart, StringComparison.Ordinal)
            .Replace("{seat}", seatPart, StringComparison.Ordinal);
    }

    public string FormatMcpServerToolCount(int count) =>
        McpServerToolCountTemplate.Replace("{count}", count.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);

    public string FormatMcpDeleteConfirm(string serverName) =>
        McpServerDeleteConfirmTemplate.Replace("{name}", serverName ?? string.Empty, StringComparison.Ordinal);

    public string FormatMcpSaveConfirm(string name, string commandLine, IReadOnlyList<string> envNames)
    {
        string envText = envNames is { Count: > 0 } ? string.Join(", ", envNames) : McpEditorEnvNone;
        return McpEditorConfirmTemplate
            .Replace("{name}", name ?? string.Empty, StringComparison.Ordinal)
            .Replace("{commandLine}", commandLine ?? string.Empty, StringComparison.Ordinal)
            .Replace("{envNames}", envText, StringComparison.Ordinal);
    }

    public string FormatMcpValidationError(McpValidationErrorKind kind) => kind switch
    {
        McpValidationErrorKind.EmptyName => McpErrorEmptyName,
        McpValidationErrorKind.InvalidName => McpErrorInvalidName,
        McpValidationErrorKind.DuplicateName => McpErrorDuplicateName,
        McpValidationErrorKind.EmptyCommand => McpErrorEmptyCommand,
        McpValidationErrorKind.ForbiddenCommandCharacters => McpErrorForbiddenChars,
        McpValidationErrorKind.ForbiddenArgumentCharacters => McpErrorForbiddenChars,
        McpValidationErrorKind.InvalidEnvName => McpErrorInvalidEnvName,
        McpValidationErrorKind.DuplicateEnvName => McpErrorDuplicateEnvName,
        _ => McpErrorSaveFailed
    };

    public string FormatMcpServerExitedWithCodeAndDetail(int exitCode, string detail) =>
        McpErrorServerExitedWithCodeAndDetailTemplate
            .Replace("{exitCode}", exitCode.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{detail}", detail ?? string.Empty, StringComparison.Ordinal);

    public string FormatMcpServerExitedWithCode(int exitCode) =>
        McpErrorServerExitedWithCodeTemplate
            .Replace("{exitCode}", exitCode.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);

    public string FormatMcpServerExitedWithDetail(string detail) =>
        McpErrorServerExitedWithDetailTemplate
            .Replace("{detail}", detail ?? string.Empty, StringComparison.Ordinal);

    public string FormatMcpStartFailedWithDetail(string detail) =>
        McpErrorStartFailedWithDetailTemplate
            .Replace("{detail}", detail ?? string.Empty, StringComparison.Ordinal);

    public string FormatMcpStartTimeout(TimeSpan timeout) =>
        McpErrorStartTimeoutTemplate
            .Replace("{seconds}", timeout.TotalSeconds.ToString("0.#", CultureInfo.InvariantCulture), StringComparison.Ordinal);

    public string FormatMcpPingTimeout(TimeSpan timeout) =>
        McpErrorPingTimeoutTemplate
            .Replace("{seconds}", timeout.TotalSeconds.ToString("0.#", CultureInfo.InvariantCulture), StringComparison.Ordinal);

    public string FormatMcpTestSuccess(int toolCount, long elapsedMs) =>
        McpServerTestSuccessTemplate
            .Replace("{count}", toolCount.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{elapsedMs}", Math.Max(0, elapsedMs).ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);

    public string FormatMcpLastToolFailure(string toolName, DateTimeOffset timestamp) =>
        McpServerLastToolFailureTemplate
            .Replace("{toolName}", toolName ?? string.Empty, StringComparison.Ordinal)
            .Replace("{time}", timestamp.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture), StringComparison.Ordinal);

    public string FormatPersonaLookTitle(string personaName) =>
        PersonaLookTitleTemplate.Replace("{name}", personaName ?? string.Empty, StringComparison.Ordinal);

    // Error keys from PersonaLookEditor.Validate / PersonaLookStore.Save.
    public string FormatPersonaLookError(string errorKey) => errorKey switch
    {
        PersonaLookEditor.ErrorGold => PersonaLookErrorGold,
        PersonaLookEditor.ErrorBackground => PersonaLookErrorBackground,
        PersonaLookEditor.ErrorSidebar => PersonaLookErrorSidebar,
        PersonaLookEditor.ErrorBand => PersonaLookErrorBand,
        PersonaLookEditor.ErrorOuter => PersonaLookErrorOuter,
        PersonaLookEditor.ErrorPowerIcon => PersonaLookErrorIconTemplate.Replace("{name}", PersonaLookPowerIconLabel, StringComparison.Ordinal),
        PersonaLookEditor.ErrorSettingsIcon => PersonaLookErrorIconTemplate.Replace("{name}", PersonaLookSettingsIconLabel, StringComparison.Ordinal),
        PersonaLookEditor.ErrorChatIcon => PersonaLookErrorIconTemplate.Replace("{name}", PersonaLookChatIconLabel, StringComparison.Ordinal),
        PersonaProfileEditor.ErrorName => PersonaProfileErrorName,
        PersonaProfileEditor.ErrorDescription => PersonaProfileErrorDescription,
        PersonaProfileEditor.ErrorTopics => PersonaProfileErrorTopics,
        PersonaProfileEditor.ErrorSaveFailed => PersonaProfileErrorSaveFailed,
        _ => PersonaLookErrorSaveFailed,
    };

    public string PersonaLookPresetName(string presetId) => presetId switch
    {
        "default" => PersonaLookPresetDefault,
        "yozakura" => PersonaLookPresetYozakura,
        "deepsea" => PersonaLookPresetDeepsea,
        "forest" => PersonaLookPresetForest,
        "silver" => PersonaLookPresetSilver,
        _ => PersonaLookPresetCustom,
    };

    public string PersonaTraitName(string traitKey) => traitKey switch
    {
        "friendliness" => PersonaTraitFriendliness,
        "calmness" => PersonaTraitCalmness,
        "curiosity" => PersonaTraitCuriosity,
        "energy" => PersonaTraitEnergy,
        "politeness" => PersonaTraitPoliteness,
        _ => traitKey,
    };

    public string PersonaLookShapeName(string shapeId) => shapeId switch
    {
        "default" => PersonaLookShapeDefault,
        "moon" => PersonaLookShapeMoon,
        "star" => PersonaLookShapeStar,
        "heart" => PersonaLookShapeHeart,
        "sparkle" => PersonaLookShapeSparkle,
        "sliders" => PersonaLookShapeSliders,
        "roundBubble" => PersonaLookShapeRoundBubble,
        "letter" => PersonaLookShapeLetter,
        _ => PersonaLookShapeCustom,
    };

    public string FormatModelDeleteConfirm(string displayName) =>
        ModelsDeleteConfirmTemplate.Replace("{name}", displayName ?? string.Empty, StringComparison.Ordinal);

    public string FormatModelFailureReason(string? reason) => (reason ?? string.Empty).Trim() switch
    {
        Serene.Shared.Contract.RosterFailureReasons.FileNotFound => ModelsErrorFileNotFound,
        Serene.Shared.Contract.RosterFailureReasons.InvalidVrm => ModelsErrorInvalidVrm,
        Serene.Shared.Contract.RosterFailureReasons.NotHumanoid => ModelsErrorNotHumanoid,
        Serene.Shared.Contract.RosterFailureReasons.TooLarge => ModelsErrorTooLarge,
        Serene.Shared.Contract.RosterFailureReasons.DuplicateId => ModelsErrorDuplicateId,
        _ => ModelsErrorInvalidVrm
    };

    public string FormatModelLoadFailedNote(string? reason) =>
        ModelsLoadFailedPrefixTemplate.Replace("{reason}", FormatModelFailureReason(reason), StringComparison.Ordinal);

    public string FormatModelOperationError(ModelOperationResult result) => result.ErrorKind switch
    {
        ModelOperationErrorKind.FailureReason => FormatModelFailureReason(result.FailureReason),
        ModelOperationErrorKind.UnityTimeout => ModelsErrorUnityTimeout,
        ModelOperationErrorKind.UnsupportedUnityVersion => ModelsErrorUnsupportedUnity,
        ModelOperationErrorKind.UnityProtocolError => ModelsErrorUnityProtocol,
        ModelOperationErrorKind.CannotRemoveBundled => ModelsErrorCannotRemoveBundled,
        ModelOperationErrorKind.InvalidDisplayName => ModelsNameDialogEmptyError,
        ModelOperationErrorKind.FileCopyFailed => ModelsErrorFileCopyFailed,
        ModelOperationErrorKind.InvalidIcon => ModelsErrorInvalidIcon,
        ModelOperationErrorKind.ModelSwitchFailed => FormatModelSwitchFailureReason(result.FailureReason),
        _ => ModelsErrorSaveFailed
    };

    public string FormatModelSwitchFailureReason(string? reason) => (reason ?? string.Empty).Trim() switch
    {
        Serene.Shared.Contract.ResultReasons.NotPossible => ModelsErrorSwitchNotPossible,
        Serene.Shared.Contract.ResultReasons.UnityUnavailable => ModelsErrorSwitchUnityUnavailable,
        _ => ModelsErrorSwitchFailed
    };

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
