# Windows 11 自動操作 E2E

WinApp CLI で試験ウィンドウを操作し、低レベル入力フックと WinEvent、ウィンドウの状態、Shortcut Expert の候補・記録・通知要求を照合する。Windows 11 の通常の対話デスクトップで実行する。

## 実行手順

x64 Windows 11、ロック解除済みのローカルコンソール、Node・.NET SDK・Electron と、公式の [WinApp CLI](https://github.com/microsoft/winappCli/releases) が必要。動作確認には v0.8.0 を使用した。デスクトップにアクセスできない実行環境では通常の Windows ユーザー環境で実行する。`--compile-only` はデスクトップなしでビルドとテスト版ヘルパーの自己試験を実行する。

```powershell
node scripts/acceptance/windows-e2e.mjs --check
npm.cmd run build
npm.cmd run package:dir -- --config.directories.output=.tools/validation/windows-e2e/package
```

本人の同意を得て、試験中はマウス・キーボード操作がない状態で実行する。試験ウィンドウが一時的に前面になり、ポインターが移動する。試験対象の前面化を確認できない場合は入力を送らない。

```powershell
node scripts/acceptance/windows-e2e.mjs --run-consented --package-dir .tools/validation/windows-e2e/package --winapp (Get-Command winapp.exe).Source
```

公式 ZIP を展開した場合は、`--winapp` に `winapp.exe` のパスを指定できる。CLI のテレメトリは実行時の環境変数で無効にする。

## 操作と判定

| 試行                                   | Windows の確認                           | テスト版の記録・通知要求    |
| -------------------------------------- | ---------------------------------------- | --------------------------- |
| 最大化ボタンの左クリック               | 最大化と対象の位置変更イベント           | W03 マウス1件、通知要求1件  |
| `Alt+F4`                               | 対象の非表示または破棄と対応イベント     | W11 キー1件、通知要求0件    |
| 試験領域内の右クリック・ダブルクリック | 各クリックを受信し、ウィンドウ状態を維持 | 各試行とも記録・通知要求0件 |

通常版では最大化と閉鎖が成立しても候補・記録・通知要求が0件であることを照合する。終了後に隔離 SQLite を読み直し、期待する操作・入力種別・件数と余分な記録の有無を確認する。CLI は `ui click` または `ui send-keys --via send-input --allow-system-keys` で呼び出し、低レベルフックで所定の入力を観測できた試行を判定する。UI Automation の `invoke` と `post-message` は検出試験の入力に使わない。

`--extended` を末尾に加えると、`Alt+Tab`（W01）、`Win+↓` による復元（W04）、`Win+←/→`（W06）、タイトルバーから左上隅へのドラッグ（W07）、`Win+Shift+→`（W02）、`Win+数字`（W12）も実行する。W02 は2画面の並びに応じて、横並びまたは非整列の既存受入ケースを選ぶ。W12 は WinApp CLI と既存のタスクバー観測ワーカーで、試験用アイコンの番号が一致した場合に実行する。条件を満たさないケースはレポートの `unavailable` に記載する。W07 のキー操作は Win を保持したまま二方向のキーを送る。WinApp CLI のコンボ列はコンボごとに修飾キーを解放するため、拡張試験ではドラッグ経路を使用する。

## 入力とデータの分離

パッケージを作業領域にコピーし、現行ソースでビルドした通常版とテスト専用ヘルパーを順に同梱する。通常の疑似入力除外は通常版に残る。各実行は新規の `COACH_TEST_DATA_DIR` を使い、既存の受入ランタイムで通知要求まで照合する。Job Object が試験用アプリ・ヘルパー・CLI を片付ける。終了後に作業コピーと隔離データを削除し、固定項目の JSON レポートをローカルに残す。

テスト版は専用ビルド、`Default` デスクトップ、隔離データの指定、ドライバーが作る実行ごとのイベントを要求する。イベントは WinApp CLI のコマンド実行時だけ有効で、同じ権限からのマーカーなし疑似入力を試験ウィンドウの前面化と合わせて受け入れる。対象が閉じたり前面から外れたりする操作では、解放イベントまで照合する。ドライバーは期待するキーまたはボタンの列とクリック先を確認し、別の入力を観測した試行を中断する。マーカーなしの入力では送信元を識別できないため、同じ形の注入が同じ時間帯に重なった場合の出所は保証できない。

中断時は新たな押下とテスト版への受け入れを止め、CLI の終了を期限付きで待つ。CLI を終了した後も試験で押した左ボタンが残る場合は、試験と同じデスクトップで解放を試みる。入力状態を確認できなければ `input-release-unconfirmed` を報告する。試験ウィンドウが前面のままなら、開始前の前面ウィンドウとポインター位置への復帰を試みる。

終了コードは `0` が成功、`1` が失敗・中断、`2` が実行条件不足。`target-focus-timeout` なら前面化条件を確認する。`winapp-failed`、`os-evidence-mismatch`、`detection-mismatch` は順に CLI、Windows の状態、製品側の照合結果を確認する。レポートには生キー、座標、タイトル、入力時刻列を含めない。

物理入力の認識精度、インストーラー、通知の実表示は別の受入試験で確認する。 [WinApp CLI の UI 操作](https://github.com/microsoft/winappCli/blob/v0.8.0/docs/ui-automation.md) · [SendInput の仕様](https://learn.microsoft.com/windows/win32/api/winuser/nf-winuser-sendinput)
