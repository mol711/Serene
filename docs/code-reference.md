# ファイルと関数の役割

2026-12-01時点の自作コードを対象とします。`partial` ファイルの関数は同じクラスの一部です。プロパティ・イベント・シリアライズ型は各ファイルの説明に含めています。第三者パッケージとUnityテンプレートの関数一覧は含めません。

構成の全体像は [architecture.md](architecture.md)、拡張方法は [extension-guide.md](extension-guide.md) を参照してください。

## desktop/Serene.App/App.xaml

[ソース](../desktop/Serene.App/App.xaml)

WPFアプリケーションの起点。共通テーマを読み込む。MainWindow は App.xaml.cs が開く（StartupUri は使わない）。ShutdownMode は OnMainWindowClose。

## desktop/Serene.App/App.xaml.cs

[ソース](../desktop/Serene.App/App.xaml.cs)

Serene.Desktop.App。二重起動の確認、MainWindow の作成、アプリ全体の例外の記録を行う。

| 関数 | 役割 |
|---|---|
| `OnStartup` | `crash.log` と例外ハンドラーを用意し、SingleInstanceGuard で二重起動を確かめる。2つ目なら先に起動した本体を前面に出して終了する。`--startup` なら MainWindow を最小化・タスクバー非表示で開き、読み込み後にトレイへしまう。MainWindow の作成に失敗したらダイアログを出して終了する。Windows のサインアウト・シャットダウン時は MainWindow.PrepareForSessionEnd を呼ぶ。 |
| `OnExit` | 二重起動の確認用のロックを解放する。 |
| `OnDispatcherUnhandledException` | UI スレッドの例外を記録し、状態の「直近のエラー」に出して動作を続ける。1分以内に3回目が起きたら MainWindow.ShutdownAfterFatalError で終了する。 |
| `OnDomainUnhandledException` | 他のスレッドの例外（プロセス終了直前）を記録する。 |
| `OnUnobservedTaskException` | 待たれずに失敗した Task の例外を記録し、観測済みにする。 |
| `LogException` | API キーを伏せて、スタックトレース付きで `crash.log` に書く。 |

## desktop/Serene.App/AssemblyInfo.cs

[ソース](../desktop/Serene.App/AssemblyInfo.cs)

WPFテーマ辞書の探索先をアセンブリ属性で指定する。独自関数はない。

## desktop/Serene.App/Configuration/DesktopOptions.cs

[ソース](../desktop/Serene.App/Configuration/DesktopOptions.cs)

Windowsアプリの不変設定。表示名、保存先、通信先、Livelyとタイムアウトを保持する。

| 関数 | 役割 |
|---|---|
| `FromEnvironment` | Livelyパス・登録フォルダー・モニター番号を環境変数から読み込む。通信先は共有契約で解決する。 |

## desktop/Serene.App/MainWindow.Renderer.cs

[ソース](../desktop/Serene.App/MainWindow.Renderer.cs)

3D起動終了ボタン、セッション変更後の再起動、異常終了後の自動再起動を画面状態へ反映する。

| 関数 | 役割 |
|---|---|
| `StartRenderer_Click` | 実行ファイル選択後に描画起動へ進む。 |
| `RunRendererAsync` | RendererProcessServiceの実行状態・終了コードをボタンと表示へ反映する。起動（pid・モード・ログ名）と終了（終了コードの16進表記・ログ名）を `session.log` に書く。起動時は `-logFile` で1回ごとの Unity ログを指定し、Serene が求めずに終わった回のログは `-unexpected` を付ける。異常終了なら ScheduleRendererRestart へ進む。 |
| `PrepareRendererRunLog` | `renderer-logs` を作り、古いログを消してから、今回の Unity ログのパスを返す。フォルダーを作れなければ null（Unity は通常の Player.log に書く）。 |
| `ScheduleRendererRestart` | RestartPolicy で待ち時間（1→2→4→8 秒）を決めて再起動を予約する。2分間に5回落ちたら自動再起動を止めて表示する。 |
| `RestartRendererAfterDelayAsync` | 待ち時間の後に再起動する。ロック中ならロック解除後の再開に回す。 |
| `CancelPendingRendererRestart` | 予約中の再起動を取り消す（手動の起動・終了、アプリ終了）。 |
| `StopRenderer_Click` | 自動再開予定を解除して終了要求を送る。 |
| `RequestRendererStop` | サービスへの終了要求を行い、結果を画面へ表示する。 |
| `TryResumeRenderer` | ロック解除後などに保留中の描画アプリを再起動する。 |
| `CanStartRenderer` | 3D を起動してよいか。ロック中、Serene が管理する 3D が動いている、3D が通信でつながっている（Unity Editor の Play や、引き継げなかった 3D）、壁紙の操作中は起動しない（同じ通信路を使うため）。 |
| `TryAdoptRunningRenderer` | Serene が落ちたあとも動いている 3D（解決した exe と同じフルパスのプロセス）を、起動時に引き継ぐ。引き継いだ 3D にも「3Dを終了」・終了の流れ・PC ロック時の停止が届く。起動時のコマンドライン（`TryReadCommandLine`）から部屋かマスコットかを読み、設定と違う・読めないときは、その場で設定のモードで起動し直す。 |
| `RestartRendererInCurrentMode` | 3D を止めて、設定のモードで起動し直す（表示モードの変更、引き継いだ 3D のモード違い）。止まった直後に通信路がまだ閉じていなければ、閉じた時点（`ShowRuntimeLink`）で起動する。 |

## desktop/Serene.App/MainWindow.Resident.cs

[ソース](../desktop/Serene.App/MainWindow.Resident.cs)

常駐アプリとしての動き。タスクトレイのアイコン、閉じるボタンでトレイへしまう動き、3D を先に止めてから終了する流れ、Windows 起動時の自動起動、Serene の起動時に 3D も起動する設定。

| 関数 | 役割 |
|---|---|
| `InitializeResident` | `resident` 設定を読み、自動起動の登録先が今の exe と違えば直す（フォルダーを移した ZIP 配布のため）。 |
| `StartResident` | OnLoaded の最後でトレイのアイコンを作る。`--startup` ならここで画面を隠す。設定がオンなら 3D を起動する。アイコンを作れなかったときは、画面に戻れなくならないよう、トレイへしまう動きを使わない。 |
| `OnClosing` | 閉じるボタン：トレイへしまう設定ならしまう（初回だけ通知）。終了するとき：3D が動いていれば ExitAfterRendererStopsAsync へ回す。 |
| `RequestExit` | トレイの「Serene を終了」。 |
| `ExitAfterRendererStopsAsync` | 3D に終了を頼み、5 秒で閉じなければ強制終了してから本体を閉じる。 |
| `PrepareForSessionEnd` | サインアウト・シャットダウン時。待たずに 3D へ終了を頼み、画面を閉じられるようにする。 |
| `StartRendererFromTray` | トレイの「3Dを起動」。exe を選ぶ必要があるときは会話画面を出してからファイル選択を開く。 |
| `TryAutoStartRenderer` | 起動時に 3D を起動する。exe が見つからなければ「直近のエラー」に出す（ファイル選択は開かない）。 |
| `GetResidentState` / `SetStartWithWindows` / `SaveResidentSettings` | 設定画面「起動と終了」の読み込みと保存。 |

## desktop/Serene.App/MainWindow.Wallpaper.cs

[ソース](../desktop/Serene.App/MainWindow.Wallpaper.cs)

壁紙の手動選択状態と、Windowsロック状態を調停する。

| 関数 | 役割 |
|---|---|
| `ApplyWallpaper_Click` | 壁紙を要求する明示操作を渡す。 |
| `CloseWallpaper_Click` | 壁紙解除の明示操作を渡す。 |
| `UpdateWallpaperAsync` | SemaphoreSlimで直列化し、手動要求・ロック状態・適用済み状態を照合する。 |
| `RunWallpaperCommandAsync` | 通常3Dとの同時起動を防ぎ、Livelyサービスの結果を画面へ表示する。 |

