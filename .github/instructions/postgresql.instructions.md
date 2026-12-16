---
applyTo: "src/api/Migrations/*.sql,src/api/Demo*.sql"
---

# PostgreSQL / SQL

- PostgreSQL 16を対象にする。既存DBのスキーマ変更は適用済みSQLを書き換えず、`src/api/Migrations` に次の連番のSQLを追加する。マイグレーションと架空seedを分離し、既存データや確定履歴を削除して整合性を合わせない。
- 共有スキーマでは、対象テナントまたは契約をキーに結合・更新範囲を明示する。DBでも外部キー、一意制約、チェック制約、範囲の排他制約などで不変条件を守る。日時はUTCの `timestamptz`、有効期間は半開区間 `[開始, 終了)`、小数の単価は `numeric` を保つ。
- 監査が必要な操作は、その書き込みと監査を同一トランザクションに含める。旧PostgreSQL構成で競合する操作のロック順は、テナント → 請求月を昇順 → 契約。ロック取得後に前提と締め状態を再確認する。アプリの事前チェックだけで整合性を保証しない。
- 一覧や集計は対象範囲を絞り、既存インデックスと安定した並び順を確認する。索引や高負荷のクエリを変更する場合は、隔離した検証DBと代表データで実行計画を確認する。
- マイグレーション変更は空DBへの適用と旧版データを保持したDBからの適用を、隔離したPostgreSQLで確認する。関連する制約の拒否・ロールバック・並行操作も検証し、インメモリDBで代用しない。

参考: [PostgreSQL 16の範囲型と排他制約](https://www.postgresql.org/docs/16/rangetypes.html#RANGETYPES-CONSTRAINT)、[明示的ロック](https://www.postgresql.org/docs/16/explicit-locking.html)
