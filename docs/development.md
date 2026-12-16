# 開発環境

## 前提と起動

- Docker EngineまたはDocker Desktop、Docker Compose、VS CodeとDev Containers拡張機能。
- 標準の`/var/run/docker.sock`を利用できるDocker環境。Docker daemonへのアクセス権が必要。
- GitHub Copilot CLIの利用には認証と、利用するアカウント・組織の条件を満たす必要がある。
- インターネット接続（イメージ・Dev Container Features・npmパッケージ・ブラウザーの取得）。

VS Codeでリポジトリを開き、コマンドパレットから **Dev Containers: Reopen in Container** を選択する。初回ビルドはChromiumとOS依存パッケージをダウンロードするため時間がかかる。PostgreSQLがhealthyになってから開発コンテナが起動し、作成時に`npm ci`を実行する。依存関係を変更した場合はコンテナ内で`npm ci`を再実行する。

| 構成 | 内容 |
| --- | --- |
| 開発コンテナ | Debian、Node.js 24、.NET SDK 10、Git、GitHub CLI、GitHub Copilot CLI、Docker CLI / Compose、Playwright Chromium |
| 開発DB | PostgreSQL 16、Composeサービス名`db`、データは名前付きボリュームで保持 |
| テストDB | Testcontainersがテスト時に別のPostgreSQL 16を作成し、終了時に削除 |

ビルド後にターミナルで確認する。

```bash
node --version
dotnet --version
gh --version
copilot --version
docker version
npm run test:e2e:smoke
```

GitHub CLIは`gh auth login`、Copilot CLIは`copilot`起動後の`/login`で必要に応じて認証する。認証情報をリポジトリに保存しない。CLIの使用可否は契約とポリシーに従う。

React用の5173、API用の5000はVS Codeのポート転送対象。この設定だけではサーバーは起動しない。`forwardPorts`はVS Codeの転送設定であり、Docker Composeによるホストポートの公開ではない。

## アプリの起動

Dev Container内で、APIの接続先を設定する。次の値はコンテナ内の架空データ用開発DB専用。

```bash
export ConnectionStrings__Saas='Host=db;Port=5432;Database=saas_development;Username=saas_dev;Password=local_dev_only'
export ASPNETCORE_ENVIRONMENT=Development
dotnet run --project src/api -- migrate
dotnet run --project src/api -- seed
ASPNETCORE_URLS=http://0.0.0.0:5000 dotnet run --project src/api --no-launch-profile
```

別のターミナルでWebを起動する。

```bash
npm ci --prefix src/web
npm run dev --prefix src/web
```

WebとAPIはコンテナ内の全インターフェースで待ち受ける。VS Codeの**ポート**タブで転送先を確認し、ホストのブラウザーで `http://localhost:5173` を開く。APIのOpenAPI文書は転送された `http://localhost:5000/openapi/v1.json`。ホスト側のポートが競合する場合は、ポートタブに表示された転送先を使用する。Webは同一オリジンの `/api` をコンテナ内のAPIへ転送する。別のWeb URLを使う場合はAPIの `Demo__Origin` を実際のオリジンに合わせる。`0.0.0.0`自体はブラウザーで開くアドレスではない。模擬ログイン・疑似実績はDevelopment限定であり、信頼できる開発環境でのみ利用し、外部公開しない。

マイグレーションとseedは別コマンド。seedは開発環境でのみ実行でき、架空データを追加する。旧seedの未変更のコード・名称は新しい表記へ更新するが、手入力で変更済みの値や確定請求は上書きしない。起動済みの開発環境にも `seed` だけを再実行できる。

- 空のDBでは顧客13社・テナント21件・受注35件・確定請求9件を用意する。ダッシュボードでは開設待ち、管理者設定待ち、一部有効化などを確認できる。
- `kohaku-hq`（琥珀デザイン工房 本社）では、初回投入時点の直近の利用実績と過去月の確定請求を見られる。当月・過去月は日本時間で判断する。
- `hokusei-hq` は従来どおり2026年11月の計算例。税抜36,750円・消費税3,675円・税込40,425円をプレビューし、月が終了していれば手動で締められる。デモを一からやり直す場合は別の空DBを使い、開発DBのボリュームは削除しない。

