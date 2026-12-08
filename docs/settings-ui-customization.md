# 設定ウィンドウの操作・見た目と文言の差し替えガイド

更新日: 2026-12-08

Serene の設定ウィンドウは、会話ウィンドウから「状態の確認」と「開発者向けの操作（3D 表示・表情テスト・壁紙・画像選択・設定フォルダー）」を分離した別ウィンドウです。  
会話画面の見た目と文言の差し替えは [会話画面の見た目と文言の差し替えガイド](chat-ui-customization.md) を参照してください。

## 開き方とウィンドウの動き

- 会話ウィンドウ右上の **歯車ボタン** を押すと設定ウィンドウが開きます。
- すでに開いているときに歯車ボタンを押すと、2 つ目は作らずに開いている設定ウィンドウを前面に出します。
- 設定ウィンドウを閉じてもアプリは終了しません。会話ウィンドウを閉じると、設定ウィンドウも一緒に閉じます。
- 左側のサイドバーはマウスクリックのほか、キーボードの上下キーと Enter でも選べます。

## 画面の項目

| サイドバー項目 | 内容 |
|---|---|
| 状態 | AI 処理（Agent）、3D 表示（Unity・契約の版）、AI の接続先（Gemini とモデル名）、MCP サーバー、いまの人格・モデル、直近のエラーを表示します。「ログのフォルダーを開く」「AI 処理を再起動」ボタンがあります |
| AI の接続 | 準備中 |
| モデルと人格 | 準備中 |
| MCP サーバー | 準備中 |
| 開発者向け | 会話ウィンドウから移した操作をまとめています（3D を起動・終了、笑顔にする・解除、壁紙を適用・解除、画像を選ぶ、設定のフォルダーを開く、Intent 結果表示） |

## 見た目と文言を差し替えるファイル

| ファイルの場所 | 何を変えられるか |
|---|---|
| `desktop/Serene.App/Themes/Settings.xaml` | 背景色、サイドバーの選択・ホバー背景色、状態ランプの色、フォント、文字サイズ、余白、角丸、サイドバーのアイコン形状 |
| `desktop/Serene.App/Strings/Settings.ja.json` | ウィンドウのタイトル、サイドバーの項目名、状態のラベル・文言、開発者向けのボタン・状態メッセージ |

### 変更するときの約束

- **キー名は変えない**: `x:Key="..."` や JSON の左側のキー名は変更せず、値だけ書き換えてください。
- **プレースホルダーを消さない**: `{version}`、`{provider}`、`{model}`、`{total}`、`{running}`、`{persona}`、`{time}`、`{message}`、`{exitCode}`、`{status}`、`{reason}`、`{seat}`、`{detail}` は自動で値が差し込まれます。
- **読み込み失敗時は安全に既定値で動く**: `Strings/Settings.ja.json` が見つからない・書式が壊れている場合は、アプリ内蔵の既定文言にフォールバックします。

## 主な色と余白（`desktop/Serene.App/Themes/Settings.xaml`）

| 名前（`x:Key`） | 今の値 | 変えると何が変わるか |
|---|---|---|
| `SettingsWindowBackgroundColor` | `#FFFFFF` | ウィンドウ全体の背景色 |
| `SettingsSidebarBackgroundColor` | `#F7F8FA` | 左サイドバーの背景色 |
| `SettingsSidebarDividerColor` | `#E2E5EC` | サイドバーと右ペインの間の区切り線の色 |
| `SettingsSidebarItemHoverBackgroundColor` | `#EEF1F6` | サイドバー項目にマウスを乗せたときの薄い背景色（枠なし） |
| `SettingsSidebarItemSelectedBackgroundColor` | `#E7F0FA` | 選択中のサイドバー項目の薄い背景色（枠なし） |
| `SettingsStatusOkDotColor` | `#2E8B57` | 接続中・正常時の丸いランプの色（緑） |
| `SettingsStatusWarningDotColor` | `#C98A1C` | 起動中・再起動中・一部停止時の丸いランプの色（黄） |
| `SettingsStatusErrorDotColor` | `#C93B3B` | 停止・失敗・エラー時の丸いランプの色（赤） |
| `SettingsStatusNeutralDotColor` | `#7D8596` | 未設定・未接続時の丸いランプの色（灰） |
| `SettingsSidebarWidth` | `188` | 左サイドバーの幅 |
| `SettingsContentPadding` | `24,20` | 右ペインの内側の余白 |
| `SettingsSidebarItemPadding` | `10,9` | サイドバー項目の内側の余白 |

## 主な文言（`desktop/Serene.App/Strings/Settings.ja.json`）

| 名前（キー） | 今の文言 | 役割 |
|---|---|---|
| `windowTitle` | `Serene の設定` | 設定ウィンドウのタイトル |
| `navStatus` / `navAiConnection` / `navModelsPersonas` / `navMcpServers` / `navDeveloper` | `状態` / `AI の接続` / `モデルと人格` / `MCP サーバー` / `開発者向け` | 左サイドバーの 5 項目 |
| `comingSoonMessage` | `準備中` | 未実装タブの案内文 |
| `statusAgentLabel` 〜 `statusLastErrorLabel` | `AI 処理（Agent）` など | 状態一覧（S-1〜S-6）の項目名 |
| `openLogFolderButton` / `restartAgentButton` | `ログのフォルダーを開く` / `AI 処理を再起動` | 状態画面の操作ボタン |
| `devStartRendererButton` / `devStopRendererButton` | `3Dを起動` / `3Dを終了` | 開発者向け（D-1） |
| `devSmileButton` / `devResetSmileButton` | `笑顔にする` / `笑顔を解除` | 開発者向け（D-2） |
| `devApplyWallpaperButton` / `devCloseWallpaperButton` | `壁紙を適用` / `壁紙を解除` | 開発者向け（D-3） |
| `devChooseImageButton` | `画像を選ぶ` | 開発者向け（D-4） |
| `devOpenSettingsFolderButton` | `設定のフォルダーを開く` | 開発者向け（D-5） |