## desktop/Serene.App/MainWindow.xaml

[ソース](../desktop/Serene.App/MainWindow.xaml)

画像領域、描画・表情・壁紙ボタン、状態テキストとClickイベントを定義する。

## desktop/Serene.App/MainWindow.xaml.cs

[ソース](../desktop/Serene.App/MainWindow.xaml.cs)

WPF画面の初期化、画像選択、表情操作、セッションイベントの調停。IOの実体はサービスへ委譲する。

| 関数 | 役割 |
|---|---|
| `MainWindow` | 設定とサービスを生成し、UI・イベント・保存済み画像を初期化する。 |
| `ChooseImage_Click` | 画像を選択して表示し、選択先を保存する。 |
| `LoadImage` | ファイルを完全に読み込んだBitmapImageを生成してストリームを閉じる。 |
| `Smile_Click` | 笑顔コマンドを送る。 |
| `ResetSmile_Click` | 笑顔解除コマンドを送る。 |
| `SendExpressionAsync` | 送信中のボタン抑制と通信結果・失敗の表示を行う。 |
| `OnSessionSwitch` | ロック/解除を記録してUIスレッドに処理を渡す。 |
| `ApplySessionChange` | ロック状態、描画停止/再開、壁紙更新を調停する。 |
| `OnClosed` | イベントを解除し、表情通信をキャンセルして終了する。 |

## desktop/Serene.App/Services/ExpressionPipeClient.cs

[ソース](../desktop/Serene.App/Services/ExpressionPipeClient.cs)

Named Pipeへの接続・要求・応答をUI非依存で実行する。

| 関数 | 役割 |
|---|---|
| `ExpressionPipeClient` | 通信設定を受け取る。 |
| `SendAsync` | コマンドを検証して送信し、成功・拒否・切断を返す。接続と応答待ちに共通の期限・キャンセルを適用する。 |

## desktop/Serene.App/Services/LivelyWallpaperService.cs

[ソース](../desktop/Serene.App/Services/LivelyWallpaperService.cs)

Livelyのコマンド構築・実行と結果の変換。WPFコントロールを参照しない。

| 関数 | 役割 |
|---|---|
| `WallpaperResult` | 成功可否と表示用メッセージを持つ不変の結果データ。 |
| `LivelyWallpaperService` | 実行設定とログ出力先を受け取る。 |
| `BuildStartInfo` | 実行ファイル・登録フォルダー・モニターを検証し、引数をArgumentListへ追加する。 |
| `ExecuteAsync` | コマンドを実行して期限付きで待ち、結果・エラー・タイムアウトを返す。 |

## desktop/Serene.App/Services/RendererProcessService.cs

[ソース](../desktop/Serene.App/Services/RendererProcessService.cs)

描画プロセスの寿命・実行パス・終了要求状態を管理する。終了結果は `RendererExit`（終了コードと、Serene が終了を求めたか）で返す。

| 関数 | 役割 |
|---|---|
| `RunAsync` | プロセスを開始し、開始通知後に終了を待って RendererExit を返す。finallyでハンドルと状態を解放する。 |
| `RequestStop` | 実行中プロセスへCloseMainWindowを送り、終了要求が送れたかを返す。 |
| `AttachAsync` | すでに動いている 3D を、起動したときと同じように見張る。終了コードを読めなければ 0（自動再起動しない）として扱う。 |
| `FindRunning` | 指定した exe と同じフルパスで動いているプロセスを探す。 |
| `StopAndWaitAsync` | 終了を頼んで待つ。起動途中でウィンドウがまだないときは、0.5 秒ごとに頼み直す（Process はメインウィンドウを記憶するので Refresh してから送る）。期限までに閉じなければ子プロセスごと強制終了し、Serene が求めた終了として扱う（自動再起動しない）。 |

## desktop/Serene.App/Services/SessionLog.cs

[ソース](../desktop/Serene.App/Services/SessionLog.cs)

セッションとLively操作をログへ追記する。書き込み失敗でアプリを停止させない。`crash.log` も同じクラスで書く。

| 関数 | 役割 |
|---|---|
| `SessionLog` | ログ用ディレクトリ、ファイル名（既定 `session.log`）、上限サイズ（既定 5MB）、残す世代数（既定 3）を受け取る。 |
| `Append` | 時刻付きの1行を追加する。上限に達していたら先にローテーションする（`session.log` → `session.1.log` → … → `session.3.log`、最も古いものは削除）。IO失敗は診断出力へ渡す。 |
| `GetRotatedPath` | n 世代目（1 が最新）のパスを返す。 |

## desktop/Serene.App/Services/RendererRunLogs.cs

[ソース](../desktop/Serene.App/Services/RendererRunLogs.cs)

Serene が起動した 3D ごとの Unity ログ（`renderer-logs/`）の名前・引数・整理。Unity 自身は直近2回分しか残さないため、落ちた回のログを残すために使う。

| 関数 | 役割 |
|---|---|
| `NewPath` | `renderer-<yyyyMMdd-HHmmss-fff>-<room または mascot>.log` のパスを返す。 |
| `WithLogFile` | 起動引数に `-logFile "<パス>"` を足す。 |
| `MarkUnexpected` | Serene が求めずに終わった回のログ名に `-unexpected` を付ける。失敗したら元のパスのまま。 |
| `Prune` | このクラスが付けた名前のファイルだけを対象に、通常・予期しない終了それぞれ新しい 20 件を残して古いものを消す。 |
| `FormatExitCodeHex` | 終了コードを `0xC0000005` の形にする。 |
| `DescribeExitCode` | 16進の終了コードに、3D で見たことのある意味を添える（例: `0xCFFFFFFF (closed by Windows as not responding)`）。 |

## desktop/Serene.App/Services/RendererHangTracker.cs

[ソース](../desktop/Serene.App/Services/RendererHangTracker.cs)

3D の応答確認の結果から、ログに書く時点を決める（Windows を呼ばないのでテストできる）。起動後 15 秒は読み込み中として数えない。

| 関数 | 役割 |
|---|---|
| `Observe` | 1回の応答確認の結果を受け取る。応答なしが 2 秒続いたら `NotResponding`、4 秒続いたら `SaveEvidence`（プロセスごとに1回）、報告した後に応答が戻ったら `Recovered` を返す。 |
| `Silence` | 応答していない時間（応答中は 0）。 |

## desktop/Serene.App/Services/RendererResponsivenessWatch.cs

[ソース](../desktop/Serene.App/Services/RendererResponsivenessWatch.cs)

3D のウィンドウが Windows のメッセージに応答しているかを、別スレッドで 0.5 秒ごとに確かめる（読み取りだけ）。Unity のメインスレッドは描画とメッセージ処理を兼ねるので、止まると 3D が固まり、Windows は「応答なし」として閉じることがある（終了コード 0xCFFFFFFF）。そのとき Unity のログは理由を残さずに終わるため、こちらで記録する。

| 関数 | 役割 |
|---|---|
| `Start` | 3D の pid ごとに監視を始める。`Dispose` で止める（3D の終了時）。 |
| `FindUnityWindow` | プロセスの Unity ウィンドウ（`UnityWndClass`）と、それを持つスレッド（メインスレッド）を探す。 |
| `DescribeWaitChain` | Windows の Wait Chain Traversal で、スレッドが何を待っているかを1行にする（別のプロセスのスレッド、SendMessage、ロックなど）。たどれない待ち（GPU・カーネルのイベント・I/O）はその旨を書く。 |
| `DescribeMessageHandling` | Windows が「応答なし」と判断しているか（`IsHungAppWindow`）と、送ったメッセージを 1 秒以内に処理するかを1行にする。3D が動いているのに Windows だけが応答なしと判断している場合と、本当に止まっている場合を見分ける。 |
| `PruneDumps` | ハング時のダンプ（`renderer-<時刻>-hang-pid<PID>.dmp`）を新しい 5 件だけ残す。 |

