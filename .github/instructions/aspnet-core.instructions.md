---
applyTo: "src/api/**/*.cs,src/api/**/*.csproj,tests/api/**/*.cs,tests/api/**/*.csproj"
---

# C# / ASP.NET Core Minimal API

- `Program.cs` の `/api` グループと既存の業務別エンドポイントに追加する。入力・レスポンスの型とnull可否、HTTPステータス、OpenAPIのメタデータを揃える。公開契約を変更する場合はWebの型・呼び出しと関連テストも更新する。
- 業務APIの書き込みには既存の `Sales` / `Operations` / `Admin` ポリシーを適用し、対象リソースの所属と状態も確認する。サーバー側のCookieセッション、許可オリジン、CSRF検証を維持し、任意のヘッダーにあるロールは信頼しない。模擬ログイン・疑似実績はDevelopment限定のままにする。
- 想定内の入力・権限・状態エラーには既存の `Rule` と Problem Details を使い、業務エラーコードと相関IDを維持する。想定外の例外を成功や空の結果に置き換えない。
- 非同期I/Oでは利用できる箇所に `CancellationToken` を渡し、`Db` から開いた接続・トランザクションを `await using` で解放する。Dapperのパラメーターで値を渡し、更新・監査は同じトランザクションに含める。埋め込みSQLでも [SQLiteの指示](sqlite.instructions.md) のクエリ・整合性の規約を守る。
- 業務時刻は注入した `TimeProvider` と既存の `Clock` を使い、計算ロジックをHTTP・DBから独立させる。`dotnet build src/api` と対象の `dotnet test tests/api` を使い、権限・永続化・同時実行は一時SQLiteファイルを使う統合テストで検証する。

参考: [Minimal APIのレスポンス (.NET 10)](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/minimal-apis/responses?view=aspnetcore-10.0)、[Microsoft.Data.Sqliteのトランザクション](https://learn.microsoft.com/en-us/dotnet/standard/data/sqlite/transactions)
