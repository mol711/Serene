# 会話画面の見た目と文言の差し替えガイド（デザイン担当向け）

更新日: 2026-12-08

このページは、**プログラムの知識がなくても**会話画面の色・フォント・余白・文言を差し替えられるようにまとめた1ページガイドです。  
会話画面の見た目と文言を変えるときに編集するファイルは次の **2つだけ** です。設定ウィンドウ（「状態」と「開発者向け」のボタン群）の色・余白・文言は [設定ウィンドウの操作・見た目と文言の差し替えガイド](settings-ui-customization.md) を、キャラクターの性格や名前（人格）は [人格（キャラクター）の差し替えガイド](persona-customization.md) を見てください。

## 編集するファイル

| ファイルの場所 | 何を変えられるか | 編集に使うもの |
|---|---|---|
| `desktop/Serene.App/Themes/Chat.xaml` | 色、フォント、文字の大きさ、余白、角の丸さ、吹き出しの幅 | メモ帳、VS Code など（UTF-8 で保存） |
| `desktop/Serene.App/Strings/Chat.ja.json` | 名前、ボタンの文字、入力欄の案内、「考え中…」やエラーの文言 | メモ帳、VS Code など（UTF-8 で保存） |

## 変更するときの約束

- **名前（キー）は変えない**: `x:Key="..."` の中身や、JSON の左側（`"sendButton"` など）はアプリが探すための目印です。**値（右側やタグの間）だけ**を書き換えてください。
- **色は `#RRGGBB` 形式で書く**: 例 `#2F6396`（落ち着いた青）。透明度を付けたいときは `#AARRGGBB`（先頭2桁が透明度）も使えます。
- **余白は「左,上,右,下」または「左右,上下」**: 例 `12,9` は左右12・上下9、`0,0,0,10` は下だけ10の余白です。
- **`{path}` は消さない**: `logLocationTemplate` の中にある `{path}` には、ログファイルの場所が自動で入ります。
- **反映の確認**: ファイルを保存してからアプリを起動し直すと反映されます（`Themes/Chat.xaml` を変えた場合は、開発環境でビルドして起動すると反映されます）。

---

## 1. 見た目を変える: `desktop/Serene.App/Themes/Chat.xaml`

### 色（1. 色 セクション）

ファイル上部の `<Color x:Key="...">色コード</Color>` を書き換えると、該当する場所の色だけが変わります。初期配色は白を基調にしたシンプルなテーマです。