応答なしが 2 秒で `session.log` に `Renderer not responding`、4 秒で待ちの内容とミニダンプ（`renderer-logs`）、戻ったら `Renderer responding again` を書く。

## desktop/Serene.App/Services/RestartPolicy.cs

[ソース](../desktop/Serene.App/Services/RestartPolicy.cs)

再起動の待ち時間と「短い間に落ちすぎたら止める」判断。AI 処理、3D、アプリ全体の例外の上限で共用する。

| 関数 | 役割 |
|---|---|
| `TryRecordCrash` | 失敗を記録し、続けてよければ待ち時間を返す。期間内の回数が上限に達したら false。 |
| `Reset` | 記録を消す（手動の起動・再起動時）。 |

## desktop/Serene.App/Services/RendererRestartRules.cs

[ソース](../desktop/Serene.App/Services/RendererRestartRules.cs)

| 関数 | 役割 |
|---|---|
| `ShouldRestart` | 3D を自動で起動し直すかを決める。終了コード 0（利用者が Unity の画面を閉じた）、Serene が終了を求めた、アプリ終了中、のときは再起動しない。 |

## desktop/Serene.App/Services/SingleInstanceGuard.cs

[ソース](../desktop/Serene.App/Services/SingleInstanceGuard.cs)

本体を1つだけ起動させる。名前付き Mutex と、前面化を頼むための名前付きイベントを使う。名前に通信名（`SERENE_PIPE_NAME`）を含めるので、通信名を変えた開発用の本体は別に起動できる。

| 関数 | 役割 |
|---|---|
| `TryAcquire` | 最初の本体ならロックを取り、前面化の依頼を待ち受ける。2つ目なら null。 |
| `SignalExistingInstance` | 先に起動した本体へ前面化を頼む。前面化の権利も渡す。 |
| `Dispose` | 待ち受けとロックを解放する。 |

## desktop/Serene.App/Services/ResidentSettings.cs・StartupOptions.cs

[ソース](../desktop/Serene.App/Services/ResidentSettings.cs)・[ソース](../desktop/Serene.App/Services/StartupOptions.cs)

`ResidentSettings` は `settings.json` の `resident`（`closeToTray` 既定 true、`launchRendererOnStart` 既定 false）。`StartupOptions.Parse` は起動引数 `--startup`（トレイにしまった状態で起動）を読む。

## desktop/Serene.App/Services/AutostartRegistration.cs・RegistryRunKeyStore.cs

[ソース](../desktop/Serene.App/Services/AutostartRegistration.cs)・[ソース](../desktop/Serene.App/Services/RegistryRunKeyStore.cs)

Windows にサインインしたときの自動起動。`HKCU\Software\Microsoft\Windows\CurrentVersion\Run` の `Serene` に `"<exe のパス>" --startup` を書く（管理者権限は不要）。登録の有無はこのレジストリだけで判断し、`settings.json` には持たない。

| 関数 | 役割 |
|---|---|
| `Enable` / `Disable` / `IsEnabled` | 登録・削除・確認。 |
| `RepairIfMoved` | 登録済みで、パスが今の exe と違えば書き直す。未登録なら何もしない。 |
| `BuildCommand` / `ParseExecutablePath` | コマンド文字列の組み立てと、そこからの exe パスの取り出し。 |

## desktop/Serene.App/Services/TrayIconService.cs

[ソース](../desktop/Serene.App/Services/TrayIconService.cs)

タスクトレイのアイコン（WinForms の NotifyIcon。そのために Serene.App.csproj で `UseWindowsForms` を有効にし、WinForms の暗黙の using は外している）。左クリックで会話画面、右クリックで「会話を開く / 設定を開く / 3Dを起動 / 3Dを終了 / Serene を終了」。メニューを開くたびに 3D のボタンの有効・無効を更新する。

## desktop/Serene.App/Settings/ResidentSectionView.xaml(.cs)

[ソース](../desktop/Serene.App/Settings/ResidentSectionView.xaml.cs)

設定画面「起動と終了」。3つのチェック（Windows にサインインしたら起動、閉じるボタンでトレイへしまう、起動時に 3D も起動）を、変えたときにすぐ保存する。`Click` ではなく `Checked` / `Unchecked` で保存するので、キーボードや UI Automation でも保存される。

## desktop/Serene.App/SettingsStore.cs

[ソース](../desktop/Serene.App/SettingsStore.cs)

選択した壁紙画像のJSON設定を保存・復元する。

| 関数 | 役割 |
|---|---|
| `SettingsStore` | 設定ディレクトリからsettings.jsonのパスを作る。 |
| `LoadImagePath` | 保存済みの画像パスを返す。欠損・不正JSON・読み込み不能ならnull。 |
| `SaveImagePath` | 画像パスをJSONへ変換してバックアップ付きで置換保存する。 |
| `LoadResidentSettings` / `SaveResidentSettings` | `resident`（トレイと起動の設定）を読み書きする。値が真偽値でなければその項目だけ既定値にする。他のキーは保つ。 |
| `Settings` | JSONのImagePathを表す内部record。 |

## unity/Assets/Editor/SereneBuild.cs

[ソース](../unity/Assets/Editor/SereneBuild.cs)

Unity Editor用のプロジェクト検証とWindows描画アプリのビルド。実行時プレイヤーには入らない。

| 関数 | 役割 |
|---|---|
| `Validate` | シーンを開き、欠損Prefab・Script・オブジェクト参照と設定済み動作ステートを検証する。 |
| `ValidateAnimations` | キャラクターのAnimatorと設定パスを照合する。OverrideControllerも元の状態機械へ辿る。 |
| `CollectStates` | ネストした状態機械を含め、完全パスとMotionの辞書を作る。 |
| `BuildWindows` | 検証後にWindows64向け描画アプリをartifacts/rendererへビルドする。 |

## unity/Assets/Scripts/Characters/CharacterActionController.cs

[ソース](../unity/Assets/Scripts/Characters/CharacterActionController.cs)

キャラクターの動作遷移と、歩く・座る・作業・立つシナリオを調停する。Animatorと座席を使用し、経路生成はCharacterNavigationへ委譲する。

| 関数 | 役割 |
|---|---|
| `Awake` | 経路サービスとAnimatorを取得し、Root Motionを無効にする。 |
| `TrySetAction` | 現在の移動を止め、着席中なら立ち上がってから指定動作へ遷移する。 |
| `CancelWalkAndSit` | 進行中の歩行・着席を待機へ切り替える。 |
| `TryStartChairAction` | FurnitureSeatとHumanoidを検証し、経路生成後に着席シナリオを開始する。 |
| `TryFindPath` | 現在位置と目的地を経路サービスへ渡す。 |
| `WalkAndSit` | 障害物変更やドラッグを監視しながら歩行・着席・作業状態を進めるコルーチン。 |
| `StopMovement` | 実行中コルーチンを停止して参照を解放する。 |
| `FinishWorkDisplay` | 作業対象ディスプレイの状態を更新して連携を終了する。 |
| `StandUp` | 立ち上がりモーションと位置補間を実行して次の動作へ移る。 |
| `OnDisable` | 移動・作業を終了し、着席状態と立ち上がりフラグを解除する。 |
| `PlayAction` | 設定された動作名をハッシュへ変換して再生する。 |
| `PlayState` | Animatorの準備状態とステートの存在を確認してブレンド再生する。 |

補助関数（ローカル関数またはネイティブ呼び出し）：

| 関数 | 役割 |
|---|---|
| `ChairIsUnchanged` | 着席対象の存在・有効性・位置・回転・大きさが開始時から変わっていないか判定する。 |
| `CaptureObstacles` | 各家具の参照・有効性・ワールド行列を記録する。 |
| `LayoutChanged` | 家具一覧と記録値を比較して経路の再生成が必要か判定する。 |
| `Cancel` | 現在のコルーチン参照を解除し、待機への復帰を要求する。 |

