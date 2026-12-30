# 開発ドキュメントの案内

このページは、タスクに必要な**正本と補足情報を見つけるための索引**。すべての資料を毎回読む必要はない。対象が明確なら該当資料を直接参照し、実装の事実と現在の進捗はコード・テスト・Issueで確認する。

## 情報の正本

| 知りたいこと                             | 最初に参照する場所                                                                                                                                                                                      |
| ---------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| なぜ作るか・どんな成果を重視するか       | [プロダクトの目的・思想](product.md)                                                                                                                                                                    |
| 何を作るか・MVP・期待動作・公開合格条件  | [製品要件・受入条件](ui-requirements.md)                                                                                                                                                                |
| どういう責務分担で実現するか             | [全体設計・アーキテクチャ](design.md)                                                                                                                                                                   |
| 検出処理の現行構成・改修後の構成・移行順 | [検出アーキテクチャ](research/detection-architecture/README.md)                                                                                                                                         |
| Windows操作をどう検出・分類するか        | [操作別の技術設計](operations/README.md)                                                                                                                                                                |
| UI・通知・ウィンドウ動作の実装設計       | [機能別の設計](features/learning-ui.md)・[記録](features/records-ui.md)・[設定](features/settings-panel.md)・[通知](features/standard-notifications.md)・[ウィンドウ管理](features/window-lifecycle.md) |
| 保存・移行・削除の契約                   | [永続保存](storage/durable-storage.md)・[旧JSON移行](storage/json-migration.md)・[記録削除](storage/history-deletion.md)                                                                                |
| 開発環境・実行・検証コマンド             | [開発・検証ガイド](development.md)                                                                                                                                                                      |
| 補助ツール・Issue取得・CI監視            | [開発ツール](development-tools.md)                                                                                                                                                                      |
| レビュー時の確認観点                     | [コードレビュー規則](code-review.md)                                                                                                                                                                    |

画面の**外観・レイアウト・文言**は、[製品要件](ui-requirements.md)からリンクされている正式なFigmaノードも確認する。要件・受入条件は製品要件が正本であり、Figmaのサンプルデータは仕様ではない。

## 作業手順と実装の事実

- **共通指示・安全上の不変条件**：[AGENTS.md](../AGENTS.md)。
- **標準開発フロー・完了条件**：[開発・検証ガイド](development.md#development-workflow)。
- **実装・テストの進め方**：[テスト設計Skill](../.agents/skills/test-shortcut-coach/SKILL.md)。関連する変更のときだけ参照する。
- **Windows操作の成立性・検出経路の調査**：[Windows操作調査Skill](../.agents/skills/windows-operation-investigation/SKILL.md)。技術調査からOS単独の再現、定型回帰への引継ぎに使う。
- **実機調査・自動操作E2Eの手順**：[Windows 11 自動操作 E2E](windows-e2e.md)。
- **Issue・PR・CI・mergeの手順**：[GitHub操作Skill](../.agents/skills/github-workflow/SKILL.md)。GitHub操作時だけ参照する。
- **PR本文の作成・書き直し**：[PR記述Skill](../.agents/skills/pr-description/SKILL.md)。PR本文を記述するときだけ参照する。
- **実際のコード構造・動作**：`src/`・`native-helper/`を調査する。文書の実装経路が古い可能性があれば現行コードを確認する。
- **自動テストと技術検証**：[Electronの隔離試験とケース対応](fixture-e2e.md)、`tests/`・`validation/probes/`。実測原本は`validation/evidence/`。人工fixtureの成功を実際のWindows入力の成立証拠にしない。
- **進捗・未解決事項・受入結果**：[GitHub Issues](https://github.com/YutoMatsui21/shortcut-expert/issues)・PR・対応する証拠を参照する。最新の状態を履歴資料から推測しない。

## 判断理由や過去の失敗を調べる場合

現行の仕様・設計を先に確認したうえで、**なぜその方式にしたか、何を試して失敗したか**が必要なときだけ[技術調査・判断根拠](research/README.md)を参照する。

[過去資料](archive/README.md)は、旧MVP・旧実装・実施当時の調査と振り返り。**現行の正本ではない**。現在の判断へ採用するには、改めて要件・コード・Issueとの整合を確認する。

<a id="documentation-updates"></a>

## 文書を更新するときの最小ルール

**変更された情報の正本だけを更新**する。タスクに無関係な資料を読んだり、同じ内容を複数箇所に複製したりしない。

| 変更の種類                          | 更新・確認する対象                                                                              |
| ----------------------------------- | ----------------------------------------------------------------------------------------------- |
| 目的・成功指標・プロダクトの方針    | [product.md](product.md)。機能の合格条件は製品要件に置く                                        |
| MVP・機能・画面の期待動作、受入条件 | [ui-requirements.md](ui-requirements.md)を更新し、影響する個別設計・テスト・Figmaとの整合を確認 |
| 責務・依存関係・検出方式・保存方式  | [design.md](design.md)と影響する`operations/`・`features/`・`storage/`だけ更新                  |
| 実装の詳細のみの変更                | コード・テストを正本とし、仕様や設計意図が変わらなければ文書更新は不要                          |
| 技術調査・未解決事項・一時的な判断  | Issue・PRへ記録。後の判断に再利用する失敗理由・代替案だけ必要に応じて`research/`へ              |
| ファイルの移動・改名                | 移動先と、旧パスを指す参照元のリンクを修正。索引の案内も必要な場合のみ更新                      |

**変更完了前の確認**

1. 変更対象の**正本・関連する設計・テスト**の矛盾がないか、影響範囲だけ確認する。未確定事項を決定済みとして書かない。
2. Markdownを変更したら、追加・編集したリンクの到達先を確認する。**移動・改名時は参照元と移動先内の相対リンクも確認**する。
3. 文書のみの変更ではリンク・記述の整合を検証し、製品の動作を変えない限りビルドや実機テストを追加しない。CIの要否・必須チェックは[GitHub操作Skill](../.agents/skills/github-workflow/SKILL.md)と[開発ガイド](development.md)に従う。

旧仕様・実装履歴・日時付きの検証は現行の正本へ混入させず、必要な経緯だけ[archive/](archive/README.md)から参照する。
