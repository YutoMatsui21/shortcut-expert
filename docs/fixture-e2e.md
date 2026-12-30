# Electronの隔離試験と検証ケースの対応

通常版は `npm.cmd run build` 後に `npm.cmd run smoke` と `npm.cmd run e2e:fixture` を実行する。同梱版は `npm.cmd run package:dir` 後に `npm.cmd run smoke:packaged` と `npm.cmd run e2e:fixture:packaged` を実行する。詳細試験を絞る場合は `npm.cmd run e2e:fixture -- --settings` のように1系統を指定する。旧 `node scripts/test/smoke.mjs --storage` 等の個別指定と `--packaged`、`--package-dir` も使える。旧フラグなしの詳細試験は `--storage` へ移った。

## 起動経路

通常起動は検証runtimeを読み込まない。検証起動時にMainが `src/validation/validation-runtime.ts` を動的に読み込む。`smoke/application.ts` は計測開始、最大化の人工候補、通知要求、SQLite読取、一覧2カテゴリと操作数、学習状態変更、記録の50%表示、設定から計測停止・再開を確認する。終了時は共通処理で観測停止・helper shutdown・DB closeを待つ。

フルCIではunitの実行とカバレッジ計測を1回にまとめる。[Electronの計測](development-tools.md)にも既存の試験を使う。通常版Smokeをpackageと並行し、同梱版Smokeも実行する。従来はどちらの版でも通常呼び出しと `--storage` が同じ詳細試験を実行した。現在は各版でSmoke 1起動と以下の5系統10起動。系統ごとに専用userDataを作り、同一系統の再起動だけで共有する。各起動は30秒以内に終了コード0かつ `COACH_SMOKE_OK` が必要。失敗時は系統・起動番号と診断を確認する。CIはビルドハッシュ、個別ログ、画像・JSON、V02の証拠を収集する。

## 旧Mainからの対応表

基準は `770d23f`。表の旧名は `src/main/<名前>-smoke.ts`、移動先は `src/validation/e2e/` のTS。通常版と同梱版で同じ条件を検査する。Smokeで取り上げた正常系も詳細シナリオ内の前提・期待値として保持する。

| 旧名                  | Fixture E2Eの指定と移動先                | 維持する検証                                                                                                                                                    |
| --------------------- | ---------------------------------------- | --------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| learning              | `--storage` → learning                   | 操作順・合計、全状態変更、集計不変、往復・再読込、折り畳み・スクロール、4幅のグループ4件＋7件、画像・フォント・配置                                             |
| records               | `--storage` → records                    | 7日集計・行順・内部データ非公開、全ソート、期間・フィルター、往復・再読込・スクロール、4幅のKPI・行・画像                                                       |
| records-comparison    | `--comparison` → records-comparison      | 前期間比、欠測・既知ゼロ・記録なし、IPC、表示・絞り込みと判定表JSON                                                                                             |
| storage               | `--storage` → storage                    | 学習状態・設定の失敗と復旧、4幅のエラー表示、120日前、範囲外拒否、限定preload、全操作・複合操作、重複排除、読取故障・復旧、疑似休止復帰・停止維持、SQLite再open |
| validation-runtime.ts | `--storage` → shutdown-and-notifications | 終了時書込故障、終了取消・開始拒否・再試行、連続3件の計上と通知ID・各段階の件数                                                                                 |
| settings              | `--settings` → settings                  | 2画面×4幅、キー・フォーカス、保存中・失敗、トレイ、ログイン登録、休止中の停止                                                                                   |
| delete                | `--settings` → delete                    | 確認・取消・確定、連打、世代更新と設定保持、失敗・再試行・停止保持、4幅                                                                                         |
| migration             | `--migration` → migration（2起動）       | JSON原本、旧IDと欠測、SQLite・両画面、再起動後の二重取込防止                                                                                                    |
| activation            | `--activation` → activation（5起動）     | 初回・既存窓、非表示、通知クリック復元、停止保存・再起動、初期化失敗                                                                                            |

画面切替・待機は `support/navigation.ts`、最大化候補は `support/maximize.ts` を共有する。4幅試験は800・920・1120・1360pxで各画面の状態を操作し、PNGとレイアウトJSONを保存する。別途 `acceptance/ui-acceptance.ts` のV03では2画面×8サイズで境界前後・操作名・overflow・行数を検証し、要求寸法と補正前後の実測、画面別PNGと途中経過を残す。実行は `node scripts/acceptance/ui-acceptance.mjs --package-dir release --matrix-only`。V02は同梱版の保存障害受入として `npm.cmd run acceptance:storage` で実行する。

[Windows自動操作E2E](windows-e2e.md)はWindows上の疑似操作とOS結果を照合する。上記の隔離候補・通知代替から、自然入力の認識精度やOS通知実表示の合否は判定できない。