## unity/Assets/Scripts/Characters/CharacterAnimationSettings.cs

[ソース](../unity/Assets/Scripts/Characters/CharacterAnimationSettings.cs)

CharacterAction列挙と、Animatorパス・ブレンド時間のInspector設定を定義する。

| 関数 | 役割 |
|---|---|
| `StateName` | 論理動作を設定済みAnimatorパスに対応付ける。 |
| `StateHash` | パスをAnimator用ハッシュへ変換し、空設定なら0を返す。 |

## unity/Assets/Scripts/Characters/CharacterExpressionController.cs

[ソース](../unity/Assets/Scripts/Characters/CharacterExpressionController.cs)

VRM用のICharacterExpressionTarget実装。対象モデル名を持たず、表情プリセットを設定できる。

| 関数 | 役割 |
|---|---|
| `Awake` | 同じGameObjectのVrm10Instanceを取得する。 |
| `OnGUI` | 有効な場合だけ表情切替のデバッグボタンを描く。 |
| `SetSmile` | 既存の呼び出し口としてTrySetSmileへ委譲する。 |
| `TrySetSmile` | VRM実行時が準備済みなら指定プリセットの重みを設定し、適用可否を返す。 |

## unity/Assets/Scripts/Characters/CharacterExpressionPipe.cs

[ソース](../unity/Assets/Scripts/Characters/CharacterExpressionPipe.cs)

Named Pipeサーバー。読み取ったバイト列を共通契約で検証し、表情インターフェースへ渡す。

| 関数 | 役割 |
|---|---|
| `OnEnable` | 表情対象を解決し、非同期の接続・受信・応答ループを開始する。パイプ使用中は再試行する。 |
| `OnDisable` | キャンセル要求とハンドル破棄で待機・通信を終了する。 |

## unity/Assets/Scripts/Characters/CharacterNavigation.cs

[ソース](../unity/Assets/Scripts/Characters/CharacterNavigation.cs)

部屋Geometryと家具Colliderから一時NavMeshを作り、歩行可能な経路を求める。

| 関数 | 役割 |
|---|---|
| `CharacterNavigation` | Geometry、明示的な床一覧、旧シーン用接頭辞を受け取る。 |
| `IsWalkable` | Rendererが指定された床配下か判定し、未指定時のみ名前接頭辞を使う。 |
| `TryFindPath` | 床・障害物からNavMeshを作り、開始点と終点を投影して完全な経路を返す。生成データは解放する。 |
| `AddObstacle` | Boundsを歩行不可領域のNavMeshBuildSourceへ変換する。 |

## unity/Assets/Scripts/Characters/ICharacterExpressionTarget.cs

[ソース](../unity/Assets/Scripts/Characters/ICharacterExpressionTarget.cs)

モデル形式に依存しない表情操作の契約。MonoBehaviourで実装し、成功可否を返す。

| 関数 | 役割 |
|---|---|
| `TrySetSmile` | 笑顔の有効・無効を適用する。未準備等で適用できない場合はfalse。 |

## unity/Assets/Scripts/Diagnostics/MainThreadWatchdog.cs

[ソース](../unity/Assets/Scripts/Diagnostics/MainThreadWatchdog.cs)

製品ビルドの 3D で、メインスレッドがフレームを終えなくなったことと、そのとき何をしていたかを Unity のログに書く。背景のスレッドが、毎フレーム更新される心拍を 0.25 秒ごとに見る。Editor では動かない。環境変数 `SERENE_WATCHDOG=0` で止められる。

| 関数 | 役割 |
|---|---|
| `Mark` | メインスレッドがこれから行う処理の名前を記録する（軽い処理）。Windows・GPU・ほかのプロセスを待つかもしれない処理の前に呼ぶ。フレームの段階（Update・LateUpdate・描画・描画後）は自動で記録する。マスコットでは入力の取得、全画面アプリの確認、最前面の維持、座れるウィンドウの列挙、ヒットテストの `ReadPixels` の前に呼んでいる。 |
| `Describe` | 停止の報告の1行を作る。 |

フレームが 2 秒終わらないと `[Watchdog] main thread has not finished a frame for … s …; last step: …`、止まったままなら 5・10・30・60 秒でもう一度、戻ったら `[Watchdog] main thread is back …` を書く。

## unity/Assets/Scripts/Diagnostics/LockRenderProbe.cs

[ソース](../unity/Assets/Scripts/Diagnostics/LockRenderProbe.cs)

ロック時の停止確認に使う診断コンポーネント。更新回数とカメラ描画回数を記録する。

| 関数 | 役割 |
|---|---|
| `OnEnable` | 計測カメラ・時刻を初期化し、描画終了イベントを購読する。既存仕様で30fpsとVSync無効を設定する。 |
| `OnDisable` | 描画終了イベントを解除する。 |
| `Update` | フレーム更新数を増やし、毎秒の計測ログを出す。 |
| `CountCameraRender` | 測定対象カメラの描画完了回数を増やす。 |

## unity/Assets/Scripts/Furniture/EditableFurniture.cs

[ソース](../unity/Assets/Scripts/Furniture/EditableFurniture.cs)

FurnitureId・ModelIdと、状態表示機能・表示調整値を持つ家具コンポーネント。FunctionとDisplayAdjustmentのsetterが表示へ反映する。StatusDisplayAdjustmentもこのファイルで定義する。

| 関数 | 役割 |
|---|---|
| `IsFinite` | 表示位置・角度のVector3が有限値か検証する。 |
| `InitializeIdentity` | 家具IDとモデルIDを設定し、機能・表示調整値を初期化する。 |

## unity/Assets/Scripts/Furniture/Editing/FurnitureDragInteraction.cs

[ソース](../unity/Assets/Scripts/Furniture/Editing/FurnitureDragInteraction.cs)

ポインター移動を床面方向の家具移動へ変換する。IsActive/HasMovedを公開し、確定時にCommittedを通知する。

| 関数 | 役割 |
|---|---|
| `Begin` | ドラッグ対象・開始位置・カメラに向いた基準平面を保持する。 |
| `Move` | 画面内のポインター差分を水平移動へ変換し、任意のグリッドへスナップする。 |
| `GroundDirection` | 視点軸を水平面に投影し、過大な奥行き移動を抑えた方向を作る。 |
| `End` | ドラッグを確定し、位置が変わっていればCommittedを発火する。 |
| `Cancel` | 開始位置へ戻し、履歴を作らずドラッグを終了する。 |

## unity/Assets/Scripts/Furniture/Editing/FurnitureEditController.cs

[ソース](../unity/Assets/Scripts/Furniture/Editing/FurnitureEditController.cs)

編集セッションの状態・Inspector参照・サービスを保持するMonoBehaviour本体。他のpartialファイルと同じインスタンスである。

| 関数 | 役割 |
|---|---|
| `ResetRoomSwitchState` | Play開始時に部屋切替の一時的な再編集状態をリセットする。 |
| `LateUpdate` | 選択表示・編集UI・Save通知とボタン位置を更新する。 |
| `OnDisable` | UIを閉じ、クリック・ドラッグ・選択表示を解除する。 |
| `OnApplicationFocus` | フォーカスを失ったら操作をキャンセルする。 |
| `OnDestroy` | 生成UIと選択表示を破棄する。 |
| `IsImportedModel` | GLBキャッシュ形式のモデルIDかを共通判定へ委譲する。 |
| `Start` | 設定を検証し、家具を登録してカメラ/UIを生成し、保存配置を読み込む。 |
| `SetEditMode` | 編集モードを切り替え、選択・ドラッグ・Save表示を更新する。 |

## unity/Assets/Scripts/Furniture/Editing/FurnitureEditController.Input.cs

[ソース](../unity/Assets/Scripts/Furniture/Editing/FurnitureEditController.Input.cs)

キーボード・ポインター入力を解釈し、編集操作へ変換する。ファイルIOは担当しない。

