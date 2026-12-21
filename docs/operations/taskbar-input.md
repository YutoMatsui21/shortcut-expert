# W12：タスクバーのアプリを開く

**責務**：主タスクバーの番号で同等の操作ができる入力をW12として記録する。[製品要件](../ui-requirements.md#w01-w12)、[技術調査](../research/taskbar-input-validation.md)。

## 1. 検出経路と対応範囲

| 入力   | 採用する条件                                                                                                                            |
| ------ | --------------------------------------------------------------------------------------------------------------------------------------- |
| マウス | 同じ**主タスクバーのアプリアイコン**で非注入の左down／up。クリック前後の同一項目・番号を照合                                            |
| マウス | スタート／検索の同じアプリ本体で非注入の左down／up。押下前の番号・アプリ・起動または切り替え結果を照合                                  |
| キー   | 存在する番号への`Win+1〜9／Win+0`の初回down。フックの押下列とWindowsのWin押下状態を照合し、注入、追加修飾、repeat、存在しない番号を除外 |

- `TaskbarInputObserver`がhookを共用してOS事実を`TaskbarDetector`へ渡し、別processの`TaskbarQuery`でネイティブUI Automationのapp Buttonを照会。子孫のButtonと必要なプロパティをまとめて取得し、分類・可視矩形・Appid・番号の一意性を検査する。**UIA照会をhook内で直接実行しない**。アプリ名・ウィンドウタイトルは取得・保存しない。
- 対象標準アプリのマウスクリックは、同じスロット照合と前面ウィンドウの結果を共有し、[専用の起動操作](standard-app-launch.md#マウス経路の判定条件)かW12のどちらかへ記録する。
- エクスプローラーの標準起動先は別のworkerで照合する。ピン留めの照会が遅い場合も、タスクバーの項目・番号照合は継続する。
- 250ms間隔・同時最大1照会。queryの2秒timeoutとworkerの2.5秒watchdogを設け、失敗時にworkerを破棄・再生成する。stop時はworker・仮候補を破棄する。Detectorは照会のライフサイクルlease・対象root/process・入力ごとのGestureを照合し、同じgenerationのReset後も旧完了を採用しない。
- キーの低レベルフックはWindowsの非同期キー状態更新より前に呼ばれる。Win押下をフックで観測してから50msは、注入による取消がなくWinを保持中の場合だけ中立サンプルによる消去を見送る。解放後や注入による取消後は次の中立サンプルを使える。[LowLevelKeyboardProc](https://learn.microsoft.com/en-us/windows/win32/winmsg/lowlevelkeyboardproc)
- 入力前に始まった照会から750ms以内のsnapshotを使い、入力後の新照会で番号・項目・配置が一致したら2.5秒以内に確定する。仮候補最大16件。古い照会・並び変化・照会失敗・期限切れは採用しない。
- 照会開始時・完了時・各候補の確定前に、Windowsのモニター構成IDまたはWin32の最新構成を照合する。画面変更通知の受信時に照会を無効化するため、処理スレッドへ通知が届く前に構成が元に戻っても、受信済みの変更を反映する。構成情報は通信・保存しない。
- **現行の検証済み範囲は主タスクバー1〜10番**。別タスクバー、overflow、RTL、不明なButton、並び替え中はunknown。未検証の番号・キーを推測しない。これを製品要件の対応範囲縮小とは扱わない。
- タスクバーアイコンの操作は、成立したW12または専用起動操作へ1件記録する。切替で前面が変わってもW01へ追加計上しない。[W01](window-switch.md)。

### スタートと検索

- スタートは表示中のピン留め・一覧の登録IDを照合する。検索は `SearchTextBox.ControllerFor` 配下で結果行の種別と登録を照合し、新着順とトップ アプリは起動ボタンと表示テキストも確認する。汎用項目の照会には別のワーカーを使用し、標準3アプリの取得と検出を先に行う。
- スタートの汎用照会では、直近の主タスクバーの1〜10番にある登録IDへ照会対象を絞る。一覧で「新規」が付くUIA表示名も登録名と照合し、登録IDのない行は採用しない。
- 押下前750ms以内の主タスクバースナップショットで同じ登録IDが一意に1〜10番にあり、解放後に始まった取得でも配置・所有者が一致することを確認する。表示構成・配置の世代が変われば確定しない。
- ウィンドウ所有者と前面化を確認する。追加経路で新規ウィンドウを記録するのは、対応する既存のウィンドウがなく、番号の起動先とクリック対象を同等と確認できる場合に限る。既存への切り替えでは、押下前の対象ウィンドウが一意であることを確認する。標準アプリのタスクバークリックと同じウィンドウ結果照合を使い、スタート／検索からの標準アプリの起動は専用操作へ送る。
- 押下前は表示済みのウィンドウから照合し、別の実行ファイルとのグループ共有も確認する。非表示のウィンドウの所属を確証できない場合は、コールド起動を記録しない。
- コールド起動では押下前に取得済みの新しいピン情報と、解放後に取得したピン情報を照合する。先行するタスクバー入力でアプリが開く可能性が残る間は、新経路で結果を確定しない。Win32ウィンドウでは実行ファイルに加えてアプリのグループを照合する。Windowsが内部で割り当てるAppUserModelIDは公開APIから取得できず、グループを確証できない場合の検出は未確認。 [MicrosoftのAppUserModelIDの説明](https://learn.microsoft.com/windows/win32/shell/appids#application-defined-and-system-defined-appusermodelids)

## 2. 通信と記録

タスクバー入力の結果は`ResultComposer`を経由する。スタート／検索の結果もv2の`independent-results`内の`taskbar`証拠として送信し、経路・成立した起動結果を固定値で添える。Mainは番号・鮮度・照合・経路に合った結果を検証し、CoreがW12と案内するキーを決定する。旧`taskbar-input/taskbar-input-v1`の受信互換と共通SQLite／学習状態の経路を使用する。アプリID・表示名・検索語・ウィンドウ識別子・実行ファイル情報は照合中のメモリ内で扱う。

**初回は番号が確証できたときのWin+数字1候補のみ**。11番目以降の検出、起動状態別のAlt+Tab候補、1操作への複数キーは将来の[#96](https://github.com/YutoMatsui21/shortcut-expert/issues/96)。

## 3. 検証と未確認条件

- **自動**：`tests/native/policy/TaskbarTests.cs`、`tests/native/policy/IndependentTaskbarTests.cs`、`tests/native/taskbar-uia-worker.test.ts`、`tests/operations/taskbar-app-activation.test.ts`、`tests/integration/candidate-to-page-model-data-flow.test.ts`。番号照合・期限・再生成・停止・C#→Main／Core、3状態・SQLite・通知adapterを確認する。
- **自然入力入口**：本人の明示同意後だけ、`node scripts/acceptance/w12-natural-acceptance.mjs --package-dir <build> --observe-consented`。隔離SQLiteを使用し、ARM→操作→FINISHでのみ観測（1試行45秒・session20分）。通常userData、生入力列・アプリ識別子は保存しない。
- **局所の実測結果**：2026-10-25の主タスクバー／代表環境17ケースは期待したW12件数・通知要求・W01非重複と一致。[結果原本](../../validation/evidence/w12-natural-20261025-results.json)、[build manifest](../../validation/evidence/w12-natural-20261025-build.json)。Explorer／Chromeと自作ウィンドウを含む限定試験であり、一般アプリ全体・pin変動・overflow・secondaryの番号対応・最終公開buildのR02／J04・実OS通知の網羅を示さない。
