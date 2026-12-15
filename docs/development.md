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

React用の5173、API用の5000はVS Codeのポート転送対象。アプリ自体はまだなく、この設定はサーバーを起動しない。

## 開発DB

コンテナ内から接続する開発専用の接続情報:

```text
Host=db;Port=5432;Database=saas_development;Username=saas_dev;Password=local_dev_only
```

パスワードは架空データだけを扱うローカル開発用の固定値で、本番や共有環境には使用しない。DBのポートをホストには公開しない。コンテナの停止や再作成後もボリュームのデータは残る。ボリュームの削除は開発DBを消すため、自動では行わない。

## E2EとテストDBの分離

`npm run test:e2e:smoke`はChromiumを起動し、Testcontainersで作成した一時PostgreSQLに接続する**環境確認**であり、未実装のアプリのE2Eテストではない。PostgreSQLはランダムなホストポートを使用し、開発DBの`db`や永続ボリュームには接続しない。テスト成功・失敗時に`finally`でコンテナを停止する。異常終了時はTestcontainersのリソースリーパーが後片付けする。

実際のアプリを実装する際は、次の契約を満たすE2E fixtureを追加する。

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