| 関数 | 役割 |
|---|---|
| `Update` | 処理中・入力欄フォーカスを確認し、編集キーとポインター操作を受け付ける。 |
| `PreviewCharacterAction` | 1〜6キーを動作へ対応付ける。作業時は有効な最寄りの状態表示を選ぶ。 |
| `UpdateFurniturePointer` | クリック・ドラッグ・Esc・UI上のポインターを調停する。 |
| `CompleteFurnitureClick` | クリック時間・距離からダブルクリックを判定して選択を解除する。 |
| `ClearFurnitureClicks` | 押下対象と前回クリックをリセットする。 |
| `SelectFurniture` | カメラからのRaycastで家具を選択する。 |
| `SelectFurnitureFromList` | 未確定入力を反映して一覧で指定された家具を選ぶ。 |
| `MoveFurniture` | 矢印・Pageキーの位置変更を適用する。 |
| `RotateAndScaleFurniture` | Q/RとZ/Xによる回転・均等拡縮を適用する。 |

## unity/Assets/Scripts/Furniture/Editing/FurnitureEditController.Layout.cs

[ソース](../unity/Assets/Scripts/Furniture/Editing/FurnitureEditController.Layout.cs)

編集状態と保存・復元を調停する。オブジェクトの段階生成、部屋切替、ロック画像と保存結果を管理する。

| 関数 | 役割 |
|---|---|
| `TrySwitchRoom` | 現在の配置を保存して部屋選択を更新し、同じシーンを再読み込みする。失敗時は選択を戻す。 |
| `SaveLayout` | Unityボタン等から呼ぶ保存入口。 |
| `ExportLockImage` | 入力と読込失敗状態を検証し、選択表示を解除してPNG生成を呼ぶ。 |
| `CollectLockImageExclusions` | 明示Transform・操作キャラクター・旧ルート名から除外対象を集める。 |
| `ShowSaveFeedback` | Saveボタンの一時的な結果文と終了時刻を設定する。 |
| `ClearSaveFeedback` | 通知を解除して既定のボタン文へ戻す。 |
| `TrySaveLayout` | 編集中・入力値の確定を確認して保存し、結果をUIへ返す。 |
| `TryWriteLayout` | 家具ID・配置値・欠損モデル情報を検証し、対応バージョンのJSONを保存する。 |
| `LoadLayoutAsync` | 保存ファイルのバージョンごとに復元を振り分け、失敗時に上書き保存を禁止する。 |
| `IsModelReplacement` | 初期家具のモデルが取り込みGLBへ交換されているか判定する。 |
| `RestoreRoomLayoutAsync` | 保存データを検証し、追加モデルを準備してから既存シーンへ反映する。未反映モデルを記録する。 |
| `TryGetFurnitureById` | 初期家具のID辞書を作り、空ID・重複・欠損参照を検出する。 |
| `RestorePlacement` | 1点分の名前・機能・位置、必要に応じ回転と拡縮を適用する。 |

## unity/Assets/Scripts/Furniture/Editing/FurnitureEditController.Operations.cs

[ソース](../unity/Assets/Scripts/Furniture/Editing/FurnitureEditController.Operations.cs)

家具の追加・削除・複製・交換とプロパティ変更を実行し、Undo/Redoを登録する。

| 関数 | 役割 |
|---|---|
| `MoveFurnitureToSpawnPoint` | 選択家具を追加基準位置へ移し、変更を履歴へ記録する。 |
| `ApplyFurnitureProperties` | UIで確定した名前・位置・回転・サイズを選択家具へ適用する。 |
| `RecordDragEdit` | ドラッグ確定前の位置をPoseへ変換して履歴を登録する。 |
| `RecordTransformEdit` | 変更前後のPose・名前を比較し、実際の変更だけを記録する。 |
| `ApplyFurniturePose` | 履歴で保持したPose・名前を適用し、選択状態を更新する。 |
| `SetFurniturePresent` | 家具の有効状態、一覧、初期家具の削除記録、選択をまとめて変更する。 |
| `IsInitialFurnitureId` | IDが初期配置に含まれるか判定する。 |
| `ReplaceFurnitureModel` | GLBを選択・準備し、既存家具の姿勢と機能を引き継いで交換する。 |
| `SwapFurniture` | 一覧内のオブジェクトを置き換えて旧側を無効、新側を有効にする。 |
| `DuplicateFurniture` | 元モデルを生成し、姿勢・名前・機能を複製する。 |
| `FindSceneCopySource` | scene-copy:に記録された初期家具IDから複製元を探す。 |
| `CreateFurnitureFromModelAsync` | シーン複製、登録Prefab、GLB読み込みをModelIdで振り分ける。 |
| `AddDefaultFurniture` | Nキーの既定ModelIdを汎用追加APIへ渡す。 |
| `TryAddPrefabFurniture` | 登録ModelIdのPrefabを追加位置へ生成する。操作不可・未登録ならfalse。 |
| `ImportFurniture` | ファイル選択、GLBキャッシュ、非同期生成、配置と履歴追加を調停する。 |
| `RemoveSelectedFurniture` | 選択家具を無効化し、削除記録と復元用履歴を作る。 |
| `RestoreInitialFurniture` | 設定された復元対象IDの家具を初期Pose・名前へ戻す。 |
| `ApplyDisplayAdjustment` | 状態表示の位置・角度・サイズ補正を設定し、履歴へ記録する。 |
| `ToggleStatusDisplay` | 状態表示機能のON/OFFと履歴を更新する。 |
| `LoadImportedFurnitureAsync` | 所有シーンが生存しているかの判定を添えてGLB生成サービスへ委譲する。 |
| `InitializePrefabCatalog` | 既定Prefabと追加定義から辞書を構築し、空・重複・予約IDを拒否する。 |

補助関数（ローカル関数またはネイティブ呼び出し）：

| 関数 | 役割 |
|---|---|
| `Restore` | 初期家具のPoseと名前を戻して有効化する。 |
| `Add` | 1件のPrefab定義を検証してカタログへ登録する。 |

## unity/Assets/Scripts/Furniture/Editing/FurnitureEditHistory.cs

[ソース](../unity/Assets/Scripts/Furniture/Editing/FurnitureEditHistory.cs)

編集中の操作履歴。容量を制限し、Undo後の新規編集ではRedo分岐を捨てる。

| 関数 | 役割 |
|---|---|
| `FurnitureEditHistory` | 1以上の履歴容量を受け取る。 |
| `Record` | Action形式のUndo/Redoを成功扱いの履歴へ変換する。 |
| `RecordTry` | 成功可否を返す操作を登録し、古い履歴とRedo分岐を整理する。 |
| `Undo` | 直前操作を戻す。失敗なら履歴位置を変更しない。 |
| `Redo` | 次の操作を再適用する。失敗なら履歴位置を変更しない。 |

## unity/Assets/Scripts/Furniture/Editing/FurnitureOutline.cs

[ソース](../unity/Assets/Scripts/Furniture/Editing/FurnitureOutline.cs)

選択家具の外周を描画するための描画オブジェクトを管理する。

| 関数 | 役割 |
|---|---|
| `Show` | 対象の輪郭表示を用意する。 |
| `Clear` | 生成した輪郭表示を破棄する。 |

## unity/Assets/Scripts/Furniture/Editing/FurnitureSurfaceHighlight.cs

[ソース](../unity/Assets/Scripts/Furniture/Editing/FurnitureSurfaceHighlight.cs)

選択中の家具の表面強調と輪郭を管理し、選択解除時に元の表示へ戻す。

| 関数 | 役割 |
|---|---|
| `SetSelection` | 対象が変わった場合に以前の表示を解除し、新しい対象へ強調を適用する。 |
| `Clear` | 強調用の素材・表示と輪郭を解除する。 |

## unity/Assets/Scripts/Furniture/FurnitureDisplayAnchor.cs

