#nullable enable

namespace Serene.Desktop.Settings;

// The keys and mouse actions of Serene and its 3D, and when each one works, for the "ショートカットキー" page.
// The 3D reads its keys in unity/Assets/Scripts/Furniture/Editing/FurnitureEditController.Input.cs and
// Mascot/MascotWindow*.cs; keep this list in step with them.
internal sealed record ShortcutEntry(string Keys, string Action, string Condition);

internal sealed record ShortcutGroup(string Title, string Note, IReadOnlyList<ShortcutEntry> Entries);

internal static class ShortcutCatalog
{
    public const string SelectedFurniture = "家具を選んでいるとき";

    public static IReadOnlyList<ShortcutGroup> Groups { get; } = new[]
    {
        new ShortcutGroup(
            "会話ウィンドウ",
            "Serene の会話ウィンドウと、横に開いた会話で使えます。",
            new[]
            {
                new ShortcutEntry("Enter", "入力した文を送る", "入力欄に文字を入れているとき"),
                new ShortcutEntry("Shift + Enter", "改行する", "入力欄に文字を入れているとき"),
            }),
        new ShortcutGroup(
            "3D（ウィンドウ表示）",
            "3D の表示が「ウィンドウ」のときだけ使えます。3D の画面をクリックしてからキーを押してください。壁紙・マスコットのときは、キーが 3D に届きません。",
            new[]
            {
                new ShortcutEntry("E", "家具の編集を始める・終える", "いつでも（家具の名前などを入力している間は除く）"),
                new ShortcutEntry("8", "待機中の行動（座る・うたた寝など）をすぐ始める", "座れるベッドか椅子と、そこまでの通路があるとき"),
            }),
        new ShortcutGroup(
            "3D の家具の編集中",
            "E で編集を始めてから使えます。家具の名前などを入力している間は、キーは入力に使われます。",
            new[]
            {
                new ShortcutEntry("クリック", "家具を選ぶ", "いつでも"),
                new ShortcutEntry("ドラッグ", "家具を動かす", SelectedFurniture),
                new ShortcutEntry("ダブルクリック", "選んでいる家具の選択を外す", SelectedFurniture),
                new ShortcutEntry("← → ↑ ↓", "前後左右に動かす（Shift を押しながらだと細かく）", SelectedFurniture),
                new ShortcutEntry("Page Up / Page Down", "上下に動かす（Shift を押しながらだと細かく）", SelectedFurniture),
                new ShortcutEntry("Q / R", "左右に 15 度回す", SelectedFurniture),
                new ShortcutEntry("Z / X", "小さくする・大きくする", SelectedFurniture),
                new ShortcutEntry("Delete", "家具を消す", SelectedFurniture),
                new ShortcutEntry("Ctrl + D", "家具を複製する", SelectedFurniture + "（ドラッグ中は除く）"),
                new ShortcutEntry("Ctrl + Z", "元に戻す", "いつでも（ドラッグ中はドラッグを取り消す）"),
                new ShortcutEntry("Ctrl + Y / Ctrl + Shift + Z", "やり直す", "元に戻した後"),
                new ShortcutEntry("N", "部屋の椅子を1脚追加する", "いつでも"),
                new ShortcutEntry("I", "GLB ファイルの家具を追加する", "いつでも"),
                new ShortcutEntry("Esc", "キャラクターの移動・着席と、ドラッグを取り消す", "いつでも"),
                new ShortcutEntry("1 / 2 / 3 / 4", "待機・歩く・座る・作業する動作を見る", "いつでも"),
                new ShortcutEntry("5 / 6", "選んだ椅子まで歩いて座る・作業する", "座れる家具を選んでいて、椅子の前と通路が空いているとき"),
                new ShortcutEntry("7", "ジェスチャーを順に見る", "キャラクターが立って待機しているとき"),
                new ShortcutEntry("M", "3D モデルを切り替える（人格も切り替わる）", "いつでも"),
            }),
        new ShortcutGroup(
            "マスコット",
            "表示が「マスコット」のときに使えます。マウスの操作は、カーソルがキャラクターの上にあるときだけ効きます。",
            new[]
            {
                new ShortcutEntry("ドラッグ", "キャラクターを動かす", "カーソルがキャラクターの上にあるとき"),
                new ShortcutEntry("クリック", "キャラクターが反応する", "カーソルがキャラクターの上にあるとき"),
                new ShortcutEntry("ホイール", "マスコットを大きく・小さくする", "カーソルがキャラクターの上にあるとき"),
                new ShortcutEntry("Ctrl + ホイール", "枠の中でキャラクターに寄る・引く", "カーソルがキャラクターの上にあるとき"),
            }),
        new ShortcutGroup(
            "壁紙・マスコット",
            "表示が「壁紙」か「マスコット」のときに使えます。ほかのアプリを使っている間も効きます。",
            new[]
            {
                new ShortcutEntry("Ctrl + Alt + M", "壁紙・マスコットを次のモニターへ移す", "モニターが 2 台以上つながっているとき"),
            }),
    };
}