| 名前（`x:Key`） | 今の値 | 変えると何が変わるか |
|---|---|---|
| `ChatWindowBackgroundColor` | `#FFFFFF` | ウィンドウ全体の背景色 |
| `ChatHistoryBackgroundColor` | `#F7F8FA` | 会話の履歴が並ぶエリアの背景色 |
| `ChatEmptyHintTextColor` | `#596070` | 会話がまだないときの案内文の文字色 |
| `ChatHeaderBackgroundColor` | `#FFFFFF` | 画面一番上の状態バーの背景色 |
| `ChatHeaderBorderColor` | `#E2E5EC` | 状態バーの下の区切り線の色 |
| `ChatStatusTextColor` | `#1F2329` | 状態バーの文字色（「AI と接続中」など） |
| `ChatStatusLogPathTextColor` | `#4B5262` | 起動失敗時に出るログの場所の文字色 |
| `ChatStatusReadyDotColor` | `#2E8B57` | 接続中の丸いランプの色（緑） |
| `ChatStatusBusyDotColor` | `#C98A1C` | 起動中・再起動中の丸いランプの色（黄） |
| `ChatStatusErrorDotColor` | `#C93B3B` | 起動失敗・版不一致の丸いランプの色（赤） |
| `ChatStatusStoppedDotColor` | `#7D8596` | 停止中の丸いランプの色（灰） |
| `ChatUserBubbleBackgroundColor` | `#E7F0FA` | **自分の吹き出し**の背景色 |
| `ChatUserBubbleBorderColor` | `#C5D9EE` | **自分の吹き出し**の枠線の色 |
| `ChatUserBubbleTextColor` | `#1A222D` | **自分の吹き出し**の本文の文字色 |
| `ChatUserSenderTextColor` | `#2C4F75` | **自分の吹き出し**の名前（「あなた」）の文字色 |
| `ChatAssistantBubbleBackgroundColor` | `#FFFFFF` | **AI の吹き出し**の背景色 |
| `ChatAssistantBubbleBorderColor` | `#DCE1EA` | **AI の吹き出し**の枠線の色 |
| `ChatAssistantBubbleTextColor` | `#1F2329` | **AI の吹き出し**の本文の文字色 |
| `ChatAssistantSenderTextColor` | `#4B5262` | **AI の吹き出し**の名前（「もがな」）の文字色 |
| `ChatEmotionTagBackgroundColor` | `#EEF1F6` | AI の吹き出しに付く感情タグの背景色 |
| `ChatEmotionTagTextColor` | `#3E4656` | AI の吹き出しに付く感情タグの文字色 |
| `ChatThinkingBackgroundColor` | `#FFFFFF` | 返事待ち（「考え中…」）の枠の背景色 |
| `ChatThinkingBorderColor` | `#C5D9EE` | 返事待ちの枠線の色 |
| `ChatThinkingTextColor` | `#2C3E55` | 「考え中…」の文字色 |
| `ChatThinkingProgressColor` | `#2F6396` | 「考え中…」の下で動くバーの色 |
| `ChatThinkingProgressTrackColor` | `#E4EAF2` | 「考え中…」のバーの背景（溝）の色 |
| `ChatErrorBackgroundColor` | `#FDF0F0` | 失敗したときに出るエラー帯の背景色 |
| `ChatErrorBorderColor` | `#E3A3A3` | エラー帯の枠線の色 |
| `ChatErrorTextColor` | `#7A1F1F` | エラー帯の本文の文字色 |
| `ChatErrorCodeTextColor` | `#993636` | エラー帯に出る分類コードの文字色 |
| `ChatInputAreaBackgroundColor` | `#FFFFFF` | 入力欄まわりの土台の背景色 |
| `ChatInputAreaBorderColor` | `#E2E5EC` | 入力欄エリアの上の区切り線の色 |
| `ChatInputBackgroundColor` | `#FFFFFF` | 文字を打つ枠の内側の背景色 |
| `ChatInputBorderColor` | `#C9CFD9` | 入力枠のふだんの枠線の色 |
| `ChatInputFocusBorderColor` | `#2F6396` | 入力枠をクリックして入力中のときの枠線の色 |
| `ChatInputTextColor` | `#1F2329` | 入力した文字とカーソルの色 |
| `ChatInputPlaceholderColor` | `#6B7280` | 入力欄が空のときの薄い案内文字の色 |
| `ChatSendButtonBackgroundColor` | `#2F6396` | 送信ボタンの背景色 |
| `ChatSendButtonHoverBackgroundColor` | `#265380` | 送信ボタンにマウスを乗せたときの背景色 |
| `ChatSendButtonDisabledBackgroundColor` | `#DCE1EA` | 返事待ちなどで送信ボタンが押せないときの背景色 |
| `ChatSendButtonTextColor` | `#FFFFFF` | 送信ボタンの文字色 |
| `ChatSendButtonDisabledTextColor` | `#6B7280` | 送信ボタンが押せないときの文字色 |
| `ChatSecondaryButtonBackgroundColor` | `#F3F5F8` | 「再試行」などの補助ボタン（設定ウィンドウのボタンでも共通利用）の背景色 |
| `ChatSecondaryButtonHoverBackgroundColor` | `#E6EAF0` | 補助ボタンにマウスを乗せたときの背景色 |
| `ChatSecondaryButtonDisabledBackgroundColor` | `#F7F8FA` | 補助ボタンが押せないときの背景色 |
| `ChatSecondaryButtonBorderColor` | `#C9CFD9` | 補助ボタンの枠線の色 |
| `ChatSecondaryButtonTextColor` | `#1F2329` | 補助ボタンの文字色 |
| `ChatSecondaryButtonDisabledTextColor` | `#8C94A4` | 補助ボタンが押せないときの文字色 |
| `ChatIconButtonHoverBackgroundColor` | `#EEF1F6` | 右上の歯車ボタンにマウスを乗せたときの背景色 |
| `ChatIconButtonForegroundColor` | `#4B5262` | 右上の歯車ボタンのアイコン色 |
| `ChatIconButtonHoverForegroundColor` | `#1F2329` | 右上の歯車ボタンにマウスを乗せたときのアイコン色 |
| `ChatDevActionTextColor` | `#2F6396` | 設定ウィンドウ「開発者向け」の Intent 結果表示の文字色 |