[ソース](../unity/Assets/Scripts/Furniture/FurnitureDisplayAnchor.cs)

状態表示を貼り付ける基準Transform・位置・回転・幅を指定する。

| 関数 | 役割 |
|---|---|
| `TryGetPlacement` | 設定値を検証してCanvas作成用の基準・姿勢・スケールを返す。 |
| `ConfigureLegacyMonitor` | 旧サンプルの傾斜モニター面に合うアンカーを初期化する。 |
| `IsFinite` | アンカーの位置・角度を検証する。 |

## unity/Assets/Scripts/Furniture/FurnitureGeometry.cs

[ソース](../unity/Assets/Scripts/Furniture/FurnitureGeometry.cs)

複数Rendererを家具ルート座標の境界へまとめる共通幾何処理。

| 関数 | 役割 |
|---|---|
| `TryGetLocalBounds` | Renderer境界の8頂点をルート座標へ変換して統合Boundsを返す。 |

## unity/Assets/Scripts/Furniture/FurniturePose.cs

[ソース](../unity/Assets/Scripts/Furniture/FurniturePose.cs)

位置・ローカル回転・ローカルスケールを持つ不変スナップショット。

| 関数 | 役割 |
|---|---|
| `FurniturePose` | Transformから姿勢を取得する。位置だけ明示的に上書きできる。 |
| `Matches` | 別のPoseと位置・回転・スケールを比較する。 |
| `Apply` | 保持した姿勢を存在する家具へ適用する。 |

## unity/Assets/Scripts/Furniture/FurniturePrefabEntry.cs

[ソース](../unity/Assets/Scripts/Furniture/FurniturePrefabEntry.cs)

Inspector用のModelIdとEditableFurniture Prefabの対応データ。関数は持たない。

## unity/Assets/Scripts/Furniture/FurnitureSeat.cs

[ソース](../unity/Assets/Scripts/Furniture/FurnitureSeat.cs)

モデル名に依存せず、腰・接近位置・向きを家具ローカル座標で指定する。

| 関数 | 役割 |
|---|---|
| `TryGetPose` | 座席アンカーをワールド座標へ変換し、有限値と方向を検証する。 |
| `ConfigureFromBounds` | 旧サンプル椅子のBoxColliderから従来の座面・接近点を設定する互換初期化。 |
| `IsFinite` | アンカー値のVector3を検証する。 |

## unity/Assets/Scripts/Furniture/FurnitureStatusDisplay.cs

[ソース](../unity/Assets/Scripts/Furniture/FurnitureStatusDisplay.cs)

家具のWorld Space Canvasを生成し、Ready/Working/Doneと表示補正を反映する。StatusDisplayInput/Stateも定義する。

| 関数 | 役割 |
|---|---|
| `ApplyAdjustment` | 基準姿勢に位置・回転・大きさの補正を反映する。 |
| `Show` | 状態表示を生成・表示または非表示にし、非表示時はReadyへ戻す。 |
| `NextSampleState` | 手動プレビュー用に次の状態へ切り替える。 |
| `TrySetState` | 入力元の許可と表示状態を確認して更新する。 |
| `AllowsStateUpdate` | 入力元と状態の組み合わせを許可判定する。現状はEditorSample/CharacterScenarioのみ。 |
| `UpdateLabel` | 状態に対応する文字列と色を設定する。 |
| `CreateDisplay` | 明示アンカーがあれば使用し、なければ家具の境界上方へ配置する。 |
| `CreateCanvas` | 背景・テキストを持つWorld Space Canvasを作り、基準姿勢を保持する。 |

## unity/Assets/Scripts/Furniture/Import/GlbFileValidator.cs

[ソース](../unity/Assets/Scripts/Furniture/Import/GlbFileValidator.cs)

Unityに依存しないGLBバイナリ構造の検証。既定上限100 MiB。JSON内容の構文解析やメッシュ生成は担当しない。

| 関数 | 役割 |
|---|---|
| `Read` | サイズ、magic、版、宣言長、チャンク境界・並びを検証し、検証済みバイト列を返す。 |

## unity/Assets/Scripts/Furniture/Import/ImportedFurnitureLoader.cs

[ソース](../unity/Assets/Scripts/Furniture/Import/ImportedFurnitureLoader.cs)

UniGLTFでモデルを読み込み、編集可能な家具ルートを組み立てる。

| 関数 | 役割 |
|---|---|
| `LoadAsync` | メッシュを読み込み、床に原点を揃え、BoxCollider・家具ID・状態表示を用意する。失敗時は生成物を破棄する。 |

## unity/Assets/Scripts/Furniture/Import/ImportedModelId.cs

[ソース](../unity/Assets/Scripts/Furniture/Import/ImportedModelId.cs)

GLBキャッシュIDの形式と安全なファイル名を定義する。

| 関数 | 役割 |
|---|---|
| `IsImported` | IDがglb-接頭辞を持つか判定する。完全な書式検証はGetPathで行う。 |
| `GetPath` | glb-と64文字の小文字16進数を検証してキャッシュ内のパスを返す。 |

## unity/Assets/Scripts/Furniture/Import/ImportedModelStore.cs

[ソース](../unity/Assets/Scripts/Furniture/Import/ImportedModelStore.cs)

自己完結GLBの検証、SHA256による重複排除、キャッシュ保存を担当する。

| 関数 | 役割 |
|---|---|
| `ImportedModelStore` | キャッシュ用ディレクトリを受け取る。 |
| `GetPath` | IDの検証とパス生成をImportedModelIdへ委譲する。 |
| `Cache` | 拡張子・バイナリ構造・外部参照を検証し、SHA256のIDで保存する。 |
| `ValidateEmbeddedUri` | URIが空またはdata:であることを要求し、外部ファイル参照を拒否する。 |

## unity/Assets/Scripts/Furniture/LegacyFurnitureDefaults.cs

[ソース](../unity/Assets/Scripts/Furniture/LegacyFurnitureDefaults.cs)

既存のサンプルModelIdに対応するアンカーを初期化する互換層。新しい家具の登録先には使わない。

| 関数 | 役割 |
|---|---|
| `Configure` | 旧Kenney椅子の座席、旧モニターの表示面が未設定なら追加する。 |

## unity/Assets/Scripts/Furniture/Persistence/FurniturePlacementValidator.cs

[ソース](../unity/Assets/Scripts/Furniture/Persistence/FurniturePlacementValidator.cs)

配置データの機能列挙・表示調整・位置・回転・スケールを検証する。

| 関数 | 役割 |
|---|---|
| `Validate` | 不正な機能、NaN/Infinity、非正スケール、無効回転をInvalidDataExceptionで拒否する。 |
| `IsFinite` | 単一数値のNaN/Infinityを判定する。 |

## unity/Assets/Scripts/Furniture/Persistence/RoomLayout.cs

[ソース](../unity/Assets/Scripts/Furniture/Persistence/RoomLayout.cs)

シリアライズ型RoomLayoutとFurniturePlacement。version/items/removedInitialIdsと各家具の姿勢・機能を保持する。フィールド名は保存互換のため維持。関数は持たない。

## unity/Assets/Scripts/Furniture/Persistence/RoomLayoutStore.cs

[ソース](../unity/Assets/Scripts/Furniture/Persistence/RoomLayoutStore.cs)

配置JSONの読み書き。Unityオブジェクトの生成や有効無効の変更は担当しない。

| 関数 | 役割 |
|---|---|
| `Load` | JSONを読み、バージョン1/2の単一家具形式をitems配列へ正規化する。 |
| `Save` | JSONを生成してAtomicFileで保存し、前回版を.bakに残す。 |

## unity/Assets/Scripts/Furniture/SceneFurnitureRegistry.cs

[ソース](../unity/Assets/Scripts/Furniture/SceneFurnitureRegistry.cs)

シーン直下の家具を編集対象へ登録する初期化サービス。