### 検証コマンド

```bash
npm run lint --prefix src/web
npm test --prefix src/web
npm run build --prefix src/web
dotnet test tests/api
dotnet build src/api
npm run test:e2e:app
```

実アプリのE2Eは起動済みの開発API・DBを必要としない。一時DBと専用プロセスを起動するため、DockerとChromiumの前提は環境スモークテストと同じ。

アプリのE2Eはユーザー操作を通すシナリオと、API・DBの境界条件を検証するテストを含む。ブラウザーの業務シナリオでは、営業が顧客・受注を登録し、運用がテナントのアクティベーション・管理者設定という有効化条件を満たしてサービスを有効化する。また、運用が利用実績を生成・再送し、請求プレビューを確認して締め、確定請求を再表示する流れを検証する。再送時に実績が二重計上されないこと、必要条件を満たす前は有効化できないことも画面上で確認する。

`npm test --prefix src/web` はVitestとTesting LibraryによるReactの単体テスト。APIをモックするため、Dockerや起動済みのアプリは不要。`dotnet test tests/api` はxUnitによる請求計算ドメインの単体テスト（料金方式、端数、JST月境界、入力検証など）。画面の業務操作フローはPlaywrightのブラウザーE2Eで検証する。

[性能目標](requirements.md#7-非機能要件案)の測定は `SAAS_PERFORMANCE=1 npx playwright test tests/e2e/app-performance.spec.js --workers=1` で実行する。独立DBに顧客100件・テナント200件・月間イベント10万件を用意し、ウォームアップ後に一覧ごとの100リクエスト（並行5）と対象テナントの締めを計測する。比較時はホストのCPU・メモリ・実行負荷を揃え、環境差のある測定結果は別に記録する。

### PRのテストダッシュボード

PRのCIでは、Vitest・xUnitの単体テスト、実アプリE2E・API/DB統合、環境スモークの結果を分けて集計する。テストが失敗した場合も得られた結果を集計し、前段の失敗で未実行になったテスト群と、実行したテスト群内のスキップを区別する。レポート自体はCIの合否を変えない。

HTMLはActions実行の `ci-test-dashboard-<実行試行番号>` に保存される。同一リポジトリ内のPRでは、公開権限があればPRの **Artifacts** に `ci-test-dashboard` として追加・更新する。既存のPR Artifactsには触れない。PRの変更コミットとCIが検証したマージコミットの両方をHTMLに表示する。PR側のプレビューが使えない場合はActionsからHTMLを確認する。

件数の比較元は `.github/test-results-state.json`。mainへのpushでCIの全ジョブが成功し、全テスト群の集計が揃ったときだけ、CIがテスト対象SHAと成功・失敗・スキップ件数をコミットする。PRではbase側のStateを読み取るだけで更新しない。初回や結果欠落時は差分を「比較なし」とし、件数の増減はテストの品質や個別テストの追加・削除を保証しない。Stateのみの更新はCIを再起動しない。mainが先に進んだ場合は古い結果を保存せず、次のCIを待つ。ブランチ保護でbotの直接pushが許可されない場合は更新ジョブが失敗するため、保護を迂回せず運用方法を見直す。

## 開発DB

コンテナ内から接続する開発専用の接続情報:

```text
Host=db;Port=5432;Database=saas_development;Username=saas_dev;Password=local_dev_only
```

パスワードは架空データだけを扱うローカル開発用の固定値で、本番や共有環境には使用しない。DBのポートをホストには公開しない。コンテナの停止や再作成後もボリュームのデータは残る。ボリュームの削除は開発DBを消すため、自動では行わない。

## E2EとテストDBの分離

`npm run test:e2e:smoke`はChromiumを起動し、Testcontainersで作成した一時PostgreSQLに接続する**環境確認**であり、未実装のアプリのE2Eテストではない。PostgreSQLはランダムなホストポートを使用し、開発DBの`db`や永続ボリュームには接続しない。テスト成功・失敗時に`finally`でコンテナを停止する。異常終了時はTestcontainersのリソースリーパーが後片付けする。GitHub Actionsでも同じ環境確認を実行する設定を用意するが、GitHub上の実行結果は別途確認する。

ActionsベースのCopilotエージェント用に`.github/workflows/copilot-setup-steps.yml`を用意する。この設定はデフォルトブランチへの反映後に対象セッションで利用され、cloud sandboxやローカルのFleetには適用されない。セットアップが失敗すると残りの準備がスキップされ、不完全な環境でエージェントが作業を開始し得るため、セッションログと検証結果を確認する。GitHub上の手動実行や実セッションでの確認は、権限・利用条件の確認後に行う。

アプリのE2E fixtureは、次の分離を前提とする。

1. テストごと、または相互干渉しないように独立性を保証したworkerごとに、新しいPostgreSQLコンテナを作る。テスト実行間・並列実行間でDBを共有しない。
2. 発行されたホスト・ポート・認証情報から接続文字列を組み立て、マイグレーションとテスト専用の決定的なseedを適用する。
3. APIを**専用プロセス**として起動し、その接続文字列を渡す。既存の開発APIや開発DBへのフォールバックは許可しない。APIとWebのポートも並列実行時に競合しないよう割り当てる。
4. APIの準備完了を待ってからPlaywrightを実行する。起動失敗を明示し、テスト結果を成功扱いにしない。
5. `finally`やfixtureのteardownでAPI・ブラウザー・DBを停止する。異常終了時のリソースリーパーも有効のままにする。

テストデータの変更がテスト間に漏れないこと、開発DBのデータがテスト前後で変わらないことも実アプリのE2E導入時に検証する。Dockerデーモンのポート公開はホストのネットワーク設定に依存するため、信頼できるローカル環境でのみ実行する。

Playwrightのnpm依存とDockerfile内の`PLAYWRIGHT_VERSION`は同じ版に保つ。更新時は両方を更新し、lockfileを再生成してDev Containerをリビルドする。

## Dockerとセキュリティ

Docker outside of Dockerを使うため、コンテナ内のDocker CLI・Testcontainersは**ホストのDocker daemon**を操作する。Dockerソケットへのアクセスはホスト上の強い権限に相当する。信頼できないリポジトリやコードをこの環境で実行しない。Testcontainersのコンテナもホスト側で動くため、コンテナ内のパスをホストからのbind mountにそのまま指定しない。

`host.docker.internal`をLinuxでもhost-gatewayとして解決し、Testcontainersがホスト上の動的ポートへ接続する。非標準のDockerソケット・rootless Docker・リモートDockerでは追加設定が必要な場合がある。Docker Desktopのホスト名解決やファイアウォールで接続できない場合も含め、環境に合わせて`TESTCONTAINERS_HOST_OVERRIDE`とソケットのマウントを調整する。Docker socketの権限は緩めない。

開発コンテナとDBは、VS Codeでリモート接続を閉じると停止する。ホストから停止する場合は、`docker compose ls`で対象プロジェクト名を確認し、次の`PROJECT_NAME`を置き換えて実行する。

```bash
docker compose -p PROJECT_NAME -f .devcontainer/docker-compose.yml stop
```

`down -v`は開発DBボリュームを削除するので、データ消去を明示的に意図した場合以外は使用しない。

## 参考

- [Dev Containers: Docker outside of Docker](https://github.com/devcontainers/features/tree/main/src/docker-outside-of-docker)
- [Testcontainers for Node.js: PostgreSQL](https://node.testcontainers.org/modules/postgresql/)
- [Playwright: Browsers](https://playwright.dev/docs/browsers)
- [GitHub Copilot CLI installation](https://docs.github.com/en/copilot/how-tos/copilot-cli/set-up-copilot-cli/install-copilot-cli)
