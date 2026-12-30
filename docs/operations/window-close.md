# W11：ウィンドウを閉じる

**責務**：閉じるボタンまたはAlt+F4という入力と、**その同じ通常ウィンドウの非表示または破棄**を照合する。確認取消や別ウィンドウの状態変化は対象外。[製品要件](../ui-requirements.md)、[研究](../research/eight-operation-validation.md)、[局所実測と原因](https://github.com/YutoMatsui21/shortcut-expert/issues/39)。

## 1. 対象と操作の成立

| 入力   | 採用する条件                                                                                                                   |
| ------ | ------------------------------------------------------------------------------------------------------------------------------ |
| マウス | 同じウィンドウで左押下と解放を確認し、双方で有効な閉じる矩形、明示的な`HTCLOSE`、または下記のUI Automationの閉じるボタンと一致 |
| キー   | 中立状態からの`Alt+F4`。追加修飾・注入・repeat・競合を除外                                                                     |

- `WindowCloseObserver`が既存hookとWinEventから対象・矩形・process/thread・消滅の事実を取得し、独立した`WindowCloseDetector`が`WindowClosePolicy`で同一対象を一時照合。DetectorはSwitch/Tracker/Taskbarの内部状態を参照しない。desktop／Shell、owned／tool／child、最小化・非表示・cloaked、自己process・昇格／不明なウィンドウは除外する。アプリ名のallowlistへ依存しない。
- 有効な`TITLEBARINFOEX`閉じる矩形を優先し、矩形が空／不整合、またはウィンドウ矩形は読めて`TITLEBARINFOEX`のみ照会に失敗した場合は、rootの`WM_NCHITTEST`（10ms上限）で明示的な`HTCLOSE`を照合する。同じroot・process・threadを再確認し、有効な矩形の無効状態や範囲外を迂回しない。
- ボタン矩形が空で、rootが`HTCLIENT`を返す場合は、同じトップレベルウィンドウに属するUI Automationの閉じるボタンを照合する。表示中かつ有効で、`InvokePattern`を公開し、ID・名前が閉じる操作を示し、最小化と最大化／復元に相当する隣接ボタンが必要。タブ・本文の祖先を持つ要素、client領域内の位置だけ、`Invoke`イベントだけでは確定しない。[調査結果](../research/custom-title-bar-close-evidence.md)
- UI Automationで確認した押下では、その押下に使った照会結果を解放まで保持する。解放時の`TITLEBARINFOEX`照会に失敗し、rootが`HTCLIENT`を返すかヒット照会にも失敗した場合は、保持した証拠を有効期限内で再照合する。別のヒット結果が返った場合はその結果を使う。ウィンドウ配置の通知後も物理矩形・DPI・画面構成を照合し、変化があれば証拠を失効させる。
- ポインターで実際に指しているウィンドウの上端付近を150ms以上の間隔で別プロセスに照会し、フックから応答を待たない。押下・解放の両方で、450ms以内に照会した同じ物理座標・対象・ウィンドウ矩形・DPI・画面構成を照合する。対象へのクリックで同じウィンドウが前面になった場合も、同じ位置と対象の証拠を解放時に照合する。ポインター移動、別対象への前面変更、対象の寿命・配置の変化、競合入力、停止で照会結果を失効させる。照会位置やUI Automationの名前・IDを保存せず、既存の候補形式を使う。

## 2. 非表示・破棄の確認

- 入力前のHWND／process／thread・monitorとnative tickを**一時的に**照合する。入力後に同じウィンドウの`EVENT_OBJECT_HIDE`と`IsWindowVisible`による非表示、または`EVENT_OBJECT_DESTROY`とHWNDの消滅を確認して成立とする。WinEventは`OBJID_WINDOW`／`CHILDID_SELF`に限定し、HIDEの発生時刻はマウス解放またはAlt+F4成立以降とする。
- DESTROY callback時点ではHWNDがまだ有効なケースがあるため、**有界に保留し50msごとに消滅確認**を行う。process／threadが変わった再利用や期限切れは取消。
- 閉鎖結果の期限は全経路で**15秒**。起点は、マウスでは閉じるボタン上での解放、キーではAlt+F4が成立した時点。マウスの押下から解放までは別に1000ms以内とする。非表示・破棄の発生時刻はWindowsのイベント時刻で判定する。期限内に発生したイベントの配送と対象の照合には最大1000msの猶予を設ける。
- 全経路で対象ウィンドウごとに閉鎖を待つ。別ウィンドウへの入力を確認できれば待機を続け、同じ対象への再操作、入力先が確定しない操作、再表示、確認ダイアログで取り消す。成立したAlt+F4のキー解放とオートリピートは同じ入力として扱う。マウスの対象照合にはポインター位置とキャプチャを、キーの対象照合にはフォーカスを利用する。[GetGUIThreadInfo](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getguithreadinfo) · [GUITHREADINFO](https://learn.microsoft.com/en-us/windows/win32/api/winuser/ns-winuser-guithreadinfo)
- 確認ダイアログが前面にならなくても、入力先の親と所有者をたどって特定した閉鎖待ちのウィンドウが無効化されていれば、その待機を取り消す。[GetAncestor](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getancestor)
- 対象の再利用、世代変更、画面構成変更、停止では該当する保留を取り消す。
- 最初に確認できた非表示または破棄で一度だけ記録する。非表示で記録済みの対象が後から破棄されても追加計上しない。閉鎖後のforeground変更だけをW01へ計上しない。

## 3. 通信と記録

背後の閉じるボタンのクリックでは、W01の直接クリックの開始条件とドラッグ判定を使う。同一対象への物理解放は押下から1000ms以内、前面化の発生はWindowsのイベント時刻で押下から500ms以内を条件とし、前面化通知の配送は押下から1500ms以内まで受け付ける。非表示または破棄を確認した場合は、その最初の事象より後に発生した前面化を除外する。通知時点でPIDを取得できない場合は、同じHWNDとスレッドの破棄を照合する。非表示の後の破棄はW01の対象照合に使い、W11の件数は1件のままとする。W01とW11の証拠を独立に採用し、両方あれば同じ取引で送る。閉鎖後に別のウィンドウが前面に出たことは切替の証拠に使わない。

同じクリックでW11が待機中の場合、確認済みのW01はW11の確定・取消・期限切れまで保持する。閉じるボタン以外のW01には[切替の判定期限](window-switch.md)を適用する。

共通`GestureManager`に入力由来・解放／Alt+F4成立時刻・世代内の寿命を保持し、`ResultComposer`からv2の`independent-results`内の`close` Proofを一度だけ送る。同一対象照合・`destroyed`・有界な`inputAgeMs`・入力前monitorを渡す。閉鎖に伴うforegroundは共通Gestureの入力由来で識別し、W01へ流用しない。旧`window-close/window-close-v1`の読み取り・fixture互換は維持する。HWND／PID／thread／tick、生入力・ウィンドウ名は渡さず、既存の日別集計を使う。Mainの厳格parse→Core採用→SQLite保存後通知と3学習状態を共用する。旧window型の読み取り互換は残すが、新helperの閉鎖経路はv2専用。

結果は`hidden: true`または`destroyed: true`のどちらか一方を送る。UI Automationの経路は`accessibility-close-button`で識別する。受信側は全経路で、入力成立から結果イベントまでの`inputAgeMs`を15000ms以下に制限する。別々のウィンドウを閉じた場合、入力順と結果の確定順が異なっていてもそれぞれ1件ずつ保存する。

## 4. テスト・実測の限界

- `tests/native/policy/IndependentCloseTests.cs` は、マウスとAlt+F4の並行待ち、逆順での確定、キー解放・リピート、対象ごとの取消、Stop/Reset、旧lease、W01との複合記録をfixtureで確認する。
- `tests/native/policy/WindowCloseTests.cs`：入力・破棄・取消・hide・別対象・遅延／HWND再利用・repeat・世代停止。`tests/operations/window-close-detection.test.ts`／`tests/native/native-operation-policy.test.ts`でv2検証・Core／SQLiteへ接続。
- `tests/integration/candidate-to-page-model-data-flow.test.ts`とFixture E2E：3学習状態、ページモデル、通知adapter、停止・保存失敗／ACK喪失の非重複と復旧。
- **実機検証入口**：本人の明示同意後、`validation/window-close/`の手動パネルでARMからFINISHまで（自動キー送出なし）。8ケースの結果・途中の見逃し原因・同じbuildかどうかの区別は[検証記録](https://github.com/YutoMatsui21/shortcut-expert/issues/39)に保存。
- **未受入**：自作WinFormsウィンドウでの局所8ケース成功は、代表外部アプリ、独自枠／多段確認、実OS Toast、同一最終buildのR02／J04を保証しない。[最終受入 #47](https://github.com/YutoMatsui21/shortcut-expert/issues/47)。

Chromeの矩形不整合による復元棄却と、全矩形空によるmouse閉鎖候補未生成を[Issue #47のsession14](../../validation/issue-47/chrome-diagnosis-20261030.md)で観測。HTCLOSEは[WM_NCHITTESTの閉じるボタン判定](https://learn.microsoft.com/en-us/windows/win32/inputdev/wm-nchittest)に基づき、対象照合と破棄確認を併用する。修正の自然入力は別途確認し、fixtureを実機精度の証拠にしない。
