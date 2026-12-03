# Windows 11 自動操作 E2E

標準の試験ウィンドウを Windows 11 のコンソールで操作し、WinEvent とウィンドウ状態、Shortcut Expert の候補・SQLite の保存件数・通知要求を照合する。既存の最終受入ハーネスを使い、通知要求の先は試験用の表示境界へ接続する。

## 実行

x64 の Windows 11、ロック解除済みのローカルコンソール、リポジトリ指定の Node・.NET SDK・Electron が必要。最初に `--check` を実行する。制限付きプロセスで入力デスクトップや前面ウィンドウを取得できない場合は、同じコマンドを通常の Windows ユーザー環境で実行する。`--compile-only` はデスクトップへアクセスできない環境でも使用できる。

```powershell
node scripts/acceptance/windows-e2e.mjs --check
npm.cmd run build
npm.cmd run package:dir -- --config.directories.output=.tools/validation/windows-e2e/package
```

画面切り替えと疑似入力について本人の明示的な同意を得た後、実行する。元の画面は一時的に見えなくなる。対象は自動生成する標準ウィンドウで、画面を操作する必要はない。試験中に入力を検知したときや、起動元の標準デスクトップから切り替えられないときは中断する。

```powershell
node scripts/acceptance/windows-e2e.mjs --run-consented --package-dir .tools/validation/windows-e2e/package
```

実行ごとに別の Win32 デスクトップを作る。入力を送る直前に入力デスクトップ、前面ウィンドウ、ポインターのヒット先を照合する。ポインター配置とクリックを識別し、配置後に試験外のマウス移動があれば中断する。各入力は押下と解放を一つのバッチで送り、部分送信時は挿入済みの押下に対応する解放だけを再送する。タイムアウトは各ビルド42秒。Ctrl+C ではドライバーの入力パイプを閉じて中断する。復帰処理は送信と直列に行い、処理中の送信が残った場合はドライバー終了を確認してから復帰する。Job Object でアプリと子プロセスを片付ける。

指定パッケージは作業領域へコピーする。同梱ヘルパーでテスト専用コマンドが拒否されることを確認する。操作の対照試験では、現在の作業ツリーから通常用とテスト用の両ヘルパーをビルドし、コピー内で差し替える。テスト版は起動時に専用デスクトップを照合し、その回のランダムな目印が付いた同じ権限の注入入力だけを受け入れる。両方の実行で書き込み先は新規の隔離ディレクトリ。実行終了後は作業コピーと隔離データを削除し、固定項目の JSON レポートをローカルに残す。

## 検証結果と調査

| 操作                                         | Windows の確認                                 | テスト版の記録と通知要求      |
| -------------------------------------------- | ---------------------------------------------- | ----------------------------- |
| 最大化ボタンの左クリック                     | 最大化と同じウィンドウの位置変更イベント       | W03 マウス1件、通知要求1件    |
| Alt+F4                                       | 同じウィンドウの非表示または消滅と対応イベント | W11 キー1件、通知要求0件      |
| 前面ウィンドウ内の右クリックとダブルクリック | それぞれのクリックを受信し、状態を維持         | 各試行で記録・通知要求とも0件 |

通常版では最大化と閉鎖が Windows 上で成立しても、候補・記録・通知要求がすべて0件であることを確認する。テスト版では上の期待値と照合し、終了後に SQLite を読み直して W03・W11 の合計と余分な記録の有無を確認する。フックで確認したマウス・キーの件数、対象ウィンドウの WinEvent 件数、UI Automation のウィンドウ型照合、製品側の候補と分類の集計を使って失敗箇所を絞れる。タイトル、座標、入力時刻列、生キーはレポートに含めない。

- 終了コード `0` は成功、`1` は失敗・中断、`2` は実行条件不足。標準出力の JSON にレポートのパスが出る。
- `input-desktop-inaccessible` や `unlocked-console-desktop-required` なら、実行環境・画面ロック・リモート接続を確認する。 `target-focus-timeout` や `input-rejected` なら、同意済みの画面・対象・権限を確認する。
- `os-evidence-mismatch` はドライバー側のイベント集計とウィンドウ状態を確認する。`detection-mismatch` や `unexpected-detection` は製品の候補・分類・記録差分・通知要求を照合する。 `restore-unconfirmed` や `input-release-unconfirmed` の場合は、元の画面と入力の状態を確認するまで次の試行を行わない。

この試験で確認する入力は SendInput による疑似入力。物理入力での認識率、Explorer が必要なタスクバーや Win キーの操作、インストーラー、通知の実表示は、それぞれ別の受入試験で扱う。SendInput は権限の境界を越えられない。仕様は [SendInput](https://learn.microsoft.com/windows/win32/api/winuser/nf-winuser-sendinput) と [SwitchDesktop](https://learn.microsoft.com/windows/win32/api/winuser/nf-winuser-switchdesktop) を参照。
