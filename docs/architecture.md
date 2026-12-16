# 技術構成案

初期版の技術構成です。対応するパッケージのバージョンは各プロジェクトの定義に記録し、クラウド配備は対象外とします。

## 1. 全体構成

```mermaid
flowchart LR
    U[社内担当者] --> WEB[React / TypeScript]
    WEB --> API[ASP.NET Core / .NET 10]
    API --> DB[(SQLite)]
    API --> CALC[課金ドメインロジック]
    API --> GEN[開発用の疑似実績生成]
```

- フロントエンド: React、TypeScript、Vite。
- バックエンド: .NET 10 / ASP.NET Core Minimal API、Microsoft.Data.SqliteとDapper、SQLマイグレーション。
- SQLiteは単一ファイル・共有スキーマとし、テナント関連データをTenantIdまたは契約の関連で識別する。
- 初期版はモジュール分割した単一API。マイクロサービス、メッセージブローカー、分散トランザクションは導入しない。
- OpenAPIをAPI契約とし、フロントエンドとの型の整合を検証する。
- Web・APIはホストまたは任意のDev Containerで動かせる。DBサーバーを起動する必要はない。[開発環境](development.md)を参照。本番環境へのデプロイは想定しない。

### UIの方針

調査時点（2026年12月）の候補は、コードを取り込んでカスタマイズできる[shadcn/ui](https://ui.shadcn.com/docs)、機能の豊富な[Material UI](https://mui.com/material-ui/getting-started/)、アクセシブルな低レベル部品を段階導入できる[Radix Primitives](https://www.radix-ui.com/primitives/docs/overview/introduction)。今回は既存のネイティブフォームとテーブルを維持し、フレームワーク全体の導入は見送る。複雑な対話部品が必要になった場合にRadix等を再評価する。

共通CSSのデザイントークン、サイドナビ、状態表示と[Carbonのデータテーブル指針](https://www.carbondesignsystem.com/building-blocks/core/components/data-table/guidelines)を参考に情報階層を整え、アイコンはLucideを使用する。小画面での横スクロール、キーボード操作、ラベル、フォーカス表示、色以外での状態識別を維持する。

通常は主領域だけをスクロールさせ、画面遷移時は主領域を先頭へ戻してフォーカスする。前画面の進行中のキーボードスクロールを新画面へ引き継がず、非同期データの表示後も先頭位置を維持する。

## 2. モジュールと配置案

| モジュール | 責務 |
| --- | --- |
| Sales | 顧客、受注、確定・取消 |
| Tenancy | テナント、状態履歴、管理者 |
| Catalog | サービス、料金プラン版、公開 |
| Subscriptions | 有効化、料金変更予約、終了予約 |
| Billing | 実績集計、純粋な料金計算、プレビュー、締め |
| Audit | 重要操作の監査 |

Webは`src/web`、APIとSQLマイグレーションは`src/api`に配置する。React単体テストは対象コンポーネントの隣、.NET単体テストとPlaywrightテストは`tests`に配置する。

APIのエンドポイント・ユースケース・ドメインルール・永続化の責務を分けるが、初期段階から多数のプロジェクトや汎用Repositoryを設けない。料金計算はHTTP・DBに依存しない関数として単体テスト可能にする。

## 3. API候補

プレフィックスは`/api`。以下は主要操作であり、実行中のAPIから`/openapi/v1.json`でルートと入力の定義を取得できる。

| メソッド / パス | 用途 |
| --- | --- |
| `GET /session` | 模擬ログイン状態・社内ロールの取得 |
| `POST /dev/session` | 開発環境限定の模擬ログイン |
| `GET, POST /customers` | 顧客参照・作成 |
| `GET, POST /orders` | 受注参照・作成 |
| `POST /orders/{id}/confirm` | 受注確定 |
| `POST /orders/{id}/cancel` | 未有効化受注の取消 |
| `POST /orders/{id}/tenant` | 未指定受注に同一顧客のテナントを紐付け |
| `GET, POST /tenants` | テナント参照・作成 |
| `POST /tenants/{id}/activate` | アクティベーション |
| `POST /tenants/{id}/administrators` | 管理者設定 |
| `POST /tenants/{id}/administrators/{adminId}/deactivate` | 管理者無効化 |
| `POST /tenants/{id}/suspend` | 停止 |
| `POST /tenants/{id}/resume` | 再開 |
| `GET /services` | カタログ・料金プラン参照 |
| `POST /services/{id}/price-plan-versions` | 料金プラン版の作成 |
| `POST /price-plan-versions/{id}/publish` | プラン版公開 |
| `POST /order-lines/{id}/activate` | 契約作成・サービス有効化 |
| `POST /subscriptions/{id}/price-changes` | 翌月以降の料金変更予約 |
| `POST /subscriptions/{id}/termination` | 翌月以降の終了予約 |
| `POST /dev/usage-batches` | 疑似利用実績生成 |
| `GET /tenants/{id}/usage?month=YYYY-MM` | 月次実績参照 |
| `GET /tenants/{id}/billing-preview?month=YYYY-MM` | 料金プレビュー |
| `POST /tenants/{id}/billing-periods/{month}/close` | 月次締め |
| `GET /tenants/{id}/invoices` | 確定請求一覧 |
| `GET /invoices/{id}` | 確定請求・明細参照 |
| `GET /audit-logs` | 監査参照 |

- 一覧にはページング・上限・安定したソートを設ける。
- 参照不能・不存在は404、未認証は401、権限不足は403、入力形式不正は400、状態・重複競合は409を基本とする。
- エラーはProblem Detailsを用い、業務エラーコード・説明・相関IDを返す。予期しない例外は500として記録し、成功扱いにしない。
- 冪等な再要求では既存結果を返す。疑似生成は`Idempotency-Key`必須。有効化は受注明細、締めはテナント・月を業務上の冪等キーにする。
- 単純な更新には更新版を渡し、競合は409で通知する。

## 4. 認証・デモ環境の境界

- 模擬ログインは開発環境限定。選択した社内ロールをサーバー側セッションで保持する。
- 通常APIは任意のリクエストヘッダーに書かれたロールを信頼しない。
- 模擬ログイン・疑似実績生成APIはDevelopment以外では登録せず、本番環境で模擬認証が有効なら起動を失敗させる。
- 初期版を外部公開しない。本番相当環境への配備前に外部IdP、通信・Cookie設定、CSRF対策などの設計を確定する。
- ローカルでもCookieセッションによる更新要求にはCSRF対策を行い、許可オリジンを固定する。
- 権限はサーバーのポリシーで検証する。UI非表示だけに依存しない。
- テナントIDと契約・管理者・実績の所属を必ず照合する。社内横断アクセスは許容するが、異なるテナントのデータを混在させない。
- 秘密値は環境変数等で渡し、サンプルはダミー値のみ。監査の変更前後データも必要な項目に限定する。

## 5. データ整合性と時刻

- [ドメインの不変条件](domain-model.md#4-不変条件)はアプリの検証とDB制約の両方で保護する。
- 受注明細ID、イベントID、請求のテナント・月などに一意制約を設ける。
- SQLiteの制約違反は適切な業務エラーへ変換する。外部キーは接続ごとに有効にする。
- 更新は共通ヘルパーで `BEGIN IMMEDIATE` 相当のトランザクションを開始し、書き込み権を得た後に前提を検証する。デモでは同時書き込みをDBファイル全体で直列化する。
- 時刻はサーバーで決定し、テストでは.NETの`TimeProvider`等で固定する。ブラウザ時刻で課金開始・締め可否を決定しない。
- 時刻は固定幅のUTC文字列、年月日と請求月はISO日付、確定金額は整数円で保存する。プラン定義のJSONはテキストで保存し、金額は.NETの`decimal`で読み取り、APIに返す単価は十進文字列にする。
- DBマイグレーションと架空seedは分離する。seedは開発用コマンドに限定し、既存DBを自動初期化しない。

## 6. 検証方針

| レベル | 対象 |
| --- | --- |
| React単体（Vitest + Testing Library） | 請求画面の月次締め操作の表示条件、競合時の再読み込み案内 |
| .NET単体（xUnit） | 料金計算の4方式、段階・ブロック・ユニーク集計、端数、JST月境界、無効料金 |
| SQLite / API統合（Playwright） | 権限・CSRF、冪等性、同時有効化・締め、監査ロールバック、制約 |
| ブラウザーE2E（Playwright） | 営業の顧客・受注から運用の開設・有効化まで、利用実績生成・再送・請求確定・再表示、画面スクロール |
| 形式仕様（Lean 4） | [業務モデル・不変条件・AC別シナリオ](formal-specification.md)、料金計算の実装適合。既存の統合テスト・E2Eを代替しない |

Reactの単体テストはAPIをモックし、操作フローはブラウザーE2Eで検証する。E2Eは開発DBを使わず、テストごとに独立したSQLiteファイルを使う。

環境スモークとアプリのビルド・テストコマンドは[開発手順](development.md#検証コマンド)に記載する。
