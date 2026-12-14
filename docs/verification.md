# 検証手順

更新日: 2026-12-04。自動テスト、ビルド、Unity での確認の手順です。実施した日の結果は [記録の一覧](records/README.md) にあります（最新は [2026-12-02 の検証記録](records/verification-2026-12-02.md) と [追加不具合の確認](records/bug-review-2026-12-02.md)）。

## 自動テストとビルド

リポジトリのルート（`desktop`・`tests` があるフォルダー）をカレントディレクトリにします。

```powershell
dotnet build .\desktop\Serene.App\Serene.App.csproj
dotnet run --project .\tests\RegressionTests\RegressionTests.csproj
```

テストは外部NuGetテストフレームワークを使用しません。実コードをリンクして実行し、失敗時は終了コード1を返します。Lively引数のテストは実プロセスを起動せず、壁紙も変更しません。Named Pipeはテストごとに固有名を使って実通信します。保存のテストは専用の一時フォルダーだけを使います。

| 分類 | 内容 |
|---|---|
| GLB | 正常・破損ヘッダー、バージョン、宣言長、チャンク、サイズ上限 |
| ID | SHA256形式、パス逸脱、大小文字・長さの拒否 |
| 保存 | UTF-8、前回版バックアップ、ロックで失敗した際の元データ保持、一時ファイル整理 |
| 設定 | 画像選択の保存復元、欠損・破損JSON |
| 履歴 | Undo/Redo、分岐破棄、容量、失敗時のカーソル保持 |
| 壁紙 | 空白・日本語パス、対象モニター、必須設定の検証 |
| 通信 | コマンド全256値、通信先優先順位、笑顔と解除の往復、拒否、切断、接続期限、応答期限、キャンセル |

## Unity内の構造検証

Unityのメニュー `Serene > Validate Project` をPlay停止中に実行します。欠損Prefab・Script・必須シーン参照、Assets内の設定・マテリアル・Animatorの参照と、キャラクターに設定されたAnimatorパス・Motionを検証します。未保存のシーンがあれば保存確認を行います。

バッチ実行する場合は、同じプロジェクトを開いたEditorを終了してから実行します。

```powershell
New-Item -ItemType Directory -Force .\artifacts | Out-Null
& 'C:\Program Files\Unity\Hub\Editor\6000.6.12f1\Editor\Unity.exe' -batchmode -nographics -quit -projectPath "$PWD\unity" -executeMethod SereneBuild.Validate -logFile "$PWD\artifacts\unity-validation.log"
```

初回はレジストリパッケージ取得にネットワークが必要です。成功ログの `SERENE_VALIDATION_OK` を確認してください。ビルドは `Serene > Build Windows Renderer`、またはバッチの `-executeMethod SereneBuild.BuildWindows` で行います。

## Unity実機での回帰確認

1. `Assets/Scenes/Phase0Renderer.unity` を開き、Missing ScriptやInspector参照切れがないことを確認してPlayします。
2. 既定の部屋・キャラクター・素材が表示され、`E` で編集できることを確認します。
3. 家具の追加・移動・回転・拡縮・名前変更・複製・削除・Undo/Redo、Save後の再起動復元を確認します。
4. GLB追加・交換、欠損モデル通知、読み込み失敗後に既存ファイルを上書きしないことを確認します。異常系は保存データを退避して行います。
5. 既存サンプル椅子の `5` / `6`、座る・立つ、移動中の家具変更、独自FurnitureSeatの動作を確認します。
6. 既存モニターの表面位置、新しい家具上の状態表示、表示調整の保存復元を確認します。
7. Walkable Floorsを明示した床と、既定の接頭辞による床の双方で経路を確認します。
8. Roomsの個別保存・復元・Reset、カメラ編集と履歴を確認します。Reset対象はRestore Furniture Idで指定する家具です。
9. ロック画像を出力し、キャラクター・UI・選択表示が写らず、出力後の表示も元に戻ることを確認します。
10. UnityをWindows向けにビルドし、Windowsアプリから起動・笑顔・解除・終了を確認します。

## LivelyとOS連携

```powershell
$env:SERENE_LIVELY_EXE = '実際のLively.exeの絶対パス'
$env:SERENE_LIVELY_WALLPAPER_FOLDER = 'LivelyInfo.jsonを含む登録フォルダー'
$env:SERENE_LIVELY_MONITOR = '1'
dotnet run --project .\desktop\Serene.App\Serene.App.csproj
```

壁紙の手動適用・解除、Windowsロック・解除、通常3Dとの同時実行抑制を確認します。通信名を変更する場合は両プロセスに同じ `SERENE_PIPE_NAME` を設定します。旧ビルドは既定の通信名が異なるため、新旧を混在させません。

Unity EditorのPlayとビルド済み描画アプリを同時に実行すると同じNamed Pipeを使います。表情確認では片方だけを起動してください。
