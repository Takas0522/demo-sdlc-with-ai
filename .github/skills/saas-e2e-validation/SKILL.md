---
name: saas-e2e-validation
description: SaaSデモのPlaywrightブラウザーE2EやTestcontainersによるAPI・DB統合テストを追加、実行、調査する。Chromium・Docker・一時DB・専用プロセスの起動失敗をアプリの失敗から切り分ける。
---

# 隔離したE2Eの検証

1. `docs/development.md` の検証手順と `docs/architecture.md` の検証方針を確認する。ACと期待結果を特定し、環境のみなら `npm run test:e2e:smoke`、API・DBの整合性ならAPI統合テスト、ユーザー操作ならブラウザーE2Eを選ぶ。
2. Docker daemon・Chromium、ルートとWebのnpm依存、`dotnet build src/api` の成果物を確認する。`tests/e2e/app.fixture.js` がマイグレーションとseedを一時DBへ適用し、専用API・Webの準備を待つことを確認する。開発DBや既存サーバーを代用しない。
3. ルートで対象を絞って実行する。例: `npx playwright test tests/e2e/app-billing.spec.js --grep "monthly close"`。共有fixtureや契約を変えた場合は `npm run test:e2e:app` で影響範囲を確認する。性能試験は `docs/development.md` の条件に従う別の測定とし、通常のE2E結果と混同しない。
4. 失敗時は最初の失敗を、依存・環境、fixtureの起動やteardown、API応答、画面の期待値に切り分ける。fixtureのログ・HTTPステータス・必要に応じてPlaywrightのトレースを調べる。再現できないことを成功とせず、テストの無効化や安易なリトライで隠さない。
5. 正確な実行コマンド、対象AC、成功・失敗・スキップの結果と未実施理由を記録する。環境スモークだけが成功した場合は、アプリのE2Eは未確認とする。