### フォントと文字の大きさ（3. フォントと文字サイズ セクション）

| 名前（`x:Key`） | 今の値 | 変えると何が変わるか |
|---|---|---|
| `ChatFontFamily` | `Yu Gothic UI, Meiryo UI, Segoe UI` | 画面全体で使う書体（前から順にPCにある書体を使います） |
| `ChatMessageFontSize` | `14` | 吹き出しの本文と「考え中…」の文字サイズ |
| `ChatSenderFontSize` | `11` | 吹き出しの上に出る名前（「あなた」「もがな」）の文字サイズ |
| `ChatEmotionTagFontSize` | `11` | 感情タグの文字サイズ |
| `ChatInputFontSize` | `14` | 入力欄と入力案内の文字サイズ |
| `ChatButtonFontSize` | `13` | 送信ボタン・補助ボタンの文字サイズ |
| `ChatStatusFontSize` | `12` | 上部状態バーとログの場所の文字サイズ |
| `ChatErrorFontSize` | `13` | エラー帯の本文の文字サイズ |
| `ChatErrorCodeFontSize` | `11` | エラー帯の分類コードの文字サイズ |
| `ChatHintFontSize` | `13` | 履歴が空のときの案内文の文字サイズ |

### 余白・角丸・幅（4. 余白・角丸・幅 セクション）

| 名前（`x:Key`） | 今の値 | 変えると何が変わるか |
|---|---|---|
| `ChatHeaderPadding` | `14,10` | 上部状態バーの内側の余白 |
| `ChatHistoryPadding` | `16,14` | 会話履歴エリアの内側の余白 |
| `ChatBubblePadding` | `12,9` | 吹き出しの内側の余白 |
| `ChatBubbleMargin` | `0,0,0,10` | 吹き出しどうしの間隔（下の余白） |
| `ChatBubbleSenderMargin` | `0,0,0,4` | 名前と本文の間の余白 |
| `ChatBubbleCornerRadius` | `12` | 吹き出しの角の丸さ |
| `ChatBubbleMaxWidth` | `560` | 吹き出しの最大幅（長い文を折り返す幅） |
| `ChatEmotionTagPadding` | `6,1` | 感情タグの内側の余白 |
| `ChatEmotionTagCornerRadius` | `6` | 感情タグの角の丸さ |
| `ChatThinkingPadding` | `12,9` | 「考え中…」枠の内側の余白 |
| `ChatThinkingProgressHeight` | `4` | 「考え中…」バーの太さ（高さ） |
| `ChatErrorBannerPadding` | `12,9` | エラー帯の内側の余白 |
| `ChatErrorBannerMargin` | `14,0,14,10` | エラー帯の外側の余白 |
| `ChatErrorBannerCornerRadius` | `8` | エラー帯の角の丸さ |
| `ChatInputAreaPadding` | `14,10` | 入力欄エリア全体の内側の余白 |
| `ChatInputPadding` | `10,8` | 入力欄の内側の余白 |
| `ChatInputCornerRadius` | `8` | 入力欄の角の丸さ |
| `ChatInputMinHeight` / `ChatInputMaxHeight` | `42` / `120` | 入力欄の最小・最大の高さ |
| `ChatSendButtonPadding` | `18,9` | 送信ボタンの内側の余白 |
| `ChatSecondaryButtonPadding` | `12,6` | 補助ボタンの内側の余白 |
| `ChatButtonCornerRadius` | `8` | ボタンの角の丸さ |
| `ChatStatusDotSize` | `9` | 状態ランプの丸の大きさ |
| `ChatIconButtonSize` | `30` | 右上の歯車ボタンの大きさ |
| `ChatIconGlyphSize` | `16` | 右上の歯車アイコンの大きさ |

---

## 2. 文言を変える: `desktop/Serene.App/Strings/Chat.ja.json`

1行が1つの文言に対応しています。右側の `"..."` の中身だけを書き換えてください。

