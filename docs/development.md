# 開発環境

## 前提と起動

- Node.js 24、.NET SDK 10。ブラウザー検証にはPlaywright ChromiumとOS依存パッケージ。
- Dev Containerを使う場合のみ、Docker、Docker Compose、VS CodeとDev Containers拡張機能。
- GitHub Copilot CLIの利用には認証と、利用するアカウント・組織の条件を満たす必要がある。
- インターネット接続（イメージ・Dev Container Features・npmパッケージ・ブラウザーの取得）。

Dev Containerを使う場合は、VS Codeの **Dev Containers: Reopen in Container** で開く。初回ビルドでChromiumとOS依存パッケージを導入し、作成時に`npm ci`を実行する。ホストやCloud環境でもDBサーバーやDockerは不要。

| 構成 | 内容 |
| --- | --- |
| 開発コンテナ | Debian、Node.js 24、.NET SDK 10、Git、GitHub CLI、GitHub Copilot CLI、Playwright Chromium |
| 開発DB | APIの作業ディレクトリの `saas-demo.sqlite`（Developmentの既定値） |
| テストDB | テストごとに一時ディレクトリへ作る独立したSQLiteファイル |

ホストでブラウザー検証する場合は、リポジトリルートで次を実行する。

```bash
npm ci
npx playwright install --with-deps chromium
npm run test:e2e:smoke
```

GitHub CLIは`gh auth login`、Copilot CLIは`copilot`起動後の`/login`で必要に応じて認証する。認証情報をリポジトリに保存しない。CLIの使用可否は契約とポリシーに従う。

React用の5173、API用の5000はVS Codeのポート転送対象。この設定だけではサーバーは起動しない。`forwardPorts`はVS Codeの転送設定であり、Docker Composeによるホストポートの公開ではない。

## アプリの起動

リポジトリルートから、架空データ用のSQLiteファイルを初期化してAPIを起動する。複数の作業環境を使う場合も、同じセッション内の3コマンドには同じ絶対パスを渡す。

```bash
export ConnectionStrings__Saas="Data Source=$PWD/saas-demo.sqlite"
export ASPNETCORE_ENVIRONMENT=Development
dotnet run --project src/api -- migrate
dotnet run --project src/api -- seed
ASPNETCORE_URLS=http://127.0.0.1:5000 dotnet run --project src/api --no-launch-profile
```

別のターミナルでWebを起動する。

```bash
npm ci --prefix src/web
npm run dev --prefix src/web
```

ブラウザーで `http://localhost:5173` を開く。Dev ContainerではVS Codeの**ポート**タブで転送先を確認する。APIのOpenAPI文書は `http://localhost:5000/openapi/v1.json`。Webは同一オリジンの `/api` をAPIへ転送する。別のWeb URLを使う場合はAPIの `Demo__Origin` を実際のオリジンに合わせる。模擬ログイン・疑似実績はDevelopment限定であり、外部公開しない。

マイグレーションとseedは別コマンド。seedは開発環境でのみ実行でき、架空データを追加する。起動済みの開発環境でも再実行でき、手入力で変更済みの値や確定請求は上書きしない。

- 空のDBでは顧客13社・テナント21件・受注35件・確定請求9件を用意する。ダッシュボードでは開設待ち、管理者設定待ち、一部有効化などを確認できる。
- `kohaku-hq`（琥珀デザイン工房 本社）では、初回投入時点の直近の利用実績と過去月の確定請求を見られる。当月・過去月は日本時間で判断する。
- `hokusei-hq` は従来どおり2026年11月の計算例。税抜36,750円・消費税3,675円・税込40,425円をプレビューし、月が終了していれば手動で締められる。デモを最初からやり直す場合は `Data Source` に別のファイルパスを指定する。

### 検証コマンド

```bash
npm run lint --prefix src/web
npm test --prefix src/web
npm run build --prefix src/web
dotnet test tests/api
dotnet build src/api
npm run test:e2e:app
```

実アプリのE2Eは起動済みの開発API・DBやDockerを必要としない。一時DBと専用プロセスを使う。

アプリのE2Eはユーザー操作を通すシナリオと、API・DBの境界条件を検証するテストを含む。ブラウザーの業務シナリオでは、営業が顧客・受注を登録し、運用がテナントのアクティベーション・管理者設定という有効化条件を満たしてサービスを有効化する。また、運用が利用実績を生成・再送し、請求プレビューを確認して締め、確定請求を再表示する流れを検証する。再送時に実績が二重計上されないこと、必要条件を満たす前は有効化できないことも画面上で確認する。

`npm test --prefix src/web` はVitestとTesting LibraryによるReactの単体テスト。APIをモックするため、Dockerや起動済みのアプリは不要。`dotnet test tests/api` はxUnitによる請求計算ドメインの単体テスト（料金方式、端数、JST月境界、入力検証など）。画面の業務操作フローはPlaywrightのブラウザーE2Eで検証する。

