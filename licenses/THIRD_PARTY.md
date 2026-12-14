# 引き継ぎと第三者素材

## このリポジトリのライセンス

Serene の自作部分（`desktop/`、`unity/Assets` の自作スクリプト・シーン・設定、`tests/`、`tools/`、文書）は、一律に **Apache License 2.0** です。本文はリポジトリ直下の `LICENSE`、著作権表示は `NOTICE` にあります。

元のプロジェクトは、作者（mol711）が個人開発していた非公開の Monia です。Windows側のソースは Monia で Apache-2.0 でした。分離時に、Windows側の表示名・設定/ログ保存先・通信名・環境変数・出力アセンブリ名を Serene に変更しました。

下の表の第三者パッケージ・素材には Apache-2.0 を適用せず、それぞれの条件に従います。

## 第三者パッケージ・素材

| 対象 | 同梱場所・引き継ぎ情報 |
|---|---|
| UniGLTF / UniVRM | `unity/Packages/com.vrmc.gltf` / `com.vrmc.vrm`。各パッケージのライセンス・第三者表示を維持 |
| lilToon | `unity/Packages/jp.lilxyzw.liltoon`。同梱ライセンスを維持 |
| Newtonsoft.Json 13.0.2 | MIT（James Newton-King）。Unity は `com.unity.nuget.newtonsoft-json` 3.2.1（中身は 13.0.2）を `Packages/manifest.json` で取得し、本体と回帰テストは NuGet の `Newtonsoft.Json` 13.0.2 を参照する。リポジトリには同梱しない。両側の版をそろえて、JSON の読み書きの振る舞いを一致させる |
| ModelContextProtocol.Core 2.4.1 | MIT / Apache-2.0（公式 C# MCP SDK `modelcontextprotocol/csharp-sdk` v2.4.1。ライセンスは MIT から Apache-2.0 への移行中で、どちらも商用利用可）。本体（`desktop/Serene.App`）と回帰テスト（`tests/RegressionTests`）が NuGet で参照し、リポジトリには同梱しない |
| NAudio 2.2.1 | MIT（Mark Heath）。本体（`desktop/Serene.App`）がマイクの録音とスピーカーの再生に NuGet で参照し、リポジトリには同梱しない |
| CrispASR v0.8.59 | MIT（GitHub `CrispStrobe/CrispASR`。zip に同梱の `THIRD_PARTY_NOTICES.txt` を維持）。音声入力（声→文字）。**リポジトリにも配布物にも同梱しない。** 使う人が `tools/voice/Get-VoiceModels.ps1` で取得する（SHA256 を照合） |
| Cohere Transcribe 2 Nano（GGUF Q6_K） | Apache-2.0（元モデル Hugging Face `CohereLabs/cohere-transcribe-2.0-nano`、GGUF は `cstr/cohere-transcribe-2.0-nano-GGUF`）。**同梱しない。** 取得方法は上と同じ |
| VOICEVOX ENGINE と各キャラクターの声 | **同梱も再配布もしない。** 使う人が自分で入れて起動した ENGINE に、PC の中（`127.0.0.1`）から HTTP で頼むだけ。VOICEVOX のソフトウェア規約と、使う声ごとの利用規約が適用される。声を使った音声を公開するとき（デモ動画など）は「VOICEVOX:キャラクター名」のクレジットが必要 |
| Unityパッケージ / TextMesh Pro素材 | `Packages/manifest.json` とAssets内のライセンス表示を維持。Unity側の条件が適用される |
| Universal Animation Library / Quaternius | `unity/Assets/Animations`。CC0。提供元の文書は `Quaternius-UAL.txt` |
| Kenney家具 | `unity/Assets/3Dmodels/kenney_furniture`。Kenney「Furniture Kit (2.0)」の `Models/FBX format` の FBX 140 点と同じ（ファイル名の一覧を、配布 ZIP を展開したものと照合）。CC0。提供元の文書は `Kenney-Furniture-Kit.txt`（配布 ZIP 同梱の `License.txt`） |
| 千駄ヶ谷 篠 | `unity/Assets/3Dmodels/Sendagaya_shino`。元プロジェクト資料ではVRoid公式CC0モデルを採用と記録。出典は下記 |
| もがな（検証用モデル v0.15） | `unity/Assets/3Dmodels/Mogana/mogana.vrm`。ハッカソンチーム（技育ハッカソン2026 Vol.7 チーム23。原案 Shingo-Shinjo）が Tripo AI で生成し、チームで修正したもの。チームが作者として、このリポジトリで配布している（第三者の素材の再配布ではない）。**Apache-2.0 は適用しない。** 利用条件は VRM のメタ情報のとおり：アバターとしての利用は別途許可した人だけ、個人の営利利用まで、改変可、再配布不可、クレジット表記が必要（[VRM Public License 1.0](https://vrm.dev/licenses/1.0/)）。検証用の一時的なモデルで、3D 担当のモデルができたら差し替える（2026-12-05）。2026-12-11 に v0.15（スカートの揺れものの修正と、脇を締めたときの服の破れの修正を入れた版）へ更新 |
| もがなのアイコン | `desktop/Serene.App/Assets/Personas/mogana/icon.ico`。チームのデザイン担当が描いた絵を、16〜256 px の .ico に変換したもの。チームが作者として、このリポジトリで配布している（第三者の素材の再配布ではない）。Apache-2.0 を適用するかは未定（デザイン担当に確認する。2026-12-12） |
| AI生成家具・既定壁紙画像 | `unity/Assets/3Dmodels/AI_generate`、`desktop/Serene.App/Assets/DefaultWallpaper.png`。作者（mol711）が生成ツールで作成し、元プロジェクトから継承。生成ツールの規約上、公開・再配布できることを作者が確認済み（2026-12-04） |

出典（元プロジェクトの記録）：[千駄ヶ谷 篠](https://hub.vroid.com/characters/5860098757548846785/models/6567311261748429976)、[公式ライセンス説明](https://vroid.pixiv.help/hc/ja/articles/360013482714)、[Kenney](https://kenney.nl/assets)、[Quaternius](https://quaternius.com/)。Kenney と Quaternius は配布物に同梱のライセンス文書で確認しました。千駄ヶ谷 篠の条件は、今回Webページで再確認したものではありません。

`IKUSIA/rurune` 等のローカル専用購入素材、モデルを含む既存ビルド、エンジン比較用素材、配布不要のインストーラー・zipは同梱していません。シーンに残っていた購入モデルのPrefab参照と、利用していない旧Danceステートも取り除いています。