| 名前（キー） | 今の文言 | 変えると何が変わるか |
|---|---|---|
| `senderUser` | `あなた` | 自分の吹き出しの上に表示される名前 |
| `senderAssistant` | `もがな` | 人格の `persona.json` に `name` がないときの予備の AI 表示名（ふだんは `persona.json` の `name` を表示します。詳しくは [人格の差し替えガイド](persona-customization.md)） |
| `sendButton` | `送信` | 送信ボタンの文字 |
| `retryButton` | `再試行` | 失敗したときに出る再試行ボタンの文字 |
| `openSettingsButton` | `設定を開く` | 会話ウィンドウ右上の歯車ボタンのツールチップ・読み上げ名 |
| `restartAgentButton` | `AI を再起動` | 互換維持用のキー（再起動ボタンは設定ウィンドウの「状態」へ移動。表示文言は `Settings.ja.json` の `restartAgentButton`） |
| `developerSectionTitle` | `開発用` | 互換維持用のキー（開発用ボタンは設定ウィンドウの「開発者向け」へ移動。見出しは `Settings.ja.json` の `devSectionTitle`） |
| `inputPlaceholder` | `メッセージを入力（Enter で送信 / Shift+Enter で改行）` | 入力欄が空のときに薄く表示される案内 |
| `emptyHistoryMessage` | `メッセージを入力して会話を始めましょう。` | 会話履歴が1件もないときに中央に出る案内 |
| `thinkingMessage` | `考え中…` | 送信してから返事が届くまで（約6〜8秒）の表示文字 |
| `statusStarting` | `AI を起動中…` | アプリ起動直後の状態表示 |
| `statusReady` | `AI と接続中` | 会話できるときの状態表示 |
| `statusReconnecting` | `AI が停止しています。再起動中…` | AI が止まって自動再起動しているときの状態表示 |
| `statusVersionMismatch` | `AI の版が合いません。` | 本体と AI の版が合わないときの状態表示 |
| `statusFailed` | `AI を起動できません` | 何度も落ちて自動再起動を止めたときの状態表示 |
| `statusStopped` | `AI は停止中` | AI を終了したときの状態表示 |
| `logLocationTemplate` | `ログの場所: {path}` | 起動失敗時に表示するログの案内（`{path}` が実パスに置換） |
| `errorAuthFailed` | `API キーが設定されていないか無効です。環境変数 SERENE_GEMINI_API_KEY を確認してください。` | API キーがない・無効なときのエラー文言（再試行なし） |
| `errorQuotaExceeded` | `利用枠の上限に達しました。しばらく時間をおいてから試してください。` | 利用枠・料金上限のときのエラー文言（再試行なし） |
| `errorRateLimited` | `短時間に送信しすぎました。少し待ってから再試行してください。` | 短時間に呼びすぎたときのエラー文言（再試行あり） |
| `errorBlockedBySafety` | `安全フィルターで止められました。表現を変えてもう一度送ってみてください。` | 安全フィルターで止まったときのエラー文言（再試行なし） |
| `errorTimeout` | `返事が時間内に届きませんでした。もう一度試してください。` | タイムアウトしたときのエラー文言（再試行あり） |
| `errorNetwork` | `接続先に届きませんでした。ネットワーク接続を確認して再試行してください。` | 通信できなかったときのエラー文言（再試行あり） |
| `errorProviderError` | `AI サービス側でエラーが起きました。もう一度試してください。` | サービス側エラーのときのエラー文言（再試行あり） |
| `errorSendFailed` | `メッセージを送信できませんでした。もう一度試してください。` | 再送後も届かなかったときなどの汎用エラー文言（再試行あり） |
| `errorAgentUnavailable` | `AI に接続できていません。接続を待ってから送信してください。` | AI が未接続のときに送信しようとしたときの案内 |
| `emotionJoy` | `うれしい` | AI の感情が `joy` のときのタグ表示 |
| `emotionSadness` | `かなしい` | AI の感情が `sadness` のときのタグ表示 |
| `emotionAnger` | `おこっている` | AI の感情が `anger` のときのタグ表示 |
| `emotionSurprise` | `おどろき` | AI の感情が `surprise` のときのタグ表示 |
| `emotionCuriosity` | `きょうみ` | AI の感情が `curiosity` のときのタグ表示 |
| `emotionBoredom` | `のんびり` | AI の感情が `boredom` のときのタグ表示 |

---

## 困ったとき

- **文言を変えたのに元の文言に戻った**: `Chat.ja.json` のコンマ `,` の付け忘れや、最後の行の余分なコンマ、ダブルクォート `"` の閉じ忘れがあると、アプリは安全のため既定の文言に自動で戻ります。編集した行の前後を確認してください。
- **色を変えたら起動できなくなった**: `Themes/Chat.xaml` の `#` の付け忘れや、タグ（`<Color ...>...</Color>`）の閉じ忘れがないか確認してください。
