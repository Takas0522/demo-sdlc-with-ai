# ドメイン・状態モデル

本書は[要件](requirements.md)と[課金仕様](billing.md)に対応する初期版のドメイン設計です。

## 1. 用語・エンティティ

| エンティティ | 責務・主な属性 |
| --- | --- |
| Customer | 契約主体。顧客コード、名称 |
| Tenant | 利用環境。顧客ID、テナントコード、表示名、状態 |
| TenantStateHistory | テナント状態の有効期間。テナントID、状態、開始・終了日時 |
| TenantAdministrator | 管理対象の顧客側管理者。テナントID、氏名、メール、有効フラグ |
| SalesOrder | 受注。顧客ID、対象テナントID（開設前は空）、状態、受注番号 |
| SalesOrderLine | 購入サービス。サービスID、料金プラン版ID、希望開始日 |
| Service | サービスカタログ。サービスコード、名称、計測メトリクス、提供可否 |
| PricePlanVersion | 公開後は不変の料金定義。サービスID、版、提供開始月、課金方式、基本月額、単価・単位・段階 |
| Subscription | テナントのサービス契約。受注明細ID、開始日時、終了予定日時、状態 |
| SubscriptionPriceAssignment | 契約に適用するプラン版と期間。契約ID、プラン版ID、適用開始・終了日時 |
| UsageEvent | 疑似利用イベント。契約ID、外部イベントID、発生日時、メトリクス、数量、疑似ユーザーID |
| UsageGenerationBatch | 生成要求。冪等キー、seed、条件、要求内容ハッシュ、生成結果 |
| BillingPeriod | テナント・請求月の締め状態。テナントID、年月、状態 |
| Invoice | 確定請求。テナントID、年月、税抜計、税、税込計、確定日時 |
| InvoiceLine | 確定明細。契約ID、プラン版、サービス名、課金単位、集計数量、段階別数量・単価、金額のスナップショット |
| AuditLog | 操作者、操作、対象、日時、変更前後、相関ID |

- 識別子はUUID、画面で扱う顧客・テナント・受注・サービスのコードは別途一意とする。
- 日時はUTCで保存し、業務月・日付の解釈にAsia/Tokyoを用いる。
- 金額・段階・単位の定義は[課金仕様](billing.md)に従う。

## 2. 関連

```mermaid
erDiagram
    Customer ||--o{ Tenant : owns
    Tenant ||--|{ TenantStateHistory : tracks
    Customer ||--o{ SalesOrder : places
    Tenant o|--o{ SalesOrder : targets
    SalesOrder ||--|{ SalesOrderLine : contains
    Tenant ||--o{ TenantAdministrator : has
    Service ||--o{ PricePlanVersion : defines
    Service ||--o{ SalesOrderLine : ordered
    PricePlanVersion ||--o{ SalesOrderLine : selected
    SalesOrderLine ||--o| Subscription : fulfills
    Tenant ||--o{ Subscription : enables
    Subscription ||--|{ SubscriptionPriceAssignment : priced
    PricePlanVersion ||--o{ SubscriptionPriceAssignment : applies
    Subscription ||--o{ UsageEvent : meters
    UsageGenerationBatch ||--o{ UsageEvent : generates
    Tenant ||--o{ BillingPeriod : closes
    BillingPeriod ||--o| Invoice : finalizes
    Invoice ||--o{ InvoiceLine : contains
    Subscription ||--o{ InvoiceLine : billed
```

ER図は業務上の関連を示す。たとえば受注明細が1件以上あることは、受注確定時に検証する。請求明細が0件の請求も許容する。

## 3. 状態遷移

### テナント

| 現在 | 操作 | 次 | 条件 |
| --- | --- | --- | --- |
| Provisioned（作成済み） | アクティベーション | Active | 顧客と必須情報がある |
| Active | 停止 | Suspended | 停止理由を必須にする |
| Suspended | 再開 | Active | 有効な管理者が1人以上いる |

アクティベーション後、管理者未設定のActive状態は許容する。ただしサービスは有効化できない。「管理者設定待ち」は派生表示であり、テナントの別状態にはしない。

管理者設定はActiveまたはSuspendedで許可し、Provisionedでは拒否する。管理者なしで停止した場合も、停止中に管理者を設定してから再開できる。

