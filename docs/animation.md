# アニメーションの作成・取り込み

## 現在の仕組み

`Assets/Animator/ShinoAnimator.controller` の `Base Layer` に `Idle`、`Walking`、`Sitting`、`Working`、`SitDown`、`StandUp` があります。`CharacterAnimationSettings` の既定値がこれらのステートを参照します。改名する場合は `CharacterActionController` のAnimations設定も更新してください。既存クリップは `Assets/Animations/UAL1_Standard.fbx` 由来です。

## 制作

1. Blender等でキャラクターに対応したHumanoid骨格を用意します。単位はm、足元を床に合わせます。
2. 待機・歩行・座ったままの動作はループの先頭と末尾を合わせます。座る・立つは単発です。
3. 現在の移動処理はコードで位置を制御し、Root Motionを無効にしています。原点付近で動くin-placeクリップを作り、意図しないルート移動を除去します。
4. FBXで骨格とアニメーションを書き出します。制作元の `.blend` は `art-source/` 等に別保存し、Unityに読み込ませるFBXと区別します。

## Unityへの取り込み

1. FBXを `Assets/Animations/Team/` に入れます。
2. Import SettingsのRigをHumanoidにして、Avatarの骨対応を確認します。別モデルからの動作なら、そのFBXのAvatarを作成してHumanoidリターゲットを使います。
3. Animationでクリップ区間とLoop Timeを設定します。`SitDown` / `StandUp` はループをOFFにします。既存FBXの設定も参考にしてください。
4. Animatorの該当ステートのMotionを新しいクリップに差し替えます。既存FBXを先に削除しないでください。
5. Playで `E` → `1`〜`6` を確認します。特に足の滑り、腰の高さ、座面との位置、座る・立つ動作のつながりを確認します。
6. FBX本体・`.meta`・変更したcontrollerを一緒に共有します。

新しい動作の追加はクリップを入れるだけでは完了しません。ステートと `CharacterActionController` の対応、プレビュー操作、AIからの依頼（Action Intent）との対応を追加してください。AIが使える動作の一覧と、手を振る・うなずくなどの `gesture` を足す方針は [メッセージ契約](message-contract.md) §6 にあります。表情は `CharacterExpressionController.TrySetSmile` とVRM Expressionで制御しており、骨格アニメーションとは別経路です。

参考：[Unity Humanoid](https://docs.unity3d.com/6000.0/Documentation/Manual/ConfiguringtheAvatar.html)、[Blenderアニメーション](https://docs.blender.org/manual/en/latest/animation/index.html)。リンク先は制作時にバージョンとの対応を確認してください。
