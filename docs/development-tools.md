# 開発ツールの使い方

開発ガイドに載せきらない**取得・調査・PR監視・実行環境の補助ツール**だけを扱う。標準のビルド・テスト手順は[開発ガイド](development.md)、ツールの実装と引数は`scripts/`・[package.json](../package.json)、GitHub操作の規則は[GitHub操作Skill](../.agents/skills/github-workflow/SKILL.md)を正本とする。

## 1. 実行環境を確認する

```powershell
npm.cmd run dev:check
npm.cmd run dev:check -- --require=electron,sdk,helper
```

`scripts/dev/dev-run.mjs`はツール実行時のTEMPとnpm/Electron cacheを作業先へ向ける。`dev:check`は書込可能性と部品の有無を検査し、SDKの解決バージョンも表示するが、ソースの再buildや動作検証はしない。不足があれば`npm.cmd run dev:install`、Electron本体のみ不足なら`npm.cmd run dev:electron`を使う（ネットワーク取得あり）。SDK版は[global.json](../global.json)、Node/Electron版は[package.json](../package.json)を参照。

権限・接続エラーは**最初の失敗原因**を確認する。同じ失敗を設定変更なしで繰り返さず、別worktreeの生成物を無条件に流用しない。

<a id="windows-workspace-git"></a>

### 管理されたWindows環境のGit

Windowsの実行アカウントとチェックアウトの所有者が異なる環境では、初回から次の形でリポジトリのパスを渡す。

```powershell
node scripts/dev/with-workspace-git.mjs git status --short --branch
node scripts/dev/with-workspace-git.mjs gh pr view <PR番号> --json headRefOid
```

ラッパーは自身があるチェックアウトのパスを、既存のGit設定に追加して起動したコマンドとその子プロセスへ渡す。`cs.exe`・`codex.exe`など内部でGitを呼ぶツールにも使える。設定の有効範囲はそのコマンドの実行中に限る。

### Windowsビルドのリネーム失敗

- `EPERM` が出たら、最初の失敗にある移動元・移動先で、helper publish後の `.tools/native-publish` とElectron展開後の `win-unpacked.tmp` を区別する。`dev:check` が検査するのはキャッシュと一時領域の簡易ファイル操作まで。
- helper publish後の失敗では、通常のWindowsユーザー環境で同じrevisionの `npm.cmd run helper:build` と、必要なnative試験を実行する。先に成功したpublishだけでhelperの入れ替えを確認済みと扱わない。
- Electron展開後の失敗では、通常のWindowsユーザー環境で同じpackageコマンドを実行する。展開工程を切り分ける診断では、バージョンとアーキテクチャが一致するローカルの展開済みElectronを `--config.electronDist` に指定できる。診断は別出力先で `--publish never` を指定し、標準の配布経路の検証結果と区別する。

<a id="仕様の取得と読取"></a>

## 2. Issueとソースを必要な範囲だけ読む

`scripts/dev/github-workflow.mjs`は`gh`を利用してIssue本文を取得し、revision/hash付きで`.tools/issues/`にcacheする。変更が必要なら`--refresh`で再取得する。

```powershell
node scripts/dev/github-workflow.mjs issue 14 --repo=YutoMatsui21/shortcut-expert
node scripts/dev/github-workflow.mjs issue 14 --repo=YutoMatsui21/shortcut-expert --section="見出し一覧の正確な見出し"
```

- `gh auth status`で**現在の実行環境**の認証を確認。CLIが利用できないときだけ接続済みGitHubツールを使う。
- 変更ファイルの一覧と差分を起点に、`rg -n`で型・関数・呼出し元を特定する。実行ログは終了コード・失敗箇所・必要な前後行を返す。出力が切れたら、追加で必要な行範囲を指定する。
- 読込失敗やcache破損を最新仕様と見なさず、取得元・revisionを確認する。

<a id="pr監視"></a>

## 3. PRとCIを確認する

PR前レビュー、必須チェック、マージ可能性の確認手順は[GitHub操作Skill](../.agents/skills/github-workflow/SKILL.md)を参照する。

```powershell
gh pr checks <PR番号> --watch --interval 30
```

詳細なチェックや未解決threadが必要なら`scripts/dev/github-workflow.mjs pr-status`でheadを指定して要約を取得できる。

```powershell
$prHead = git rev-parse HEAD
node scripts/dev/github-workflow.mjs pr-status <PR番号> --repo=YutoMatsui21/shortcut-expert --head=$prHead
```

- `head`不一致、チェック未開始・skip・取得失敗を成功と扱わない。必要時のみ`--details`で全文を取得する。
- 反復取得ではステータス要約を優先し、生ログや全コメントを繰り返し取り込まない。branch protectionの追加条件は別に確認する。

## 4. 編集・診断の注意

- 変更は対象箇所と差分に限定する。古いpatchが失敗したら対象行を再読込する。
- 日本語ファイルをPythonで編集する場合は`python -X utf8`などでUTF-8を明示する。
- 短いコマンドは初回のツール応答で終了結果を取得し、長時間処理はセッションの待機機能で実際の終了状態を確認する。
- フルCIでは通常版Smokeと同梱版作成を並列実行し、両方の終了後にbuildハッシュを記録する。通常版・同梱版で[Fixture E2Eの各系統](fixture-e2e.md)を各1回実行し、同梱版Smoke・V02も必須とする。系統ごとのログ名は従来の `*-smoke.log` を維持する。
- `quality.yml` の `windows-quality` はunitの実行と同時にLCOVを出力する。通常版の各Electron試験では `COACH_FIXTURE_COVERAGE` を指定し、MainのV8実行結果をc8でTypeScriptへ戻す。source mapは同梱前に退避し、V02と全試験後の変換時だけMainに戻す。`sonar-quality` は同一runの `test-coverage` から両方のLCOVを受け取り、C#の計測と合わせて解析する。両レポートの行ヒットと、通常版6系統の各エントリー関数の呼び出しを必須とする。
- C#は同じartifactのXML 2本を使う。`windows-quality` が `npm.cmd run test:native:coverage` を実行し、同梱用helperをテスト前に1回publishする。`dotnet-coverage` 18.1.0がnativeランナーを起動するので、PolicyのJSONをNodeが検証し、実helper・タスクバーUIA Workerを含む子プロセスも計測される。ObserverコールバックはWin32代替DLLをビルドして独立に実行する。
- `sonar-native-coverage.xml` はPolicyTests内の本番ソース、helper内の `ObserverHost.cs` と `TaskbarQuery.cs` の子プロセス専用 `RunWorker`、`sonar-observer-coverage.xml` はObserverFixtures内の `Observer.cs` と `CaptionHitTest.cs` を必須とする。両jobともモジュール内のsource IDと `covered="yes"` を照合する。`sonar-quality` は同一runのXMLを取得して検査し、Scanner begin → helperの非増分build → endでQuality Gateの結果を待つ。
- Electron Smoke・Fixture E2Eは専用のTEMP/cacheと隔離userDataを使い、**成功markerがないexit 0は合格にしない**。検証結果はbuild・環境と結び付けて残す。
