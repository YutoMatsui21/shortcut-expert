# Windows 11 自動操作 E2E

WinApp CLI で試験ウィンドウを操作し、低レベル入力フックと WinEvent、ウィンドウの状態、Shortcut Expert の候補・記録・通知要求を照合する。Windows 11 の通常の対話デスクトップで実行する。

[標準開発フロー](development.md#development-workflow)の実機検証では、[テスト設計Skill](../.agents/skills/test-shortcut-coach/SKILL.md#変更範囲に応じたテスト選択)で決めた範囲を対象にする。

## 調査から回帰テストへ

新規操作・未確認経路の成立性調査では[Windows操作調査Skill](../.agents/skills/windows-operation-investigation/SKILL.md)を使い、製品実装前にOS単独で再現・照合できる検証を整える。定型回帰のみの場合は以下の手順を使う。

1. **技術調査・不具合調査**は公式プラグインの `winapp-ui-automation`、`winapp-find-api`、`winapp-ask` を優先する。汎用コマンドと探索手順は公式 Skill を参照する。プラグインの版と `winapp --version` を別々に確認し、コマンドの利用可否は実行するバイナリのヘルプで確かめる。公式プラグイン 0.8.1 の手順のうち、公開 CLI v0.8.0 では UI 探索・Invoke・状態待機を利用できる。`ask` が使えない版で公開仕様を確認する場合は Microsoft Learn を参照する。外部検索には公開 API 名と一般化した条件だけを渡す。 [公式プラグイン](https://learn.microsoft.com/windows/apps/develop/ai-assisted/winui-agent-plugin) · [CLI リリース](https://github.com/microsoft/winappCli/releases)
2. **実機で再現**するときは、同意の範囲・対象 fixture・終了条件を固定する。対象 UI の前後状態と失敗した境界を確認し、結果は版・操作名・合否・固定の失敗理由で残す。画面画像、ウィンドウタイトル、入力内容は保存・外部送信しない。プラグインのデスクトップ調整が利用できる場合も、試験側で対象確認・競合検知・中断時の復旧を行う。
3. **定型E2E・回帰テスト**は下記のランナーに再現条件を移し、試験版と通常版を実行する。通常版の疑似入力除外、試験用データの分離、低レベルフックと WinEvent、製品結果と終了後の SQLite を照合する。プラグインの導入は任意で、ランナーには CLI のパスを渡す。OS の対象確認が成立しない試行は合格から除く。

## 開始前の確認

x64 Windows 11 のロック解除済みローカルコンソールで、通常の権限を使う。Node、.NET SDK、Electron と [WinApp CLI](https://github.com/microsoft/winappCli/releases) が必要。プラグインは調査時に使う。回帰試験には CLI の実行ファイルだけを渡す。CLI のテレメトリは試験プロセスで無効にする。

1. 同意の範囲を確認する。操作、入力状態の読み取り、切り替え画面の一時的な画素照合、ピン留め、実通知などを区別する。同意済みの範囲では個々の操作の再確認は不要。試験中は他の操作をせず、デスクトップを使う試験を直列で実行する。
2. `--compile-only` は入力なしでビルド、ドライバーと試験専用ヘルパーの自己試験を行う。`--check` は対話セッションと前面窓を確認する。デスクトップを取得できないときは同じチェックを本人の通常セッションで比較する。
3. `--check-input-consented` でキーとボタンの中立、既存のシェル画面の有無を確認する。前面化だけでもスタートや検索が閉じるため、試験窓を作る前にも同じ検査を行う。`preexisting-shell-surface` では画面を操作せずに停止する。`input-media-key-not-neutral` はメディアキーだけの押下状態を、`input-not-neutral` はその他の押下を表す。[GetAsyncKeyState](https://learn.microsoft.com/windows/win32/api/winuser/nf-winuser-getasynckeystate) で押下元を特定することはできない。新しい入力が届かなくても試験外のキーは解放せず、操作を中断する。

単独の `--check-input-consented` は窓を表示せず、`report.json` に画面構成から選べる別画面経路（`displays.available`）と選べない経路（`displays.unavailable`）、標準アプリの起動を見送る理由（`blockedTools`）も出力する。既存窓や権限差は確認済みの個別制約として扱う。照会に失敗したとき（`system-query-unavailable`）や既存のShell画面などで中断したときは、取得できた範囲を残し終了コード2を返す。これは試験計画用の情報で、操作の成功や次回の安全を保証しない。実行直前にも条件を確認する。

```powershell
$runner = 'scripts/acceptance/windows-e2e.mjs'
$package = '.tools/validation/windows-e2e/package'
$cli = (Get-Command winapp.exe).Source  # 公式配布物を展開した場合はその絶対パス
node $runner --compile-only
if ($LASTEXITCODE -ne 0) { throw 'compile-failed' }
node $runner --check
if ($LASTEXITCODE -ne 0) { throw 'desktop-check-failed' }
node $runner --check-input-consented
if ($LASTEXITCODE -ne 0) { throw 'input-check-failed' }
npm.cmd run build
if ($LASTEXITCODE -ne 0) { throw 'build-failed' }
npm.cmd run package:dir -- --config.directories.output=$package
if ($LASTEXITCODE -ne 0) { throw 'package-failed' }
$product = @('--run-consented','--package-dir',$package,'--winapp',$cli)
$shell = @('--shell-consented','--winapp',$cli)
```

## 試験の選び方

まず対象の `--case` で原因を切り分け、修正後に影響する経路と回帰試験を実行する。以下はそれぞれ独立したコマンド。結果・終了コード・復旧を確認してから次へ進む。`--repeat=2` は末尾に指定する。試験版と通常版は同じアプリを使い、各ヘルパーとドライバーを一度ずつビルドし、試行ごとに新規データを作る。回帰試験は短いグループごとに試験版2回、通常版2回の順に進める。各版への切り替え時にはコピー先を作り直し、DLLとビルド時のハッシュが一致しない場合は `helper-copy-mismatch` で操作を止める。

```powershell
node $runner @product '--case=maximize,close' --repeat=2
node $runner @product --regression --repeat=2
node $runner @product '--case=taskbar-cold' --repeat=2
node $runner @product '--case=taskbar-empty' --repeat=2
node $runner @product '--case=minimize-repeat' --repeat=2
node $runner @product '--case=chrome-tab,chrome-tab-close,chrome-max,chrome-min,chrome-min-max' --repeat=2
node $runner @shell '--case=guard-focus,guard-recipient,guard-release,guard-key,guard-idle,guard-start,guard-switch' --repeat=2
node $runner @shell '--case=start,search' --repeat=2
node $runner @shell '--case=search-click' --repeat=2
node $runner @shell '--case=settings' --repeat=2
```

検索の `search` は、空の検索欄に試験アプリ名を設定し、検索結果の UI Automation の Invoke からアプリが開くところまで確認する。`search-click` は、検索結果のクリック可能位置と押下時の受取先を照合してから、WinApp CLI でクリックする。

`search-settings-read` は Windows の「設定」の検索項目を検証する読み取りケース。現在のソースからビルドした通常ヘルパーの絶対パスを `COACH_TEST_SHELL_READER` に指定して実行する。WinApp CLI が特定した項目の位置で、製品ヘルパーも「設定」を識別できるかを確かめる。

`search-settings-click`、`search-explorer-click`、`search-task-manager-click` は標準アプリの検索クリックを試す。ランナーが隔離試験用ヘルパーをビルドし、検索結果の座標と前面アプリを確認する。指定した検索ウィンドウと座標への1回の押下を試験用スコープで許可し、検出結果を実際の記録処理に渡して隔離SQLiteの1件と通知要求を照合する。既存のシステムウィンドウや権限差で復元できない場合は未実行として扱う。

経路を変える場合は `search-recent-`（新着順）、`search-top-`（トップ アプリ）、`start-pinned-`（ピン留め済み）、`start-all-`（すべて）のいずれかに `settings-click`、`explorer-click`、`task-manager-click` を続けて指定する。検索の2領域に同じアプリがある場合は指定した領域で座標を解決する。Windowsが対象を表示していない試行は読み取り段階で止まる。`search-recent-*` は既存の診断ケースとして残すが、[対象外の判断](research/windows-search-recent-launch.md)があるため対応済みとは扱わず、現行の必須受入には含めない。

スタートの汎用アプリは、`start-pinned-` または `start-all-` に `taskbar-cold-click` または `taskbar-existing-click` を続けて指定する。マウスを送る前に、対象項目の登録IDと表示位置が連続するUIA取得で一致することを確認する。最初は `os-` をケース名の先頭に付け、製品ヘルパーを起動せず、マウス入力と新規ウィンドウまたは同じ既存ウィンドウの前面化を各2回確認する。製品検証では `os-` を外し、タスクバー番号、W12のSQLite記録1件、`Win + 数字` の通知要求1件を確認する。ピン留め経路では試験アプリだけを一時的にスタートへ固定し、解除を確認する。#235 では検索結果・トップ アプリ・新着順の実機検証を保留できる。

[ケース定義](../scripts/acceptance/windows-e2e-result.mjs)と[既存の受入条件](../src/validation/acceptance/final-input-cases.ts)で期待値を確認する。`--run-consented` の無指定は最大化・閉鎖と試験版の右／ダブルクリック。複数の代表経路は `--regression`、必要な操作だけ試す場合は `--case` を使う。E2E経路は入力回数や WinEvent などの観測条件を定義し、記録する操作と入力種別は既存の受入ケースを参照する。

| 区分           | 経路と成立条件                                                                                                                                                                                                                                                                                                                                                                                                                                                   |
| -------------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `--regression` | 最大化・復元・最小化・閉鎖、通常／背後クリック、Alt保持＋複数Tabと取消・元窓への復帰、左右と四隅のキー／ドラッグ、タスクビュー・スナップレイアウト、Win＋数字・修飾・起動済みアイコンのクリック。加えて現在の画面構成で選べる別画面経路を実行する。                                                                                                                                                                                                              |
| 別画面         | 横並びの2面では左右別、上端が揃わない2面では `move-unaligned` など。移動＋最大化／四隅と、移動後に戻す・途中取消も対象。方向と2画面用キーの両方が不成立の `unknown` は3面以上が必要。元と先のモニター、配置、画面構成が不変かを照合し、試験のために画面設定を変更しない。                                                                                                                                                                                        |
| 個別の製品試験 | `taskbar-cold` は一時ピン、`taskbar-empty` は10番枠の空き、`chrome-*` は隔離可能なChromeが必要。`minimize-repeat` は1秒以内のWin+↓再押下でW04が1件になることを厳密に判定する。                                                                                                                                                                                                                                                                                   |
| 安全性の負例   | `guard-focus` と `guard-recipient` は試験窓同士で前面／受取先を意図的にずらし、所定の理由で拒否され実際の左押下・解放がともに0件であることを確認する。`guard-release` はCLIのドラッグ中、`guard-key` は左Shiftの保持中に中断する。`guard-idle` は待機中の入力後に次の送信が拒否されることを検証する。3件とも専用窓での押下・解放各1件と中立復帰を確認する。`guard-start` はWin単独で開いた画面、`guard-switch` はAlt保持中の切り替え画面の中断・復帰を検証する。 |
| OS 単独        | `start`・`search` は専用アプリの新規起動、`settings`・`explorer`・`task-manager` はWin+I・Win+E・Ctrl+Shift+Escによる表示と閉鎖を判定する。既存の対象窓、タスクマネージャーとの権限差などで安全な復旧を保証できない場合は実行しない。Win+Dは他の窓も隠すため定型試験に含めない。                                                                                                                                                                                 |

## 合格の根拠

- 低レベルフックの入力列と件数、対象HWNDの状態変化、必要なWinEventを確認する。製品の候補、操作別の判定、入力種別、通知要求をケースと照合し、終了後に隔離SQLiteの全件数を比較する。複合操作は各操作が1件で、両項目を含む通知要求が1件。負例と通常版では候補・記録・通知要求がすべて0件であることを求める。
- 両ビルドで、除外判定前の `InjectedKeyObserved` と `InjectedButtonObserved` がドライバーのキーとボタンの押下・解放件数に一致することを確認する。製品のフックに届かなかった試行を除外成功に含めない。試験版の `nativeDiagnostics` では `E2EKeyProcessed` と `E2EMouseProcessed` がそれぞれ上記の件数に一致し、通常版では両方0であることを求める。W12の負例では `W12ModifierRejected`・`W12EmptySlotRejected` で意図した理由の棄却も確認する。件数が欠けた `helper-input-mismatch` は負例でも失敗とする。タスクビューとレイアウトの後続入力は、確認したShellのHWNDと次の1キーに対してだけ、試験版で一度限り許可する。
- Alt+TabはフックのTab回数と `W01TabDown` を照合する。通常の切り替えは解放と完了、Escは別窓を選択した後の `W01EscapeCancelled` と元窓への復帰を確認する。元窓復帰はShiftを使わず、元窓の選択までTabを進める。2〜16回のTab、`W01Released` と `W01FinalSame` 各1件、完了0件を求める。選択先の不一致や途中取消を元窓復帰の合格に含めない。
- `.tools/validation/windows-e2e/run-*/report.json` で `build`・`driverSha256`、`displays`、`test` と `normal` の各試行、`cleanup`・`standby` を確認する。OS単独は `runs[].shell` を使う。終了コード0は実行対象の合格、1は失敗・中断、2は条件不足。`unavailable`、途中で止まった試行、別ビルドの結果を合格数に入れない。
- `inProgress.stage` で準備・ARM・送信・観測・FINISH・後片付けを切り分ける。`os-evidence-mismatch` はフックと窓の状態を確認する。`detection-mismatch` では `nativeDiagnostics` と記録・通知結果を照合する。[W04の連続条件](operations/window-state.md)では、試験版で2回目の最小化を前の復元にまとめた `W04RepeatJoined` が1回、通常版で0回であることも必須とする。1件の記録だけで集約を確認できない場合は `minimize-series-unconfirmed`。再押下と最小化開始が同時刻だと、最小化が再押下の後だと確証できない。ドライバーと製品（`W04StartTiedToPress`）で同時刻を確認し2件を検出した失敗を `minimize-press-tick-tied` とする。最小化開始と前面離脱の時刻差をドライバーと製品（`W04DepartureTickMismatch`）がともに観測し2件を検出した失敗を `minimize-departure-tick-mismatch` とする。許容幅を広げない。
- 長い回帰が中断したら `plannedBatches` の各グループを `test.runs`・`normal.runs` の `batch`（1始まり）と `iteration` で照合する。`os.foreground` は測定直後の前面の種別で、Chromeのタブを操作する場合はChrome自身を `source` とする。`other-hidden` は試験相手以外の不可視窓などを示す。`standby.restoration` が `standby-focus-lost` で `originalActive` が真なら、停止時には元の窓が前面にあった。`awaitingReturn` が真なら試験プロセスから待機窓への引き継ぎが未確認、偽なら待機窓が入力の中立を確認済みの区間である。これらを成功判定に使わない。割り込み時は停止し、入力と元の画面の復旧を確認してから、原因の切り分けや未実施分には `--case` で対象を限定する。中断した実行全体は失敗のまま残す。
- 合格の再現確認には、対象ケースごとに同一ビルドで連続した2回を使う。回帰試験は疑似入力の結果であり、物理入力の精度、配布版での動作、実際の通知表示はそれぞれ別に評価する。

## 操作中の安全とデータ分離

パッケージの作業コピーに、現行ソースからビルドしたテスト専用ヘルパーと通常ヘルパーを順に同梱する。通常版の自己試験と無許可の起動が拒否されることを確認する。`current-development-package-required` が出たら現行ソースから再作成する。アプリは `COACH_TEST_DATA_DIR` を毎回新規作成した試験用ディレクトリに限定する。終了時に試験プロセスを片付け、作業コピーと隔離データを削除する。

テスト版だけが `Default` デスクトップ、隔離先、対象プロセスと実行固有イベントを確認してマーカーなしの疑似入力を受け入れる。イベントは検出対象の送信中だけ有効にする。同じ形の疑似入力が同時に届くと入力元を区別できない。観測窓を限定し、別の入力や目的外の対象を検出したら新たな押下を中断する。

- 試験プロセスの起動中と試行間も入力の変化を監視する。待機窓と実行側の交代時は、受け渡す直前と受け取った時点の最終入力が一致することを確認する。照合値はプロセス間の一時通信だけに使う。中断で復帰を確認できなかった場合は、ピン解除用の右クリックも禁止し、残存を失敗として報告する。専用待機窓から同一の試験実行ファイルのPIDだけに[前面化を許可](https://learn.microsoft.com/windows/win32/api/winuser/nf-winuser-allowsetforegroundwindow)する。拒否時の補助クリックは、最初の復帰試行から入力の変化がなく、前面の試験窓が受け取る空白領域だけに限定する。既存の設定窓などで試験を見送った場合も、確認済みの復帰情報だけを待機窓へ返す。背後のボタンは押下直前にも受取先とボタンを確認する。配置後はFINISH後に WinApp CLI で同じ前面窓の `SnapAssistRoot` を確認し、スナップ補助だけを閉じる。
- WinApp CLIのクリック・ドラッグと `send-keys --via send-input` を優先する。修飾キーを保持する連続操作やドラッグ途中の分岐には固定手順の `SendInput` を使う。途中操作のあるドラッグは送信処理が予定した1回分の座標と左ボタン保持の有無を照合し、順番や位置が違えば中断する。送信終了後の試験外の移動は競合として記録し、動き自体は遮断しない。
- Alt+Tabは試験窓の前面順を確認する。最初のTab後に切り替え画面の準備が遅れた場合は、左Altの保持とShellの所有を確かめて既存の期限内で待つ（`events.waitedForSwitcher`）。可視になった切り替え画面のHWNDを固定し、表示後に試験窓の固有の2色を照合する。追加Tabの前には目的の窓が未選択、解放直前には選択済みであることを同じ切り替え画面の選択枠で確認する。枠の四辺が同じ色とコントラストを満たし、上辺の3点が同じ高さにあることを求める。元窓に戻る負例では、選択枠が出た直後の解放で非表示のShellに前面が残ることがある。450ms後にも同じ画面で選択を再確認してから解放する。照合が不成立・期限切れなら確定を止める。解放後も目的のHWNDと製品結果を照合する。画素は一時的にメモリ内で扱う。
- W12の送信先はCLIと製品の観測ワーカーで照合し、独立したネイティブUI Automationの照会でも確認する。Win＋数字はタスクバー全体とアプリ一覧が一致することを事前確認し、Win・数字の各押下で[一覧を再取得](https://learn.microsoft.com/windows/win32/winauto/uiauto-cachingforclients)する。位置・アプリID・個数の変化や110ms以内に確認できない場合は押下を拒否する。スタートの項目・ピン留め操作を含め、フック内で照会する試験では明示されたフックの制限時間が300ms未満なら開始しない。`taskbar-cold` は試験ごとに専用ショートカットを作成し、試験アプリをピン留めして停止する。停止後も同じアイコンがあること、押下後の専用プロセスと前面窓、ピン解除後のアイコン順・プロセス停止・リンク削除を検証する。実際の前面切り替えだけが成立した場合は `nativeDiagnostics` でキー、一覧、結果照合の順に W12 のカウンターを確認する。`taskbar-native-point-resolved-to-root` は個別アイコンを確証できないため送信を止めたことを示す。
- Chromeは新規の `--user-data-dir` と空白ページを使い、起動したPIDと対象窓を照合する。通常プロファイルに固定するポリシーがある場合や隔離先を証明できない他のアプリでは試行しない。
- 中断時は新しい押下とドラッグ移動を止め、実行中のCLIを終了する。フックが通した試験の押下だけを復旧対象とし、左右を区別する。マウス解放の `dwExtraInfo` はこのPCで上位32ビットが失われたため、送信時に正の31ビット範囲の乱数を割り当て、フックでは全ビットと対象ボタンの一致を要求する。拒否した疑似押下に続く対応した解放も遮断する。別入力と競合したキーやボタン、試験が開いたと確認できないShell画面は操作しない。
- 試験がTabを送信しても切り替え画面が一度も開かないときは、元の試験窓が前面にあり、試験の左Altだけが押され、800ms以上新たな入力も切り替え画面もないことを確認して左Altだけを解放する。
- Win＋数字のうち数字の押下と解放だけを遮断した際は、送信前にメニューが閉じ、フックの全入力列と最終入力が一致し、新規入力もなく、開いたスタートの一覧と専用窓が確認できる場合だけ、4秒以内に元の専用窓へ戻す。一覧照会の待ち時間を復旧期限の残りに限り、期限切れや所有の不一致時は照会を取り消してCLIの終了を確認する。Windowsが前面化を拒否する場合があるため、CLI停止と検出区間の終了後に限り、試行専用の識別子付きEscを1回送る。押下時も同じ前面・一覧の窓・試験窓・期限・入力の中立をフックで再確認する。押下と解放、画面の消失、元の専用窓への前面復帰のすべてを要する。`startRecovery` では一覧照会の期限超過と前面復帰の期限超過を区別し、`startActivation` にEscの通過状況を残す。`guard-start` の合格には `start-restored` と `esc-released` の両方を求める。
- `input-release-unconfirmed`、前面復帰やピン解除の未確認があれば続行せず、対象の状態を確認する。レポートには生キー、座標、タイトル、画像、入力時刻列を含めない。

## スタートと検索

タスクバーの追加ウィンドウでは `shift-key-taskbar-additional-click` と `shift-mouse-taskbar-additional-click` を使う。まず `os-` を先頭に付けてOS単独で元の窓と新しい窓を確認する。製品試験ではキー入力でW18のキー1件と通知なし、Shift＋左クリックでW18のマウス1件と番号付きの通知要求1件を確認する。

スタートの追加ウィンドウは `os-start-all-taskbar-additional-click` で元の窓と別の試験窓の前面化を確認する。製品試験の `start-all-taskbar-additional-click` ではさらにW18のマウス1件と同じ番号のWin＋Shift＋数字の通知要求1件を照合する。

W12の追加経路では `--case=start-all-taskbar-cold-click` と `--case=search-taskbar-existing-click` などを使う。専用の登録IDで一時アプリをタスクバーへピン留めし、押下前の番号を独立に採取する。前面化した試験ウィンドウ、Nativeの起動結果、SQLiteのW12マウス1件、同じ番号の通知要求を照合し、ピン解除・専用プロセスの停止・リンク削除・前面の復帰を確認する。`search-recent` と `search-top` のケースでは、該当する区画に試験項目が表示されなければ押下せずに終了する。各ケースの証拠は実行したWindows環境と区画に限定する。

`start` と `search` では、試験ごとに固有の実行ファイルとスタートメニューのショートカットを作成する。スタートと検索では通常のリンクを使い、ウィンドウとのグループ化に使うアプリIDはタスクバー試験のリンクだけに指定する。登録の確認には読み取り専用のアプリ一覧を使う。台帳に登録済みでも表示中の一覧には出ない場合がある。アプリ一覧の直接起動は行わない。

- スタートは Ctrl+Esc 後に実際に表示されたスタートの一覧で専用項目を探す。検索窓のプロセスが前面に報告されることがあるので、表示位置の所有者と押下座標の UI Automation 要素も確認する。カテゴリ表示で初期一覧に専用項目がない場合は「その他」を確認して開き、同じスタート画面の展開先から探す。既存の表示設定は変更しない。
- 検索は Win+S 後に前面の検索欄のフォーカスと空欄を確認し、CLI で試験名を入力する。検索値、アプリ種別、選択項目の同一性を確認してから UI Automation で検索結果を実行する。結果選択は入力フックの検出試験に数えない。
- 両経路とも、新しい専用プロセスとその固有マーカーを持つ可視ウィンドウを照合する。その後、メニューの閉鎖、専用プロセスの停止、リンクとコピーの削除、一覧からの登録の消失、前面の復帰まで確認する。別入力、対象の不一致、項目を特定できない場合は起動しない。

## Windows 通知の実表示

事前に通知センターが閉じていることを確認し、同じビルドで次の試験を単独で2回実行する。Windows PowerShell 5.1 を使う。実行前にパッケージの隔離モードと試験専用IDへの対応を検査する。開閉にはスクリプトがビルドした共通ドライバーを使用し、Win＋Nの入力系列、対象の前面、待機中の競合を監視する。

```powershell
powershell.exe -NoProfile -File scripts/acceptance/windows-notification-probe.ps1 -PackageDir $package -WinApp $cli
```

`--os-notification-acceptance` の実通知を、試験固有のIDとデータで通常の3秒間隔のまま送る。次の証拠を順に確認する。

1. **発行**では記録確定、要求3件、APIからの復帰3件、送信失敗0件を確認する。Electronのshowイベントは参考情報。
2. **バナー**は通知センターを開く前に最大30秒観測する。各画面右下の実際の表示点からShellのHWNDを取得し、WinApp CLIで可視のカードを読む。同一カードにある試験固有の送信者と製品そのままのタイトル・本文が完全一致し、タイトルと本文の中央がそのHWND上にある場合だけを数える。`banner` はW03とW04の両方が必要。画像やOCR文字列を保存しない。
3. **履歴**では試験IDのW03が2件、W04が1件あることを確認する。**通知センター**は別途Win+Nで開き、CLIで `NotificationCenterGrid` の表示を待つ。試験固有のグループだけを必要に応じて展開し、同じ行にタイトルと本文があり、それぞれ中央の表示点が対象のShell窓に属することを確認する。`centerWinApp` に両操作のタイトルと本文の照合結果があることを確認する。
4. **復旧**では試験で開いた通知センターを閉じ、元の前面窓への復帰を確認し、試験IDの履歴・登録と試験データを削除する。Windowsが生成する通知設定・バックアップも、開始前に存在しなかった当該IDの既知の項目だけを削除し、残存を検査する。`errors` が空で `cleanup` が真のときだけ集計する。

`-BannerOnly` は通知センターへの入力を省く診断で、終了コードは2。診断だけの成功、履歴、showイベントを完全な表示試験の合格に替えない。通知設定、優先モードやレイアウトが変わった場合は先に表示条件とShellの構造を調べ、ユーザー設定は変更しない。

物理入力の認識精度と NSIS 導入版の受入範囲は、製品の受入条件を参照する。 [WinApp CLI の UI 操作](https://github.com/microsoft/winappCli/blob/v0.8.0/docs/ui-automation.md) · [SendInput の仕様](https://learn.microsoft.com/windows/win32/api/winuser/nf-winuser-sendinput) · [Windows 通知履歴 API](https://learn.microsoft.com/uwp/api/windows.ui.notifications.toastnotificationhistory)