### 受注

| 現在 | 操作・イベント | 次 | 条件 |
| --- | --- | --- | --- |
| Draft | 確定 | Confirmed | 明細1件以上、公開済みプラン版、必須項目が正しい |
| Draft | 取消 | Cancelled | 取消理由を必須にする |
| Confirmed | 取消 | Cancelled | 全明細が未有効化。取消理由を必須にする |
| Confirmed | 全明細の有効化完了 | Fulfilled | すべての明細に契約が存在する |

確定後は明細・顧客を変更しない。テナント未指定の場合だけ同一顧客のテナントを紐付けられる。紐付け済みテナントの変更は不可。希望開始日は予定であり、実際の有効化より前から課金しない。

### サービス契約

| 現在 | 操作・イベント | 次 | 条件 |
| --- | --- | --- | --- |
| 未作成 | 有効化 | Active | 確定受注明細、Activeテナント、有効管理者、重複契約なし |
| Active | 終了予約 | Active | 翌月以降の月初を終了予定日時に設定 |
| Active | 終了予定到来 | Ended | 有効期間の終端に達した |

- 終了予約後も終了予定日時まではActive。予約取消は初期版では扱わない。
- 将来の料金変更予約がある場合、その適用日時以前を終了日時にはできない。期間外となる料金予約を黙って削除しない。
- 終了予定日時を上限とする判定を全APIで行い、バッチが未実行でも終了後の利用を許可しない。
- テナント停止は契約状態を変えない。利用可否は「テナントActiveかつ契約有効期間内」で判断する。
- 契約終了後の再契約は新しい受注・契約で扱う。過去契約を書き換えない。

### 請求月

```text
Open -- 月終了後の締め成功 --> Closed
```

締め失敗時はトランザクションをロールバックしてOpenを維持する。プレビューは保存済み請求ではなく、その時点の計算結果。Closedの請求・実績は変更しない。

## 4. 不変条件

1. 受注の顧客と対象テナントの顧客は一致する。
2. 1受注内で同じサービスを重複選択できない。
3. 同一テナント・同一サービスの契約有効期間は重複しない。
4. 1受注明細から作れる契約は1つ。取消済み受注からは作れない。
5. サービス有効化は希望開始日以降に手動実行する。過去への開始日時指定は不可。
6. 公開済み料金プラン版は編集・削除不可。新しい版を追加する。
7. 契約ごとの料金適用期間は重複せず、有効期間に空白がない。契約開始月に選択した版を適用できなければ有効化を拒否する。
8. 有効化後は管理者を最低1人維持する。契約有効期間中は、停止中でも最後の管理者を無効化できない。
9. 利用イベントは契約とメトリクスが一致し、数量が正で、発生日時が契約有効期間内にある。テナント停止期間中の発生も不可。
10. 同じ外部イベントIDは契約内で一意。同一内容の再送は既存結果を返し、内容違いは競合として拒否する。
11. 締め済み月には新しい利用イベントを登録できない。未締め月への遅延登録は発生時点の状態で検証する。
12. テナント・月のBillingPeriodとInvoiceはそれぞれ最大1件。契約をまたいだ重複請求を防ぐ。

## 5. 履歴と同時実行

- 停止・再開履歴の業務日時は監査ログの自由記述だけに依存せず、利用可否を判定できる状態履歴として保存する。
- 状態履歴は作成時から現在まで空白・重複なしの半開区間で保持し、状態変更のサーバー日時で前の区間を閉じる。過去への状態変更は不可。
- 状態更新には楽観的同時実行制御を使い、古い画面からの上書きは409として再読込を促す。
- 有効化・停止・管理者無効化は対象テナントを基点に排他し、前提確認と更新を同一トランザクションで行う。
- 契約期間の非重複はPostgreSQLの範囲型・排他制約を第一候補とし、アプリの事前チェックだけに頼らない。
- 請求月に影響する実績・契約・料金変更と締めは、共通のテナント・請求月ロックを取得する。
- ロック順は「テナント → 請求月（年月昇順）→ 契約」に統一する。ロック取得後に状態・締め済みかを再検証する。
- 複数レコードにまたがる更新と監査ログは同一トランザクションで確定する。
