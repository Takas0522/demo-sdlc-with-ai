---
applyTo: "src/api/Migrations/Sqlite/*.sql"
---

# SQLite / SQL

- スキーマ変更は適用済みのSQLを書き換えず、`src/api/Migrations/Sqlite` に連番のSQLを追加する。旧PostgreSQLのSQLやデータには触れない。
- 外部キー・一意制約・トリガーで所属、期間の非重複、確定履歴の不変性を保つ。UTCは固定幅のISO 8601文字列、日付は `yyyy-MM-dd`、期間は半開区間とする。確定金額は整数円で保存する。
- Dapperパラメーター名はSQLと大文字・小文字まで一致させる。更新は `Db.Tx` で書き込み権を得た後に前提を検証し、監査も同じトランザクションに含める。
- マイグレーション、制約、競合、ロールバックは隔離したSQLiteファイルで検証し、インメモリDBで代用しない。
