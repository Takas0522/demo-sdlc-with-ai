---
applyTo: "src/web/**"
---

# React / TypeScript / Vite

- コンポーネントのレンダーを純粋に保ち、props・stateを直接変更しない。HooksはコンポーネントまたはカスタムHookのトップレベルで呼ぶ。表示用の派生値はレンダー中に計算し、Effectは外部との同期に、更新APIの呼び出しはイベントハンドラーに置く。
- TypeScriptの `strict` を維持する。API契約と `src/web/src/model.ts` の型を揃え、不確かな値は `unknown` から絞り込む。`any`、非nullアサーション、二重キャストでエラーを回避しない。
- `/api` へのアクセスは `src/web/src/api.ts` の `useData` / `useAction` などを使い、セッション・CSRF・相関ID・エラー処理を画面ごとに実装しない。読み込み・空・失敗を区別し、更新中の重複操作を防ぐ。409では最新状態を再読込できるようにし、更新を無条件に再送しない。
- `src/web/src/ui.tsx` の共通部品と `styles.css` のトークンを再利用する。日本語のラベル・エラー理由、キーボード操作、フォーカス表示、色以外で判別できる状態表示を保つ。請求額はAPIの結果を表示し、入力単価の十進文字列を浮動小数点で再計算しない。
- UIの分岐は隣接するVitest / Testing Libraryテストで、内部stateではなく利用者に見える結果を確認する。関連する `npm test --prefix src/web`、`npm run lint --prefix src/web`、`npm run build --prefix src/web` で検証する。ビルドには型チェックが含まれる。

参考: [Rules of React](https://react.dev/reference/rules)、[Effectが不要な場合](https://react.dev/learn/you-might-not-need-an-effect)、[TypeScriptの型の絞り込み](https://www.typescriptlang.org/docs/handbook/2/narrowing.html)
