# Serene

Serene は、ハッカソンでチーム開発している 3Dルームアプリです。元は個人開発の **Monia** の試作です。

## 構成

| フォルダー | 内容 |
|---|---|
| `unity/` | Unityプロジェクト。部屋・キャラクター描画、家具編集、保存、アニメーション、表情通信 |
| `desktop/Serene.App/` | Windowsアプリ（WPF / .NET 10）。静止画、3D起動終了、表情通信、Lively連携 |
| `docs/` | 概要と開発範囲、目標の設計とメッセージ契約、構成・ファイルと関数の責務、拡張手順、制作・確認手順（入口は `docs/README.md`） |
| `tests/RegressionTests/` | 共通処理と通信の回帰テスト |
| `licenses/` | 第三者パッケージ・素材の出典とライセンス |
| `archive/` | 古くなった資料。最新ではない。共有用ZIPには含めない |

Unityの `Assets`・`Packages`・`ProjectSettings` と `.meta` を同梱しています。別のフォルダーにこのディレクトリ全体をコピーしても、元のプロジェクトへのパス参照なしで開発できます。

## 開発者向け資料

[構成と責務](docs/architecture.md)、[ファイル・関数リファレンス](docs/code-reference.md)、[拡張手順](docs/extension-guide.md) に現行実装をまとめています。

```powershell
dotnet run --project .\tests\RegressionTests\RegressionTests.csproj
```

## 最初の起動

受け取ったメンバー向けの短い手順は [START_HERE.md](START_HERE.md) にあります。

1. Windowsで Unity Hub と **Unity 6000.6.8f1** を用意し、ライセンスを有効にします。Play確認だけならIL2CPPや.NET SDKは不要です。
2. **`Open-Unity.cmd`** をダブルクリックします。標準場所以外にUnityをインストールした場合は、Hubの「Add」で、この中の **`unity`** フォルダーを選びます。初回はパッケージ取得・インポートの時間がかかります。
3. 初回の空シーンは `Assets/Scenes/Phase0Renderer.unity` に自動で切り替わります。Playを押します。手動では `Serene > Open Demo Scene` から開けます。
4. Game画面をクリックして `E` を押すと家具編集モードになります。

Unityのレジストリ依存パッケージはインターネットから取得します。UniVRM / UniGLTF / lilToon は `Packages` に同梱しています。

共有用ZIPは、このフォルダーで `powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\Export-UnityShare.ps1` を実行すると `artifacts/` に作成されます。素材・`.meta`・Packages・ProjectSettings・手順書を含め、Library・Temp・UserSettings・ビルド・ローカル購入素材は除外します。ZIPはすべて展開してから開きます。

Windowsアプリは .NET 10 SDK を用意し、このディレクトリで実行します。

```powershell
dotnet run --project .\desktop\Serene.App\Serene.App.csproj
```

Unityだけでもルーム編集や動作を確認できます。Windowsアプリの「3Dを起動」では、Unityでビルドしたexeを選択します。ビルドはUnityの `Serene > Build Windows Renderer` から実行でき、`artifacts/renderer/Serene.exe` に出力します。

## 基本操作

| 操作 | 内容 |
|---|---|
| `E` | 編集モード切り替え |
| クリック・ドラッグ | 家具の選択・移動 |
| `I` | 自己完結したGLB家具を追加 |
| `N` | 既定Prefabを追加（初期設定はサメの椅子） |
| 矢印 / Page Up・Down | 家具を移動。Shiftで細かく移動 |
| `Q` / `R`、`Z` / `X` | 回転、縮小・拡大 |
| Delete / Ctrl+D | 削除・複製 |
| Ctrl+Z / Ctrl+Y | 元に戻す・やり直す |
| `1`〜`4` | 待機・歩行・座り・作業モーションのプレビュー |
| `5` / `6` | FurnitureSeatを設定した家具へ移動して座る・作業する（編集モード内） |
| Save / Rooms | 配置保存・ルーム選択・初期配置リセット |

操作の詳細と制限は [確認手順](docs/verification.md)、制作は [アニメーション](docs/animation.md)・[3Dモデル](docs/models.md) を参照してください。

## 保存と通信

- Unityの保存先：`%USERPROFILE%\AppData\LocalLow\KURIBOCCHIs\Serene\`
- Windowsアプリの設定・ログ：`%LOCALAPPDATA%\Serene\`
- 表情用Named Pipe：`Serene.Character.Expression`（Windowsのみ）
- 通信名の共通上書き：`SERENE_PIPE_NAME`（両プロセスへ同じ値を設定）
- Lively対象ディスプレイ：`SERENE_LIVELY_MONITOR`（既定1）
- Lively用環境変数：`SERENE_LIVELY_EXE` / `SERENE_LIVELY_WALLPAPER_FOLDER`

以前の保存データは自動移行しません。Unityの素材GUIDと保存形式を維持しています。Windowsの名前空間は `Serene.Desktop`、表情クラスは汎用名へ整理しています。旧ビルドと組み合わせず、このフォルダーのWindowsアプリとUnityビルドを組み合わせて使用します。

## チーム開発

製品名、キャラクター・部屋のデザイン、UI/UXはチームで決めます。役割は開発計画を共有してから決定します。AI接続、会話UI、会話に応じた反応は未実装です。[概要・現状・ハッカソンの範囲](docs/overview.md)、これから作る部分の設計は[システム構成](docs/system-design.md)と[メッセージ契約](docs/message-contract.md)を参照してください。

新しいリポジトリを作る際は、このフォルダーの**中身**を新しいルートへコピーしてください。Git履歴、キャッシュ、ビルド結果、個人設定、検証用の購入キャラクターは同梱していません。新しいGitリポジトリの初期化・コミット・公開は未実施です。

## ライセンス

自作部分は [Apache License 2.0](LICENSE) です（[NOTICE](NOTICE)）。同梱の第三者パッケージ・素材はそれぞれの条件に従います。一覧は [licenses/THIRD_PARTY.md](licenses/THIRD_PARTY.md) にあります。
