# 引き継ぎと第三者素材

元のプロジェクトはMoniaです。Windows側の既存ソースのApache-2.0本文を `Desktop-Apache-2.0.txt` に保存しています。分離時にWindows側の表示名・設定/ログ保存先・通信名・環境変数・出力アセンブリ名を変更しました。

Unity側の自作コード全体に適用するライセンスは元リポジトリで未決定です。ここでは全ファイルに一律のOSSライセンスを新規付与していません。

| 対象 | 同梱場所・引き継ぎ情報 |
|---|---|
| UniGLTF / UniVRM | `unity/Packages/com.vrmc.gltf` / `com.vrmc.vrm`。各パッケージのライセンス・第三者表示を維持 |
| lilToon | `unity/Packages/jp.lilxyzw.liltoon`。同梱ライセンスを維持 |
| Newtonsoft.Json 13.0.2 | MIT（James Newton-King）。Unity は `com.unity.nuget.newtonsoft-json` 3.2.1（中身は 13.0.2）を `Packages/manifest.json` で取得し、本体と回帰テストは NuGet の `Newtonsoft.Json` 13.0.2 を参照する。リポジトリには同梱しない。両側の版をそろえて、JSON の読み書きの振る舞いを一致させる |
| Unityパッケージ / TextMesh Pro素材 | `Packages/manifest.json` とAssets内のライセンス表示を維持。Unity側の条件が適用される |
| Universal Animation Library / Quaternius | `unity/Assets/Animations`。CC0。提供元の文書は `Quaternius-UAL.txt` |
| Kenney家具 | `unity/Assets/3Dmodels/kenney_furniture`。元プロジェクト採用素材。今回の元データ内には個別ライセンス原本が見つからなかったため、素材一覧・配布ページを確認して配布時に同梱する |
| 千駄ヶ谷 篠 | `unity/Assets/3Dmodels/Sendagaya_shino`。元プロジェクト資料ではVRoid公式CC0モデルを採用と記録。出典は下記 |
| AI生成家具・既定壁紙画像 | 元プロジェクトから継承。独自制作素材の扱いをチームで確認する |

出典（元プロジェクトの記録）：[千駄ヶ谷 篠](https://hub.vroid.com/characters/5860098757548846785/models/6567311261748429976)、[公式ライセンス説明](https://vroid.pixiv.help/hc/ja/articles/360013482714)、[Kenney](https://kenney.nl/assets)、[Quaternius](https://quaternius.com/)。今回これらのWebページの条件を再確認したものではありません。

`IKUSIA/rurune` 等のローカル専用購入素材、モデルを含む既存ビルド、エンジン比較用素材、配布不要のインストーラー・zipは同梱していません。シーンに残っていた購入モデルのPrefab参照と、利用していない旧Danceステートも取り除いています。
