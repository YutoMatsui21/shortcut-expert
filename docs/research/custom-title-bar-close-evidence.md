# 独自タイトルバーの閉じるボタンを識別できる条件

外部プロセスから、任意の独自タイトルバーの範囲や閉じるボタンを取得できる共通の公開 API は確認できなかった。アプリはウィンドウ全体をクライアント領域にし、その中に独自の × や更新ボタンを置ける。両方のクリックが `HTCLIENT` を返し、同じウィンドウを破棄する場合、公開されたコントロールの意味がなければ外部から入力を区別できない。[WM_NCCALCSIZE](https://learn.microsoft.com/en-us/windows/win32/winmsg/wm-nccalcsize) · [WM_NCHITTEST](https://learn.microsoft.com/en-us/windows/win32/inputdev/wm-nchittest) · [DestroyWindow](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-destroywindow)

## 外部から読める Win32 の情報

| 取得方法                                    | 得られる情報と W11 への適用                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                 |
| ------------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `WM_GETTITLEBARINFOEX`                      | `TITLEBARINFOEX` の要素 5 が閉じるボタンの矩形・状態。`GetTitleBarInfo` の `TITLEBARINFO` にはウィンドウメニューを除くタイトルバーの矩形と各ボタンの状態がある。矩形と有効状態をクリック時点で照合できる場合は強い証拠になる。[TITLEBARINFOEX](https://learn.microsoft.com/windows/win32/api/winuser/ns-winuser-titlebarinfoex) · [TITLEBARINFO](https://learn.microsoft.com/windows/win32/api/winuser/ns-winuser-titlebarinfo)                                                                                                             |
| `WM_NCHITTEST`                              | `HTCLOSE` は閉じるボタンを表す。`HTCAPTION` はタイトルバーのヒットを表し、個々のボタンを識別しない。独自枠でも、アプリが標準ボタンを DWM に任せるか、明示的に `HTCLOSE` を返せば利用できる。[WM_NCHITTEST](https://learn.microsoft.com/en-us/windows/win32/inputdev/wm-nchittest) · [DWM の独自フレーム](https://learn.microsoft.com/en-us/windows/win32/dwm/customframe)                                                                                                                                                                   |
| `DWMWA_CAPTION_BUTTON_BOUNDS`               | DWM のキャプションボタン領域全体の矩形。閉じるボタン単体の境界を返す契約はない。最小化・非表示では値が未定義で、独自描画のボタンの公開も保証されない。[DWM 属性](https://learn.microsoft.com/en-us/windows/win32/api/dwmapi/ne-dwmapi-dwmwindowattribute)                                                                                                                                                                                                                                                                                   |
| `WM_CLOSE`、`SC_CLOSE`、`WindowClosedEvent` | 閉じる要求や結果を観測する材料。`WM_CLOSE` のパラメーターは入力由来を持たず、`SC_CLOSE` はシステムメニューやアプリからも使える。`WindowClosedEvent` は閉じた結果を知らせる。これらを単独でマウスの閉じるボタンに帰属させることはできない。[WM_CLOSE](https://learn.microsoft.com/en-us/windows/win32/winmsg/wm-close) · [WM_SYSCOMMAND](https://learn.microsoft.com/en-us/windows/win32/menurc/wm-syscommand) · [WindowClosedEvent](https://learn.microsoft.com/en-us/dotnet/api/system.windows.automation.windowpattern.windowclosedevent) |

## Chromium・Electron・Web の独自枠

- Chromium のブラウザー枠は、独自描画の close ボタンのヒットに `HTCLOSE` を返す実装を持つ。Electron の Windows 版 `titleBarOverlay` も、キャプションボタンのヒットを `WinCaptionButtonContainer` に委ね、閉じるボタンで `HTCLOSE` を返す。独自の外観でも、こうした構成は既存の Win32 経路を使える。[Chromium のキャプションボタン](https://chromium.googlesource.com/chromium/src/+/c733557d90c07b76a3a091f5d3936fbb110551d0/chrome/browser/ui/views/frame/browser_caption_button_container_win.cc) · [Electron の Windows 枠](https://github.com/electron/electron/blob/main/shell/browser/ui/views/win_frame_view.cc) · [Electron のキャプションボタン](https://github.com/electron/electron/blob/main/shell/browser/ui/views/win_caption_button_container.cc)
- Electron の `app-region: drag` はアプリが指定する移動用領域で、操作できるボタンは `no-drag` にできる。移動用の縁を見つけても、その付近のクリック先を閉じるボタンと識別できない。Web の `getTitlebarAreaRect()` は対象アプリのレンダラーに公開される Web API で、ウィンドウコントロールが覆う部分を除いたコンテンツ用の領域を返す。[Electron のウィンドウ操作](https://www.electronjs.org/docs/latest/tutorial/custom-window-interactions) · [Window Controls Overlay 仕様](https://wicg.github.io/window-controls-overlay/#dom-windowcontrolsoverlay-gettitlebararearect)
- アプリが独自ボタンと閉じる処理を結び付ける構成では、その意味を外部に公開するかどうかをアプリが決める。Shortcut Expert 自体も `frame: false` で、描画した `閉じる` ボタンにウィンドウを非表示にする動作を割り当てている。このようなケースでは、ボタンの意味と実際の破棄の両方を確認する必要がある。[Electron の BrowserWindow](https://www.electronjs.org/docs/latest/api/base-window) · [ウィンドウ構成](../../src/main/coach-window.ts) · [描画側の閉じるボタン](../../src/renderer/src/CoachApp.tsx)

## Windows App SDK・WinUI・WPF

- WinUI の `ExtendsContentIntoTitleBar` と `SetTitleBar` は、タイトルバーにアプリのコンテンツを置きつつ、最小化・最大化・閉じるボタンをシステムに任せる構成を提供する。`Passthrough` で検索欄などに入力を渡せる。外観が独自のウィンドウでも、クリック位置がシステムの閉じるボタンに当たったと確認できれば、Win32 の証拠を使える。WinUI が設定する `Caption` はドラッグ用の領域で、Microsoft の例ではタブ領域にも設定している。[タイトルバーのカスタマイズ](https://learn.microsoft.com/en-us/windows/apps/develop/title-bar#system-caption-buttons) · [InputNonClientPointerSource のタブ例](https://learn.microsoft.com/en-us/windows/windows-app-sdk/api/winrt/microsoft.ui.input.inputnonclientpointersource?view=windows-app-sdk-1.8)
- `InputNonClientPointerSource.GetForWindowId(id).GetRegionRects(NonClientRegionKind.Close)` は、非クライアント領域の種類を指定して矩形を得る API である。`Close`、`Caption`、`Passthrough` は別の種類である。`GetForWindowId` と `AppWindow.GetFromWindowId` の公開仕様には、別プロセスのウィンドウに対する取得保証や所有スレッドの制約の記述がなく、公式例は自分の `AppWindow.Id` を渡す。`HWND` を `WindowId` に変換できることだけでは、外部から領域を読めることは確認できない。別プロセスへの可否と、システムが既定で配置した `Close` の矩形を取得できるかは未検証。[GetForWindowId](https://learn.microsoft.com/en-us/windows/windows-app-sdk/api/winrt/microsoft.ui.input.inputnonclientpointersource.getforwindowid?view=windows-app-sdk-1.8) · [GetRegionRects](https://learn.microsoft.com/en-us/windows/windows-app-sdk/api/winrt/microsoft.ui.input.inputnonclientpointersource.getregionrects?view=windows-app-sdk-1.8) · [NonClientRegionKind](https://learn.microsoft.com/en-us/windows/windows-app-sdk/api/winrt/microsoft.ui.input.nonclientregionkind?view=windows-app-sdk-1.8) · [AppWindow.GetFromWindowId](https://learn.microsoft.com/en-us/windows/windows-app-sdk/api/winrt/microsoft.ui.windowing.appwindow.getfromwindowid?view=windows-app-sdk-1.8)
- WPF では `WindowStyle.None` でシステム枠とボタンを取り除ける。`WindowChrome` は `UseAeroCaptionButtons` が有効なら条件に応じて DWM へヒットテストを渡す一方、アプリが `IsHitTestVisibleInChrome` を設定した要素では先に `HTCLIENT` を返す。この実装に従えば、描画上はタイトルバーの中にあるボタンでも、`WM_NCHITTEST` からは通常のクライアント入力に見える場合がある。[WindowChrome の仕様](https://learn.microsoft.com/en-us/dotnet/api/system.windows.shell.windowchrome) · [WPF のヒットテスト実装](https://github.com/dotnet/wpf/blob/main/src/Microsoft.DotNet.Wpf/src/PresentationFramework/System/Windows/Shell/WindowChromeWorker.cs#L438-L475)
- UI Automation の `TitleBar` は子の `Button` を公開できる。標準 MSAA タイトルバーもボタンを公開するが、各ボタンのロールは共通の `ROLE_SYSTEM_PUSHBUTTON` である。UI Automation に全フレームワーク共通の Close 専用コントロール型は見当たらず、任意アプリの `AutomationId` やローカライズされる `Name` も閉じるボタンを特定する共通契約にならない。独自コントロールを照会できる範囲はアプリのプロバイダー実装に依存する。[UI Automation の TitleBar](https://learn.microsoft.com/en-us/windows/win32/winauto/uiauto-supporttitlebarcontroltype) · [MSAA の Title Bar](https://learn.microsoft.com/en-us/windows/win32/winauto/title-bar) · [UI Automation のコントロール型](https://learn.microsoft.com/en-us/windows/win32/winauto/uiauto-controltype-ids) · [AutomationId と Name の制約](https://learn.microsoft.com/en-us/windows/win32/winauto/uiauto-usefortesting) · [プロバイダーの概要](https://learn.microsoft.com/en-us/windows/win32/winauto/uiauto-providersoverview)

## 条件付きで使えるアクセシビリティ経路

- UI Automation は `ElementFromPoint` でクリック位置の要素を、対象 `HWND` に対応する要素からはその UI ツリーを調べられる。WinUI では非クライアント入力用の要素が座標ヒットを受け、同じウィンドウのツリーを辿ると `TitleBar` 配下に `AutomationId=Close` が見える事例がある。座標とツリーの両方を照合する理由になるが、他のフレームワークに同じ ID を期待する根拠にはならない。[UI Automation の要素取得](https://learn.microsoft.com/en-us/windows/win32/winauto/uiauto-obtainingelements) · [Microsoft 社員による WinUI の観測例](https://learn.microsoft.com/en-us/answers/questions/1464224/winui3-the-close-button-hasnt-automation-id-for-in)
- .NET の標準 Win32 UI Automation プロキシは、システムの閉じるボタンに `AutomationId=Close` を割り当てる一方、矩形の取得に `WM_GETTITLEBARINFOEX` を使う。同じ情報を別 API 経由で読んだ場合、元の情報が欠ける問題は解消しない。追加経路の効果は、対象アプリやフレームワークが別の情報を公開しているかで決まる。[WindowsTitleBar の実装](https://github.com/dotnet/wpf/blob/main/src/Microsoft.DotNet.Wpf/src/UIAutomation/UIAutomationClientSideProviders/MS/Internal/AutomationProxies/WindowsTitleBar.cs) · [矩形取得の実装](https://github.com/dotnet/wpf/blob/main/src/Microsoft.DotNet.Wpf/src/UIAutomation/UIAutomationClientSideProviders/MS/Internal/AutomationProxies/Misc.cs#L1080-L1108)
- `Invoke` 通知はプログラムからの呼び出しでも出る。四角い `BoundingRectangle` にはクリックできない点も含まれ得る。ボタンの所属先が対象のトップレベルウィンドウであること、有効かつ表示中であること、実際の物理クリック位置と一致すること、同じウィンドウが破棄されたことを照合する。UIA は別プロセスへの問い合わせを含むため、入力フックから同期で待たず、有界の読み取り経路で扱う。閉じた後の点照会では対象が消えるので、操作前に得られた情報と現在の対象・配置を照合する。[UI Automation イベント](https://learn.microsoft.com/en-us/windows/win32/winauto/uiauto-eventsoverview) · [プロパティの仕様](https://learn.microsoft.com/en-us/windows/win32/winauto/uiauto-automation-element-propids) · [ElementFromPoint](https://learn.microsoft.com/en-us/windows/win32/api/uiautomationclient/nf-uiautomationclient-iuiautomation-elementfrompoint) · [UI Automation のスレッド](https://learn.microsoft.com/en-us/windows/win32/winauto/uiauto-threading)

## Shortcut Expert での適用判断

1. 現行のボタン矩形と明示的 `HTCLOSE` を優先する。受付前の `WS_CAPTION` 要件や `TITLEBARINFOEX` の照会失敗で `HTCLOSE` へ進めない分岐は、明示的なボタンを持つ対象の追加候補として切り分けられる。Dia の実測ではヒット自体が `HTCLIENT` だったため、この変更だけで拾える根拠はない。[現行 W11 設計](../operations/window-close.md) · [対象とクリックの読み取り](../../native-helper/Window/WindowCloseObserver.cs)
2. 枠やボタンの意味を独立に公開するプロバイダーを対象に、同じトップレベルウィンドウに属する明示的な閉じるボタンを UIA などで取得する。`TitleBar` の矩形全体、右上の固定範囲、名前や ID が `Close` であることだけを保存条件にすると、タブやアプリ操作を排除できない。`GetWindowRect` と `GetClientRect` の差にも、クライアント領域内に描いたタイトルバーは現れない。[独自フレームのクライアント領域](https://learn.microsoft.com/en-us/windows/win32/dwm/customframe)
3. Dia の以前の同梱版試行では、実際に閉じる × を押した際に root と child が `HTCLIENT` を返し、標準タイトルバー矩形の外側と判定され、W11 のマウス候補が生成されなかった。後続の読み取りでも、Dia と ChatGPT から DWM ボタン矩形や有効・可視の標準タイトルバーボタンは得られなかった。

確認できた一次資料と既存の観測は、複数のフレームワークに共通の照合手順を作れることを示す。アプリが枠やボタンの意味をどの経路にも公開しない場合は、クリック先の操作を確定できないため W11 の候補は作らない。

## Dia の座標照会で見つかったボタン

- 開いている Dia の上部でウィンドウ矩形から計算した 56 点を `ElementFromPoint` で照会した。右上の閉じる候補は `Button` として有効・可視で、`InvokePattern` を公開していた。位置によって `Text` が返る場合も、親を辿ると同じ種類の `Button` が得られた。候補の `AutomationId` と `Name` はいずれも閉じる操作を示す固定カテゴリに該当した。
- 候補は同じトップレベルウィンドウに属し、祖先に `Tab`、`TabItem`、`Document` はなかった。候補の同じ親に最小化、最大化／復元、閉じるに相当する要素が連続していた。その `Pane` には入力欄や他のボタンも含まれていたため、`Pane` 全体の範囲を押下条件にする根拠にはならない。
- 読み取り範囲を限定した Control View の探索では `TabItem` を取得できなかった。タブの × を指定した負例、実クリックとウィンドウ破棄の照合、最大化や DPI の違いは未確認。観測にはクリックやコントロールの `Invoke` を使っていない。

## ChatGPT・Chrome・Notion の比較

各デスクトップアプリで、表示中のメインウィンドウ1つを対象にした。左右上端の各32点で実際のヒット先が対象のルートであることを確かめ、同じ座標でルートへの `WM_NCHITTEST` と UI Automation の `ElementFromPoint` を照会した。`HTCLOSE` の点で、Dia と同じく閉じる属性を持つ `Button` を、ヒットした要素からルートまでの祖先で探した。

| アプリ  | `HTCLOSE` を返した点数 | 同じ点の UI Automation ヒット                                   |
| ------- | ---------------------: | --------------------------------------------------------------- |
| ChatGPT |                 6 / 64 | `Group`。祖先に `Document` があり、閉じるボタンは得られなかった |
| Chrome  |                12 / 64 | `Pane`。祖先から閉じるボタンは得られなかった                    |
| Notion  |                 8 / 64 | `Group`。祖先に `Document` があり、閉じるボタンは得られなかった |

この3アプリの比較対象では、閉じるボタンへのヒットを `HTCLOSE` で識別できた。座標照会と祖先の探索では UI Automation の閉じるボタンを取得できず、対象ウィンドウ直下にも `TitleBar` は見つからなかった。標準経路の条件を満たす場面では `HTCLOSE` を優先し、Dia のように `HTCLIENT` を返す場合に UI Automation の明示的な閉じるボタンを調べる構成が、この比較に合う。実クリック、破棄の照合、W11 の保存はこの試行では未確認。

## Dia の実クリックと破棄

- 隔離した1秒期限の版では、ウィンドウの×の押下・解放をUI Automationで識別し、破棄の待機が期限切れでW11は0件だった。タブの×は閉じるボタンとして識別されず、ウィンドウは残り、W11は0件だった。
- 別の手動試行では、ボタン解放から約0.35秒で非表示になり、約1.94秒で同じウィンドウの `EVENT_OBJECT_DESTROY` が発生した。ハンドル消滅は約2.03秒後に確認した。
- 2.5秒期限の版では、ボタンを識別できた1回のW11が0件だった。次の同時計測では、ボタンの照合が成立せず、OS側では解放から約2.83秒で同じウィンドウの破棄が発生した。プロセス限定と全体のWinEvent購読は、この破棄をほぼ同時に受信した。
- 5秒以内の破棄または非表示を確認し、非表示後は最大60秒待つ版で、Diaのウィンドウの×を1回手動で押した。W11のマウス操作が隔離SQLiteに1件保存され、通知が表示された。複数ウィンドウの逆順確定と重複防止は人工fixtureで確認した。

## 開発版と同じヘルパーでの再調査

- 4操作の隔離観測で、Diaの×はW11候補1件、DiaとChatGPTのAlt+F4は入力を受信したが破棄待ちで期限切れ、ChatGPTの×は押下と解放の片方でボタンの情報を照会できず候補0件だった。
- Alt+F4の後続計測では、Diaの同じウィンドウは約0.36秒で非表示になり、約1.09秒で破棄された。ChatGPTの同じウィンドウは約0.03秒で非表示になり、8秒後も破棄とハンドル消滅は確認されなかった。
- 修正版を開発版のヘルパーに反映し、DiaのAlt+F4でW11のキー操作が隔離SQLiteに1件保存された。ChatGPTの×は押下・解放とも`HTCLOSE`を確認した。同じクリックの独立計測では非表示後も約8秒間ハンドルが残り、W11は0件だった。

## 背後にあるDiaの閉じるボタン

- 最初の2回は、同じクリックによる切替が1件ずつ保存された。閉じるボタンの押下はUI Automationで取得できたが、解放時にタイトルバー情報が取得できず、W11は0件だった。
- 押下に使った照会結果を保持する版では、解放時にタイトルバーとrootのヒット照会が応答しない条件で、同じ位置・対象の証拠を再照合できた。その1クリックでW01とW11が各1件隔離SQLiteに保存され、両操作の通知要求は1回だった。