| 関数 | 役割 |
|---|---|
| `Register` | 必要なら境界Collider・家具ID・表示コンポーネントを用意して初期家具一覧へ加える。互換アンカーも設定する。 |

## unity/Assets/Scripts/Platform/FrameRatePolicy.cs・RenderPacing.cs

[ソース](../unity/Assets/Scripts/Platform/FrameRatePolicy.cs)・[ソース](../unity/Assets/Scripts/Platform/RenderPacing.cs)

常駐中の描画の上限。プロジェクトは `vSyncCount: 0` なので、上限がないと GPU が許す限り描き続ける。ビルドした 3D アプリでは、ウィンドウが前面のとき 60 fps、それ以外（ほかのアプリが前面、Lively の壁紙として表示）は 30 fps にする。Unity Editor の Play は変えない。

| 関数 | 役割 |
|---|---|
| `FrameRatePolicy.TargetFor` | 前面かどうかから目標 fps を返す（UnityEngine に依存しないので .NET のテストで確かめる）。 |
| `RenderPacing.Install` | 起動時に自動で見えないオブジェクトを作って取り付ける。シーンの変更は不要。 |
| `RenderPacing.OnApplicationFocus` | 前面・背面の切り替えで `Application.targetFrameRate` を変える。 |
| `RenderPacing.Update` | 環境変数 `SERENE_RENDER_STATS=1` のときだけ、実際の fps を 5 秒ごとに Player.log へ書く（性能の確認用）。 |

## unity/Assets/Scripts/Platform/WindowPing.cs

[ソース](../unity/Assets/Scripts/Platform/WindowPing.cs)

マスコットモードで Windows が 3D を「応答なし」と誤って判断しないようにする。マスコットのウィンドウ（透明・最前面・前面にならない）では、Unity は描画もメッセージ処理も続けているのに、Windows は数秒で「応答なし」と判断し、止まった絵（Ghost）をかぶせる。キャラクターが止まって見え、クリックすると「応答していません」が出て、閉じると 0xCFFFFFFF で終わる。

メインスレッドから毎フレーム `PeekMessage` を呼んでも直らなかった。別のスレッドから送ったメッセージを処理すると直るので、別スレッドから 1 秒ごとに自分のウィンドウへ `WM_NULL` を送る（`SendMessageTimeout`、2 秒で打ち切り）。メインスレッドが本当に止まったときは、このメッセージも処理されないので、Windows の判定・Serene の応答確認・`MainThreadWatchdog` はそのまま働く。

| 関数 | 役割 |
|---|---|
| `Install` | 起動時に自動で見えないオブジェクトを作って取り付ける。環境変数 `SERENE_WINDOW_PING=0` のときは何もしない（比べるとき用）。 |
| `Update` | プレイヤーのウィンドウを探し（見つかるまで 0.5 秒ごと）、送り先にする。`SERENE_WINDOW_PING_LOG=1` のときだけ、Windows が「応答なし」と判断したフレーム数を 10 秒ごとに Player.log へ書く（`[WindowPing] hung by Windows …`）。 |
| `Ping` | 別スレッドで 1 秒ごとに `WM_NULL` を送る。終了の時（`Application.quitting`）に止まる。 |

## unity/Assets/Scripts/Platform/WindowsGlbFileDialog.cs

[ソース](../unity/Assets/Scripts/Platform/WindowsGlbFileDialog.cs)

WindowsネイティブのGLBファイル選択。OPENFILENAME構造体とP/Invoke宣言もこのファイルに閉じ込める。

| 関数 | 役割 |
|---|---|
| `SelectFile` | GLBファイルの選択結果を返す。キャンセル時はnull、非Windows環境ではPlatformNotSupportedExceptionを返す。 |

補助関数（ローカル関数またはネイティブ呼び出し）：

| 関数 | 役割 |
|---|---|
| `GetOpenFileNameW` | comdlg32のファイル選択を呼び出すP/Invoke宣言。 |
| `CommDlgExtendedError` | ファイル選択の失敗コードを取得するP/Invoke宣言。 |
| `GetActiveWindow` | ダイアログの所有ウィンドウを取得するP/Invoke宣言。 |

## unity/Assets/Scripts/Rooms/RoomCameraPreset.cs

[ソース](../unity/Assets/Scripts/Rooms/RoomCameraPreset.cs)

部屋ごとのカメラプリセット・永続化・Undo/Redo連携を管理する。内部View/Settings型で保存する。

| 関数 | 役割 |
|---|---|
| `Copy` | 内部Viewの値を複製する。 |
| `RoomCameraPreset` | 現在のカメラから既定値を作り、既存ファイルと旧形式を読み込む。 |
| `TrySwitch` | 次・前のプリセット選択を保存し適用する。 |
| `TryAdjustZoom` | 透視ならFOV、平行投影なら表示サイズを調整する。 |
| `TryAdjustLook` | 上下限を考慮してピッチ・ヨーを変更する。 |
| `TryResetView` | 選択中プリセットの方向とズームを初期値へ戻す。 |
| `FindDefaultView` | 現在のプリセット名に対応する初期値を探す。 |
| `TrySaveEditedView` | 値を検証し、実際の変更がある場合だけ保存する。 |
| `TryCommitEdit` | 設定を保存・適用し、前後の設定を履歴へ登録する。 |
| `TryRestore` | 履歴の設定を復元し、HistoryRestoredを通知する。 |
| `TrySaveAndApply` | 保存に成功した設定だけカメラと現在値へ反映する。 |
| `CreateViews` | 既定・左・右の三つのカメラ設定を作る。 |
| `Orbit` | 注視点の周りを指定角度だけ回したプリセットを生成する。 |
| `Write` | AtomicFileでカメラ設定を置換保存する。 |
| `Apply` | Transform、投影種別、FOV、クリップ面等を反映する。 |
| `IsValid` | プリセット名と数値範囲を検証する。 |
| `IsFinite` | Vector3の有限性を検証する。 |

## unity/Assets/Scripts/Rooms/RoomLockImage.cs

[ソース](../unity/Assets/Scripts/Rooms/RoomLockImage.cs)

一時的にキャラクターとUIを隠し、URP経由で1920×1080のPNGを作る。

| 関数 | 役割 |
|---|---|
| `Export` | 除外参照を検証して描画し、表示状態とRenderTextureをfinallyで復元してからPNGを置換保存する。 |

## unity/Assets/Scripts/Rooms/RoomTemplate.cs

[ソース](../unity/Assets/Scripts/Rooms/RoomTemplate.cs)

三つの部屋プリセットの識別、保存ファイル名、既定カメラ・照明を定義する。

| 関数 | 役割 |
|---|---|
| `RoomTemplate` | 部屋ID・表示名・ファイル接尾辞を保持する。 |
| `LoadSelection` | PlayerPrefsのIDから部屋を選ぶ。未登録なら既定部屋。 |
| `SaveSelection` | 現在の部屋IDをPlayerPrefsへ保存する。 |
| `SettingsFile` | データ種別と部屋接尾辞から保存ファイル名を作る。 |
| `ApplyDefaults` | 同じシーンに部屋ごとのカメラ・照明の既定調整を適用する。 |

## unity/Assets/Scripts/Shared/AtomicFile.cs

[ソース](../unity/Assets/Scripts/Shared/AtomicFile.cs)

UnityにもWPFにも依存しない同一ディレクトリでの一時ファイル保存と置換。

| 関数 | 役割 |
|---|---|
| `WriteText` | UTF-8のBOMなしバイト列へ変換してWriteBytesへ渡す。 |
| `WriteBytes` | 一時ファイルを書き、既存ファイルを置換または新規移動する。任意でバックアップを作り、一時物を整理する。 |

## unity/Assets/Scripts/Shared/RuntimeContract.cs

[ソース](../unity/Assets/Scripts/Shared/RuntimeContract.cs)

Windows/Unityが共有するアプリ既定名、Named Pipe名、ExpressionCommand、応答バイトを定義する。

