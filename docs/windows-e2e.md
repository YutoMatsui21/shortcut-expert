# Windows 11 自動操作 E2E

WinApp CLI で試験ウィンドウを操作し、低レベル入力フックと WinEvent、ウィンドウの状態、Shortcut Expert の候補・記録・通知要求を照合する。Windows 11 の通常の対話デスクトップで実行する。

## 調査から回帰テストへ

1. **技術調査・不具合調査**は公式プラグインの `winapp-ui-automation`、`winapp-find-api`、`winapp-ask` を優先する。汎用コマンドと探索手順は公式 Skill を参照する。プラグインの版と `winapp --version` を別々に確認し、コマンドの利用可否は実行するバイナリのヘルプで確かめる。公式プラグイン 0.8.1 の手順のうち、公開 CLI v0.8.0 では UI 探索・Invoke・状態待機を利用できる。`ask` が使えない版で公開仕様を確認する場合は Microsoft Learn を参照する。外部検索には公開 API 名と一般化した条件だけを渡す。 [公式プラグイン](https://learn.microsoft.com/windows/apps/develop/ai-assisted/winui-agent-plugin) · [CLI リリース](https://github.com/microsoft/winappCli/releases)
2. **実機で再現**するときは、同意の範囲・対象 fixture・終了条件を固定する。対象 UI の前後状態と失敗した境界を確認し、結果は版・操作名・合否・固定の失敗理由で残す。画面画像、ウィンドウタイトル、入力内容は保存・外部送信しない。プラグインのデスクトップ調整が利用できる場合も、試験側で対象確認・競合検知・中断時の復旧を行う。
3. **定型E2E・回帰テスト**は下記のランナーに再現条件を移し、試験版と通常版を実行する。通常版の疑似入力除外、試験用データの分離、低レベルフックと WinEvent、製品結果と終了後の SQLite を照合する。プラグインの導入は任意で、ランナーには CLI のパスを渡す。OS の対象確認が成立しない試行は合格から除く。

タスクバーの探索には WinApp CLI を使う。W12 のキー試行とクリック試行では、製品側観測と番号を照合する。クリック試行では独立したネイティブ UI Automation で押下時にもアイコンを確認する。複数 Tab の選択確認は Alt の解放前に行う。CLI の UI 待機は UI に現れる条件に使い、試行制御・押下と解放・WinEvent・記録確定・後片付けの判定はランナーが扱う。

WPF UI Automation では、同じタスクバーに対して Button の一覧や座標からのアイコン取得に失敗する環境がある。製品の一覧照会と試験用の座標照会は、いずれもネイティブ UI Automation を使う別プロセスで行う。`taskbar-native-point-resolved-to-root` は、Win32 の照会でタスクバーの HWND が得られても、ネイティブ UI Automation が個別のアイコンを返さなかったことを示す。この場合はクリックを中断する。

Win＋数字でWindows上の切り替えだけが成立した場合は、隔離試験の `nativeDiagnostics` でキーの組み合わせ、入力時の一覧、結果の照合の順に `W12` の固定カウンターを確認する。カウンターにキーの値やアプリアイコンのIDは含めない。

## 実行手順

x64 Windows 11、ロック解除済みのローカルコンソール、Node・.NET SDK・Electron と、公式の [WinApp CLI](https://github.com/microsoft/winappCli/releases) が必要。動作確認には v0.8.0 を使用した。デスクトップにアクセスできない実行環境では通常の Windows ユーザー環境で実行する。`--compile-only` はデスクトップなしでビルドとテスト版ヘルパーの自己試験を実行する。

最初にデスクトップと前面ウィンドウだけを確認する `--check` を実行する。`default-input-desktop-required` や `default-thread-desktop-required` が出る場合は、同じチェックを通常の対話セッションで比較する。入力状態の読み取りに同意を得た後、`--check-input-consented` で中立状態を確認する。`input-media-key-not-neutral` は Windows がメディアキーの押下だけを報告している状態を示す。ほかのキーやボタンも押されていれば `input-not-neutral` になる。試験対象外の押下の解放は自動送信しない。`--run-consented` でもパッケージ準備の前と入力前に中立状態を確認する。

```powershell
node scripts/acceptance/windows-e2e.mjs --check
if ($LASTEXITCODE -ne 0) { throw 'desktop-check-failed' }
# Run the following commands after consent to read input state.
node scripts/acceptance/windows-e2e.mjs --check-input-consented
if ($LASTEXITCODE -ne 0) { throw 'input-check-failed' }
npm.cmd run build
npm.cmd run package:dir -- --config.directories.output=.tools/validation/windows-e2e/package
```

本人の同意を得て、試験中はマウス・キーボード操作がない状態で実行する。試験ウィンドウが一時的に前面になり、ポインターが移動する。試験対象の前面化を確認できない場合は入力を送らない。

別プロセスの試験窓へ前面を引き渡す調査では、現在前面を持つ**試験プロセス**から相手のPIDだけに `AllowSetForegroundWindow` で許可を渡し、受け手の `SetForegroundWindow` 後に `GetForegroundWindow` と所有PIDを照合する。この方法で試験窓の切り替えと復元を2回確認した。未起動アプリのタスクバー試験では、起動済みの試験窓が前面を持っているうちに独立した起点へ引き渡せるかを確認し、その後に起動済みのアプリを停止する。停止・コールドクリック・記録を通した確認は未完了。 [Windows の前面権限](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-allowsetforegroundwindow)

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

`--extended` を末尾に加えると、`Alt+Tab`（W01）、`Win+↓` による復元（W04）、`Win+←/→`（W06）、タイトルバーから左上隅へのドラッグ（W07）、`Win+Shift+→`（W02）、`Win+数字`（W12）も実行する。W02 は2画面の並びに応じて、横並びまたは非整列の既存受入ケースを選ぶ。W12 は WinApp CLI と既存のタスクバー観測ワーカーで、試験用アイコンの番号が一致した場合に実行する。条件を満たさないケースはレポートの `unavailable` に記載する。

`--advanced` は保持キー、背後ウィンドウの操作、タスクバークリック、別画面への複合ドラッグと負例を実行する。特定の操作は `--case=background-click,background-max,background-min,taskbar-click` のように選べる。WinApp CLI v0.8.0 はコンボごとに修飾キーを解放するため、保持キーとドラッグ途中の分岐には、試験ドライバーから固定手順で `SendInput` を使う。背後ウィンドウとタスクバーへのクリックは、前面の試験ウィンドウを CLI の基準に据えたまま、押下位置で対象のルートを確認して送る。タスクバーの押下時は起動済み試験アイコンの ID を UI Automation で確認し、複数回の Alt+Tab では Alt 解放時に選択項目を確認する。複合試行は、操作ごとの記録と全項目を含む1件の通知要求を照合する。`--advanced` と `--case` は選んだケースの実行条件が不足した場合にも失敗を返す。

`--case` には代表経路も指定できる。たとえば非整列2画面のキー移動は `--case=move-unaligned`、代表経路の再確認は `--case=maximize,close` で実行する。試行の独立性を確認するには、同じケースを別のランナー実行で繰り返す。

## 入力とデータの分離

パッケージを作業領域にコピーし、現行ソースでビルドした通常版とテスト専用ヘルパーを順に同梱する。操作前に、同梱アプリが現行ヘルパーの診断項目に対応することを確認する。`current-development-package-required` が出た場合は現行ソースからパッケージを作り直す。通常の疑似入力除外は通常版に残る。各実行は新規の `COACH_TEST_DATA_DIR` を使い、既存の受入ランタイムで通知要求まで照合する。Job Object が試験用アプリ・ヘルパー・CLI を片付ける。終了後に作業コピーと隔離データを削除し、固定項目の JSON レポートをローカルに残す。

テスト版は専用ビルド、`Default` デスクトップ、隔離データの指定、ドライバーが作る実行ごとのイベントを要求する。イベントは操作の送信期間中だけ有効で、同じ権限からのマーカーなし疑似入力を試験ウィンドウの前面化と合わせて受け入れる。試験中に保持した Alt に続く Tab または Esc は、既知の Windows 切り替え画面でも受け入れる。対象が閉じたり前面から外れたりする操作では、解放イベントまで照合する。ドライバーは期待するキーまたはボタンの列とクリック先を確認し、別の入力を観測した試行を中断する。マーカーなしの入力では送信元を識別できないため、同じ形の注入が同じ時間帯に重なった場合の出所は保証できない。

中断時は新たな押下とテスト版への受け入れを止め、CLI の終了を期限付きで待つ。CLI を終了した後も試験で押した左ボタンが残る場合は、試験と同じデスクトップで解放を試みる。入力状態を確認できなければ `input-release-unconfirmed` を報告する。試験ウィンドウが前面のままなら、開始前の前面ウィンドウとポインター位置への復帰を試みる。

終了コードは `0` が成功、`1` が失敗・中断、`2` が実行条件不足。`target-focus-timeout` なら前面化条件を確認する。`winapp-failed`、`os-evidence-mismatch`、`detection-mismatch` は順に CLI、Windows の状態、製品側の照合結果を確認する。レポートには生キー、座標、タイトル、入力時刻列を含めない。

背後ウィンドウの本文は、試験対象に届くクライアント領域内の点を選ぶ。最大化・最小化ボタンは、ボタンの矩形を取得できる場合はその範囲内で点を選び、押下時にも対象ウィンドウとボタンを照合する。複数回の Alt+Tab では、Alt の解放を送る前に選択項目を専用の UI Automation 照会で確認する。解放時は同じ切り替え画面が前面にあり、入力競合がなく、照会結果が110ミリ秒以内であることを確認する。選択項目を確認できない場合は切り替えをキャンセルする。

## Windows 通知の実表示

同じビルドを使い、対話デスクトップで以下を単独で実行する。試験ごとの通知 ID と保存先を作成して `--os-notification-acceptance` を起動する。固定の W03／W04 通知タイトルに実行ごとの識別子を付け、要求、Electron の結果、Windows 通知履歴、通知センターの UI Automation、バナーの UI Automation を個別に報告する。通知センターでは Shell の対象ウィンドウを確認したうえで、公式 CLI に `NotificationCenterGrid` の待機と探索を任せる。画面掲載はその範囲にある可視要素のタイトルと本文で判定する。試験後は試験 ID の履歴だけをクリアし、試験 ID の登録を削除する。

通知センターの開閉コマンドは、Windows PowerShell 5.1 で CLI の終了コードを取得できる起動方法を使う。終了コードが成功しても、センターの識別と可視要素の照合が必要となる。Windowsが通知を折りたたんでいる場合は、この実行の表示名と一致するグループのUI Automation要素を直接展開し、WinApp CLIで可視要素を読み直す。

```powershell
powershell.exe -NoProfile -File scripts/acceptance/windows-notification-probe.ps1 -PackageDir .tools/validation/windows-e2e/package -WinApp (Get-Command winapp.exe).Source
```

画面上の追加観測に同意を得た場合は、通知センターを閉じた状態で `-ObserveBannerVisually` を指定できる。別プロセスで各画面の右下をキャプチャし、メモリ内の画素をWindows OCRへ直接渡す。通知センターを開く前に観測を止める。`visualMarkerObserved` は試験識別子、`visualTitleOperations` はその識別子とタイトル、`visualBannerOperations` は同じ画面内の隣接する本文も一致した操作を示す。本文照合には日本語の Windows OCR が必要で、利用可否は `visualJapaneseOcr` に出る。画像と OCR 文字列はメモリ内で処理し、レポートには照会回数・合否・固定のエラーだけを残す。

画面だけを調べる場合は `-VisualDiagnosticOnly` を使う。通常の3秒間隔で通知を送り、通知センターを開く入力を送らず、終了コード2を返す。通常間隔の画面取得は開始から最大30秒とし、親と観測ワーカーは同じ単調時計の締切を使う。タイトル候補、本文の一致、通知履歴はそれぞれ別の証拠として扱う。

表示間隔を比べる場合は、追加で `-PacedVisualDiagnostic` を指定する。隔離試験の2件目以降を9秒間隔にし、判定結果と区別するため終了コードは2になる。間隔の比較には `pacedCadenceConfirmed` が真の試行を使う。画面観測が期限までに完了しなかった場合は `visual-observation-incomplete` が出る。通知の受入試験では、通常の3秒間隔と UI Automation による W03・W04 のタイトル・本文照合を使う。

WinApp CLI v0.8.0 でスタート・検索ボタンを調べる際は、要素を発見できた場合も操作パターンの対応を確認する。今回の Windows 11 では両ボタンの明示的な `--action invoke` は `InvokePattern` 非対応で失敗した。検索面を開く操作は `--action toggle` と SearchHost の前面化を照合できた。

物理入力の認識精度と NSIS 導入版の受入範囲は、製品の受入条件を参照する。 [WinApp CLI の UI 操作](https://github.com/microsoft/winappCli/blob/v0.8.0/docs/ui-automation.md) · [SendInput の仕様](https://learn.microsoft.com/windows/win32/api/winuser/nf-winuser-sendinput) · [Windows 通知履歴 API](https://learn.microsoft.com/uwp/api/windows.ui.notifications.toastnotificationhistory)
