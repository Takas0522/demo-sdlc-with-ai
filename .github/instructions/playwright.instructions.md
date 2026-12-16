---
applyTo: "tests/e2e/**,playwright.config.js"
---

# Playwright / Testcontainers

- ブラウザーの業務フローは `getByRole`・`getByLabel` と自動再試行する `expect` で、画面に見える挙動を確認する。CSSの実装詳細、固定待機、テストの実行順に依存しない。
- 実アプリのテストは `tests/e2e/app.fixture.js` を使う。TestcontainersのPostgreSQL、専用API・Webプロセス、Cookieとテストデータを隔離し、準備完了まで待つ。失敗時も後片付けし、開発DBや既に起動したサーバーにフォールバックしない。
- API・DB統合テストは、レスポンスのステータス・業務コードに加え、拒否や競合の後で副作用や二重作成がないことも確認する。ブラウザーの操作フローとは目的を分け、必要な層を選ぶ。
- `npm run test:e2e:app` と `npm run test:e2e:smoke` を区別する。対象テストを絞る場合はルートから `npx playwright test` に対象ファイルや `--grep` を指定する。失敗を隠すためにスキップ・リトライ・待機時間を増やさない。

参考: [Playwright Best Practices](https://playwright.dev/docs/best-practices)