| 関数 | 役割 |
|---|---|
| `ResolvePipeName` | 環境変数、明示設定、既定値の優先順で通信名を返す。 |
| `TryDecodeExpression` | 受信値0/1だけを有効な笑顔切替として受理する。 |

## unity/Assets/Scripts/UI/FurnitureListPanel.cs

[ソース](../unity/Assets/Scripts/UI/FurnitureListPanel.cs)

家具一覧、操作説明、カメラ、部屋の各パネルを生成・更新する。

| 関数 | 役割 |
|---|---|
| `FurnitureListPanel` | UIを生成し、選択・部屋切替・カメラ等のコールバックを接続する。 |
| `ToggleBody` | 指定内容の展開・収納を切り替える。 |
| `ShowRoomSelection` | 部屋選択の内容を表示する。 |
| `ShowMissingModels` | 未復元モデル数の表示を更新する。 |
| `ShowBody` | 指定された内容だけを表示して高さを調整する。 |
| `Refresh` | 画面サイズ・ページ・有効家具・選択行を更新する。 |
| `AddNavigationButton` | ナビゲーション用の小型中央揃えボタンを生成する。 |
| `AddButton` | 一覧パネル用のボタンとラベルを生成し、クリックを接続する。 |

補助関数（ローカル関数またはネイティブ呼び出し）：

| 関数 | 役割 |
|---|---|
| `RefreshCameraLabels` | カメラ選択名・ズーム・リセット可否を更新する。 |
| `SwitchCamera` | ドラッグを止めてプリセットを切り替え、結果を表示する。 |
| `AdjustZoom` | ズーム変更を保存して結果表示を更新する。 |
| `AdjustLook` | カメラ方向の変更を保存して結果を表示する。 |

## unity/Assets/Scripts/UI/FurnitureTransformPanel.cs

[ソース](../unity/Assets/Scripts/UI/FurnitureTransformPanel.cs)

家具の名前・位置・回転・拡縮・表示機能を編集するUI。IsTextInputFocusedでゲーム入力の抑制を支援する。

| 関数 | 役割 |
|---|---|
| `FurnitureTransformPanel` | 編集Canvas、入力欄、一覧パネル、各操作ボタンを生成する。 |
| `ShowRoomSelection` | 一覧パネルの部屋選択へ委譲する。 |
| `ShowMissingModels` | 一覧パネルの未復元モデル表示へ委譲する。 |
| `UpdateEditor` | 表示可否と選択対象を同期し、変更された家具値を表示する。 |
| `SetTarget` | 編集対象を切り替えて入力欄を更新する。 |
| `MovePanel` | ヘッダードラッグによる移動量を求める。 |
| `PlacePanel` | 編集パネルを画面内に配置する。 |
| `TryApplyPending` | 名前・数値・正スケールを検証し、コールバック経由で変更を確定する。 |
| `Refresh` | 対象家具の値を入力欄へ書き戻し、未確定フラグを解除する。 |
| `Input` | 入力欄を作り、変更・Enter確定イベントを設定する。 |
| `Button` | 編集パネル用のボタンと中央揃えラベルを生成する。 |
| `Dispose` | 生成Canvasと動的フォント・素材を解放する。 |

補助関数（ローカル関数またはネイティブ呼び出し）：

| 関数 | 役割 |
|---|---|
| `AdjustAxis` | 状態表示の位置または角度を指定軸方向へ調整する。 |
| `AdjustSize` | 状態表示の拡縮補正を許可範囲へ収めて適用する。 |

## unity/Assets/Scripts/UI/ResponsiveSaveButton.cs

[ソース](../unity/Assets/Scripts/UI/ResponsiveSaveButton.cs)

Saveボタンを画面内へ収めるレスポンシブ配置。

| 関数 | 役割 |
|---|---|
| `Apply` | 画面またはCanvasの範囲を調べてボタンのアンカー・位置・サイズを調整する。 |

## unity/Assets/Scripts/UI/RuntimeUi.cs

[ソース](../unity/Assets/Scripts/UI/RuntimeUi.cs)

一覧パネルと編集パネルが共有する低水準UI部品。

| 関数 | 役割 |
|---|---|
| `Box` | 左上基準のRectTransformを生成する。 |
| `Label` | 指定領域にTextMeshProUGUIの基本ラベルを生成する。 |

## プロジェクト・設定・テスト

| ファイル | 責務 |
|---|---|
| `desktop/Serene.App/Serene.App.csproj` | .NET 10 WPF、出力名、既定画像リソース、共有ソースのリンクを定義 |
| `tests/RegressionTests/RegressionTests.csproj` | NuGetのテストフレームワークなしで、実際の共通コードとサービスをリンクしてテストする実行プロジェクト |
| `tests/RegressionTests/Program.cs` | GLB破損、キャッシュID、保存成功/失敗、設定復元、Undo/Redo、Lively引数、Named Pipe往復・切断・拒否・期限を検証 |
| `.gitignore` | キャッシュ、実行時データ、ビルド出力等を除外 |
| `.gitattributes` | ソース・Unity YAMLのテキスト扱いとモデル・画像のバイナリ扱いを定義 |
| `unity/Packages/manifest.json` / `packages-lock.json` | Unity依存パッケージと解決済みバージョン |
| `unity/ProjectSettings/ProjectVersion.txt` | Unity 6000.6.12f1を指定 |
| `unity/ProjectSettings/EditorBuildSettings.asset` | 起動・ビルド対象シーンと入力設定 |
| `unity/ProjectSettings/ProjectSettings.asset` | 製品名、会社名、アプリ識別子、プレイヤー設定 |

テスト内の `Temporary` は専用の一時ディレクトリを生成し、処理後にそこだけを削除します。`Check` / `Throws` / `ThrowsAsync` は検証用アサーションです。`Glb` はテスト用バイナリの組み立て、`TestPipe` は一時Named Pipeサーバーとの実通信を担当します。各 `Test...` 関数の目的と実行結果はコンソールに表示されます。

`Assets/TutorialInfo/Readme.cs` と `Editor/ReadmeEditor.cs` はUnityのテンプレート文書表示用です。`ReadmeEditor` はInspector表示・レイアウト・削除操作等のEditor機能を持ち、アプリの実行時ロジックには使いません。

## 回帰テスト内の関数

| 関数 | 検証する内容 |
|---|---|
| `TestProtocol` | 全256バイト値のうち0/1だけを受理 |
| `TestPipeConfiguration` | 通信名の環境変数優先順位と設定復元 |
| `TestGlb` | 正常構造、サイズ上限、破損ヘッダー・版・長さ・チャンク |
| `TestModelIds` | 正常なハッシュIDとパストラバーサル・大小文字・長さの拒否 |
| `TestAtomicWrite` | UTF-8保存、置換、前回版バックアップ、一時ファイル整理 |
| `TestFailedWrite` | Windowsのファイルロックによる置換失敗時の元ファイル保持 |
| `TestSettings` | 初回、画像パスの保存復元、不正JSONからの既定値復帰 |
| `TestHistory` | Undo/Redo、分岐破棄、容量制限、失敗時の履歴位置 |
| `TestLivelyArguments` | 日本語・空白のあるパス、モニター選択、設定不備 |
| `TestPipe` | 実通信でのコマンド送信と成功・拒否・切断の識別 |
| `TestTimeout` | 未接続時の期限と不正送信コマンドの拒否 |
| `TestUnresponsiveServer` | 接続済みでも応答がない場合の期限 |
| `TestCancellation` | 呼び出し元からのキャンセル |
| `Temporary` | テスト専用ディレクトリを作り、範囲を確認して後片付け |
| `Sync` | 同期テストを非同期実行一覧へ適合 |
| `Check` / `Throws` / `ThrowsAsync` | 条件と例外の検証 |
| `Glb` | テスト用のGLBヘッダー・チャンク生成 |
| `Serve` | TestPipe内のローカル関数。受信コマンドを検証して応答または切断 |
