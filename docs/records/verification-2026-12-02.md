# 検証記録（2026-12-02）

確認日: 2026-12-02（日本時間）。対象は共有用のリポジトリ（Serene）です。手順は [検証手順](../verification.md) にあります。

追加の不具合確認では、自動登録家具のID重複、旧形式の配置値検証漏れ、通常3DとLivelyの同時起動防止漏れを修正しました。Unity回帰5/5、Play編集操作5ワークフロー、構造検証が成功しています。再現条件と検証範囲は [追加不具合の確認](bug-review-2026-12-02.md) にあります。

## 今回の共有準備

- 初回の空シーンだけをデモシーンへ自動で切り替えるEditorコードを追加。変更中のシーンや既存シーンは保持します。`Serene > Open Demo Scene` で手動でも開けます。
- `Open-Unity.cmd` はProjectVersion.txtからバージョンを読み取り、標準場所のUnityを起動します。
- `tools/Export-UnityShare.ps1` は必要な入力ファイルだけをZIP化し、SHA256を出力します。Unityキャッシュ・個人設定・ローカル購入素材・既存ビルドは含めません。
- DefaultVolumeProfileから未同梱の拡張・テスト用コンポーネント9件を削除。古いRendererの未使用デバッグリソースと、TMPの存在しないデフォルトSprite参照を除去しました。
- `Serene > Validate Project` に必須のシーン参照と、Assets内の設定・マテリアル・Animatorアセットの参照検査を追加しました。
- 変更後の自作C#はUnity 6000.6.8f1のAPI・依存DLLを使ってコンパイル確認済みです。EditorのPlay検証とは区別します。

### Shinoの表示修正とEditor実機確認（2026-12-02 00:34 JST）

ShinoがMissing Prefabになり、VRMインポートが `ArgumentNullException: Shader` で失敗していることをInspectorで確認しました。シェーダー読み込み後の再インポートでモデル・骨の参照・表示が復旧しました。同じ状態だったShark_Chair.glbとtemp-table.glbも、追加した自動復旧処理で読み込みが成功しました。

`SereneStartup.EnsureModelImports`は、VRM/GLBがGameObjectとして読み込めない場合に必要なシェーダーをロードし、失敗したモデルだけを同期再インポートします。初回起動・デモシーンを開く操作・Validate Projectの前に実行します。`Serene > Repair Failed Model Imports`で手動実行もできます。成功済みのモデルは再インポートしません。

Unity Editor上で `SERENE_MODEL_IMPORT_REPAIRED` と `SERENE_VALIDATION_OK` を確認。続けてPlayを約25秒実行し、部屋・Shino・GLB家具の描画とアニメーション更新を確認しました。このPlay中のConsoleは警告0・エラー0でした。家具編集の全操作、保存復元、表情通信、Windowsビルドは今回の実機確認範囲に含めません。キャッシュのない別PCでの初回インポート全工程は未確認です。

## 確認結果

| 項目 | 結果と範囲 |
|---|---|
| Windowsアプリ | .NET 10ビルド成功。警告0・エラー0 |
| 回帰テスト | 15/15成功。GLB・ID・保存・履歴・設定・Lively引数・実際のNamed Pipe通信 |
| Unityの自作C#とEditor補助コード | 変更後もUnity 6000.6.8f1のAPIと依存DLLでコンパイル成功。Inspector代入フィールド等の警告あり |
| Unity Editorでのインポート・構造検証・Play | VRM/GLB再インポート成功、SERENE_VALIDATION_OK、約25秒のPlayでShinoと部屋・家具の描画、警告0・エラー0。別PCの初回インポート全工程は未確認 |
| Windows向けUnityビルド・描画・Lively実操作 | 未確認。以下の実機手順で確認が必要 |

Unityのコンパイル確認に使った元プロジェクトのキャッシュを、分離版の依存設定へ追加してはいません。実際のUnityインポートでは、同梱Packagesとmanifestの依存が使われます。C#のコンパイル成功は、シーン描画・アニメーション品質・保存形式すべての実機動作を保証するものではありません。

## 確認時の環境についての注記

この作業環境では.NET SDKのレジストリ参照が制限されるため、Windowsアプリの確認時だけ `-p:TargetPlatformDisplayName=Windows` を追加しました。通常のWindows開発環境で常時指定する必要はありません。
