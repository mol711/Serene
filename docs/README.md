# 開発資料の入口

更新日: 2026-12-08

| 順番 | 文書 | 内容 |
|---|---|---|
| 1 | [受け取り後すぐに使う手順](../START_HERE.md)・[全体の起動手順](../README.md) | 起動と基本操作 |
| 1a | [Serene の使い方（開発用リポジトリから起動する）](usage.md) | `Start-Serene.cmd` での起動、本体と 3D の操作、環境変数、保存先、困ったとき |
| 2 | [プロダクトの概要・現状・ハッカソンの範囲](overview.md) | 何を作るか、今どこまでできているか、日程。最初に全員が読む |
| 2a | [担当ごとの最初の作業](first-tasks.md) | デザイン・3D・人格・システムの担当が、最初に何を開き、何を変え、どう確かめるか |
| 3 | [システム構成（目標の設計）](system-design.md) | AI との会話をつなぐための、プログラムの分け方と役割 |
| 4 | [メッセージ契約](message-contract.md) | AI処理・本体・Unity の間でやり取りするメッセージの形 |
| 5 | [コード構成と責務](architecture.md) | 今のコードのフォルダー構成・依存関係・保存 |
| 6 | [ファイルと関数の役割](code-reference.md) | 今のコードの各ファイル・関数 |
| 7 | [家具・キャラクター等の拡張手順](extension-guide.md) | 家具、着席位置、表示面、アニメーション、表情の追加 |
| 8 | [アニメーション制作](animation.md)・[3Dモデル制作](models.md) | 制作と取り込みの手順 |
| 9 | [検証手順](verification.md) | 自動テスト、ビルド、Unity での確認の手順 |
| 10 | [会話画面の見た目と文言の差し替えガイド](chat-ui-customization.md) | デザイン担当向け。色・フォント・余白・文言を差し替えるファイルと対応表 |
| 11 | [人格（キャラクター）の差し替えガイド](persona-customization.md) | 開発経験のない人向け。`CharacterRoster.asset`・`settings.json`（`modelPersonas`）・`persona.json` で 3D モデルと人格を追加・切り替える手順 |
| 12 | [ジェスチャーと表情の差し替えガイド](gesture-and-expression-guide.md) | 3D 担当向け。Animator・`ExpressionMap.asset` の差し替えと確認手順 |
| 13 | [配布物の受け取り・起動と作成手順（Windows）](distribution.md) | 開発環境のない PC での起動手順（ZIP 展開・API キー設定・SmartScreen）と、`Publish-Serene.ps1` による配布 ZIP の作成手順 |

その日の確認・調査の結果は、仕様と分けて [records/](records/README.md) に置いています（検証記録、不具合の確認、きゃらくるの監査）。

5・6（コード構成、ファイルと関数）は、まだ AI 接続の前のコードの説明です。AI処理（`desktop/Serene.Agent*`）と会話画面の部分は、[システム構成](system-design.md)・[メッセージ契約](message-contract.md)・10〜13 を見てください。API・関数名は、このリポジトリの現行ソースに対応します。第三者パッケージ・素材の情報は [licenses/THIRD_PARTY.md](../licenses/THIRD_PARTY.md) にあります。古くなった資料は `archive/` に移しました。