[性能目標](requirements.md#7-非機能要件案)の測定は `SAAS_PERFORMANCE=1 npx playwright test tests/e2e/app-performance.spec.js --workers=1` で実行する。独立DBに顧客100件・テナント200件・月間イベント10万件を用意し、ウォームアップ後に一覧ごとの100リクエスト（並行5）と対象テナントの締めを計測する。比較時はホストのCPU・メモリ・実行負荷を揃え、環境差のある測定結果は別に記録する。

### PRのテストダッシュボード

仕様・ユーザーシナリオは[Lean 4の検証手順](formal-specification.md)でも検査する。モデルを変更した場合は `python .github/scripts/formal_check.py` と `python .github/scripts/formal_negative.py` を実行する。C#の通常単体テストは保存済みのLean生成ケースとの適合検査を含む。CIでは生成ケースの鮮度も確認する。

PRのCIでは、Vitest・xUnitの単体テスト、実アプリE2E・API/DB統合、環境スモーク、Leanの仕様・証明・シナリオ検査、破綻検出の負例検査、Lean / C#適合の結果を分けて統合する。Leanの件数は定理数ではなく検査段階数とし、C#適合はAPI単体群との二重計上を避ける。テストが失敗した場合も得られた結果を集計し、前段の失敗で未実行になったテスト群と、実行したテスト群内のスキップを区別する。レポート自体はCIの合否を変えない。

HTMLはActions実行の `ci-test-dashboard-<実行試行番号>` に保存される。同一リポジトリ内のPRでは、公開権限があればPRの **Artifacts** に `ci-test-dashboard` として追加・更新する。既存のPR Artifactsには触れない。PRの変更コミットとCIが検証したマージコミットの両方をHTMLに表示する。PR側のプレビューが使えない場合はActionsからHTMLを確認する。

件数の比較元は `.github/test-results-state.json`。mainへのpushでCIの全ジョブが成功し、全テスト群の集計が揃ったときだけ、CIがテスト対象SHAと成功・失敗・スキップ件数をコミットする。PRではbase側のStateを読み取るだけで更新しない。初回や結果欠落時は差分を「比較なし」とし、件数の増減はテストの品質や個別テストの追加・削除を保証しない。Stateのみの更新はCIを再起動しない。mainが先に進んだ場合は古い結果を保存せず、次のCIを待つ。ブランチ保護でbotの直接pushが許可されない場合は更新ジョブが失敗するため、保護を迂回せず運用方法を見直す。

## 開発DB

SQLiteファイルはGitの対象外。ワークスペース内のファイルはDev Containerを再作成しても残る。旧PostgreSQLのデータはSQLiteへ自動変換せず、既存のDB・ボリュームや適用済みの旧SQLはそのまま残す。

## E2EとテストDBの分離

`npm run test:e2e:smoke`はChromiumの起動と、一時SQLiteファイルへの読み書きを確認する**環境確認**。実アプリのE2Eの代替ではない。GitHub Actionsでも同じコマンドを実行する。

ActionsベースのCopilotエージェント用に`.github/workflows/copilot-setup-steps.yml`を用意する。この設定はデフォルトブランチへの反映後に対象セッションで利用され、cloud sandboxやローカルのFleetには適用されない。セットアップが失敗すると残りの準備がスキップされ、不完全な環境でエージェントが作業を開始し得るため、セッションログと検証結果を確認する。GitHub上の手動実行や実セッションでの確認は、権限・利用条件の確認後に行う。

アプリのE2E fixtureは、次の分離を前提とする。

1. テストごとに新しい一時ディレクトリを作る。テスト実行間・並列実行間でDBを共有しない。
2. `Data Source` にそのディレクトリ内のSQLiteファイルを指定し、実アプリのマイグレーションと架空seedを適用する。
3. APIを**専用プロセス**として起動し、その接続文字列を渡す。既存の開発APIや開発DBへのフォールバックは許可しない。APIとWebのポートも並列実行時に競合しないよう割り当てる。
4. APIの準備完了を待ってからPlaywrightを実行する。起動失敗を明示し、テスト結果を成功扱いにしない。
5. 成否にかかわらず専用プロセスを停止し、テスト用ディレクトリを削除する。

Playwrightのnpm依存とDockerfile内の`PLAYWRIGHT_VERSION`は同じ版に保つ。更新時は両方を更新し、lockfileを再生成してDev Containerをリビルドする。

コミットするlockfileの取得先は `https://registry.npmjs.org/` に揃え、特定環境のミラーURLを固定しない。ローカルでパッケージプロキシを使う場合はnpmの `registry` 設定で指定する。依存更新後は、プロキシ経由の `npm ci` が成功することと、lockfileにミラーURLが混入していないことを確認する。GitHub Actionsからの取得はCIでも別途確認する。

## 参考

- [Playwright: Browsers](https://playwright.dev/docs/browsers)
- [GitHub Copilot CLI installation](https://docs.github.com/en/copilot/how-tos/copilot-cli/set-up-copilot-cli/install-copilot-cli)
