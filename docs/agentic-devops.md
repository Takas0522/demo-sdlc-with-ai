# AIエージェント開発のボトルネックと導入計画

調査日: 2026年12月15日。製品情報は更新されるため、導入時にリンク先の最新情報・契約・権限を再確認する。特にプレビューの可否と課金は変わり得る。

## 1. 目的と現状

AIが実装する速度だけではなく、**要求を受けてから、安全に変更を利用できるまで**の全体を改善する。DORAの2025年調査は、AIを既存の組織的な強みや弱みを増幅するものと位置付けている。[出典 1](#出典)

このデモでは、従来の小さい変更・継続的インテグレーション・自動テスト・段階的リリースなどに、エージェントによる実装・レビュー・障害調査を組み合わせる。エージェント数の増加や生成行数だけを成功とせず、待ち時間、品質、変更の流量、コストを一緒に見る。

### 調査時に確認できた状態

- リポジトリは**非公開**、既定ブランチは`main`。IssuesとリポジトリのProjects機能は有効。
- 調査時点ではアプリ・CI・Issueテンプレート・Copilot向け指示・デプロイ環境は未作成だった。現在のリポジトリ内の整備状況と未設定項目は[導入状況](#7-導入状況と次回からの運用)を参照する。GitHub側の設定や提案は実施済みとは限らない。
- GitHubプラン、Copilotライセンス、権限、請求方式、リポジトリ・組織ポリシー、セキュリティ製品の契約は未確認。非公開リポジトリでも利用できると決めつけない。
- 本デモはDev Containerなどのローカル実行を想定し、Azureなどの本番環境へのデプロイは対象外。以下のproduction関連施策・指標は一般的な調査資料であり、本デモの導入対象ではない。[開発環境](development.md)を参照。

## 2. ボトルネックと施策の対応

| ボトルネック / 現象 | 従来のDevOps施策 | GitHub / Copilotの組み合わせ | 検証する指標 |
| --- | --- | --- | --- |
| 要件不足で手戻り | 小さな縦割り、受入条件、依存関係明示、Readyの定義 | Issues・Projects・Issueテンプレート、Copilotで仕様と境界条件を下書き | 着手後の仕様差戻し率、着手待ち時間 |
| エージェントが前提を誤解・環境構築に失敗 | リポジトリ内の仕様・再現可能な環境、短いフィードバック | カスタム指示、再利用可能な手順、Actions実行環境のセットアップ、Copilot in the cloud | セットアップ成功率、実作業開始までの時間、再実行回数 |
| 複数エージェントが同じ箇所を変更 | 変更を小さく分け、依存を先に処理、インターフェースを共有 | Issuesの依存関係・Projects、独立ブランチ、Agent Mergeの競合修正 | 競合率、競合解消時間、同時進行数 |
| PRが大量に発生しレビュー待ちが増加 | レビュー時間の確保、変更量制限、リスク別レビュー、WIP制限 | PRテンプレート、CODEOWNERS、Copilot code review、PR要約 | 初回レビュー待ち、承認までの時間、PR滞留 |
| CIが遅い・不安定 | テストピラミッド、並列化、キャッシュ、選択実行、flake修正 | Actionsのジョブ並列化・キャッシュ・concurrency、実行結果とログ、Copilotによる失敗調査 | キュー時間、CI所要時間、失敗率、flake率 |
| マージ前の再実行・競合が増える | 継続的統合、小さなバッチ、ベースとの差を短時間に保つ | Rulesets、必要に応じmerge queue、Agent Merge | レビュー完了→マージ時間、queue待ち、再実行回数 |
| リリース待ちや失敗時の影響が大きい | デプロイと公開の分離、段階的公開、ロールバック、DBの後方互換 | Actions、Environments、承認ルール、OIDC、feature flag（別途実装・運用が必要） | デプロイ頻度、変更リードタイム、失敗率、復旧時間 |
| AIへのアクセス・操作のリスク | 最小権限、秘密情報保護、サプライチェーン検査、監査 | Copilotポリシー、Rulesets、Actions権限、secret scanning、CodeQL、Dependabot | ガードレールの適用率、検知から解消まで、例外件数 |
| 自動化のコスト・効果が不明 | ベースライン測定、仮説検証、費用対効果 | Actions利用量、Copilot使用量・請求、PR履歴、DORA指標 | 完了変更あたりの費用、リードタイムと品質の変化 |

「GitHubの機能を有効にする」だけでは改善しない。たとえばmerge queueは多数のPRが同じブランチへ入る場合に有効だが、少数のPRではキューと再検証が逆に待ち時間を増やし得る。[出典 7](#出典)

## 3. 導入する機能・設定候補

優先度は **P0: 初期に必要**、**P1: 実装・並列化に合わせて導入**、**P2: 実測または配備先決定後に検討**。可否未確認の項目は有効化の前に管理者が確認する。個人所有リポジトリでは組織・Enterprise専用のポリシーやダッシュボードを前提にしない。

### 3.1 要件・作業分割・エージェント環境

| 優先 | 設定場所 / 対象 | 設定・運用案 | 前提・注意 |
| --- | --- | --- | --- |
| P0 | Repository → Issues、Projects | 仕様リンク・受入条件・非対象・依存・検証方法を持つIssue。1 Issueをレビュー可能な縦割りにする | Issues有効を確認済み。Projectの実体・権限は未確認 |
| P0 | リポジトリ: `.github/ISSUE_TEMPLATE/`、PRテンプレート | 受入条件、変更範囲、実行した検証、課金・権限・DB変更の影響を記載する | テンプレートは補助。人とCIが内容を確認 |
| P0 | リポジトリ: `.github/copilot-instructions.md` | 日本語の仕様参照、React/.NET/SQLite、検証、課金・権限の不変条件を簡潔に定義 | 指示は保証ではなく、テスト・保護ルールと併用 |
| P1 | リポジトリ: `.github/instructions/*.instructions.md` | 対象パス別にUI、API、DB、課金の規約を記述 | 利用するクライアントでの対応を確認 |
| P1 | リポジトリ: `.github/workflows/copilot-setup-steps.yml` | Actionsベースのエージェント環境にNode、.NET、依存関係を準備し、セットアップ自体をテストする | **cloud sandboxには適用されない**。Cloud側では一時SQLiteファイルを個別に初期化する |
| P1 | Copilot設定 / リポジトリ設定 | Copilot in the cloudを許可し、Issueからの委任、利用可能モデル、リポジトリのアクセス・ネットワークを確認 | 有料プラン・適用ポリシー・書込み権限などが必要。利用条件は環境別に確認 |
| P2 | `.github/agents/`・`.github/skills/`・MCP設定 | 課金仕様レビューなど、繰返し発生し価値が確認できた作業から限定導入 | MCPはデータ送信先・ツール権限・承認を確認し、秘密情報を不要に渡さない |

実行環境の選択は重要。GitHub Actionsベースのセッションはリポジトリ固有のセットアップ・ネットワーク・self-hosted runnerを使える。一方、cloud sandboxは対応クライアント間の継続や複数リポジトリでの作業に向くが、Actions固有のsetup stepsやself-hosted runnerは使えない。Agent Mergeの修正はActionsベースの環境で実行される。[出典 2・3・6](#出典)

エージェントの並列数は、作業領域やAPI契約が独立しているものに限定する。たとえば料金計算の純粋ロジックと画面の静的な枠組みは、合意済みの入出力契約を先に用意すれば並行できる。同じマイグレーションや同じ状態遷移の変更は直列化する。

### 3.2 CI・レビュー・マージ

| 優先 | 設定場所 / 対象 | 設定・運用案 | 前提・注意 |
| --- | --- | --- | --- |
| P0 | Repository → Settings → Actions | Actionsを有効化し、許可Actions・最小`GITHUB_TOKEN`権限・fork実行の承認方針を定める | 個人所有・組織で管理可能な設定が異なる |
| P0 | `.github/workflows/` | PRごとに型チェック・lint・.NET単体・SQLite統合・必要なUI/E2Eを実行し、失敗をPRへ表示 | DB制約は実際のSQLiteファイルで確認する |
| P0 | Settings → Rules → Rulesets、またはBranches | `main`への直接push制限、PR、必要なCI、レビューを設定。bypassは最小限 | 非公開リポジトリではプラン・権限を確認。レビュー必須化は独立レビュー可能な協力者が必要 |
| P1 | `.github/CODEOWNERS`と保護ルール | 課金・権限・DBの担当者レビューを要求 | CODEOWNERSを置くだけでは強制されない。対象者のアクセス・人数を確認 |
| P1 | Copilot code review | PRに自動または手動でレビュー依頼。指摘・根拠・テストは人が判断する | プラン・ポリシー・料金を確認。人による承認や必須CIの代替にしない |
| P1 | Actions | Web、API単体、DB統合を独立ジョブとして並列化。lockfileをキーに依存キャッシュ | PRと`main`を区別してconcurrencyで古いPR実行のみ取消。デプロイ・締めなどの途中取消を避ける |
| P1 | Copilot in the cloud / PRの**Watch and fix** | Agent MergeでCI失敗・マージ競合の修正を個別に試す | 有料Copilot、cloud利用とリポジトリの**Enable automations**が必要。fork・stacked PRは対象外。変更は人が再確認 |
| P2 | Rulesets / merge queue | マージ競合・再実行が実際に支配的になったら試行 | 対応プラン要確認。必須Actionsを`pull_request`に加え`merge_group`でも起動しないとqueueが進まない |
| P2 | Repository settings / PR | 条件を満たしたPRのauto-mergeを必要に応じて使う | Agent Mergeとは別機能。承認・必須チェックは省略しない |

必須チェックのワークフロー全体をパスフィルターでスキップすると、チェックが保留のままになり得る。必須の集約チェックは常に実行し、内部ジョブの選択・失敗・意図したスキップを明示して、未実行を成功扱いしない。対象テストの選択条件は、依存関係や共通コード変更を含めて検証する。E2EをPR必須から外す場合は、何をどこで担保するかを合意する。[出典 7・8](#出典)

`main`を短期間で統合可能に保つ運用を目指すが、完成していない機能を無条件に公開しない。品質ゲートを弱める代わりに、変更分割と環境・CIの高速化を優先する。

### 3.3 セキュリティ・リリース・コスト

| 優先 | 設定場所 / 対象 | 設定・運用案 | 前提・注意 |
| --- | --- | --- | --- |
| P0 | リポジトリ / Actions設定 | 架空データのみ、機密値をコミットしない、権限はjob単位で必要最小限。外部からの未信頼コードに秘密値を渡さない | CIログ・artifact・キャッシュにも秘密値や実データを入れない |
| P0 | Settings → Code security | Dependabot alerts・security updates等の利用可否を確認し、依存関係更新を小さくPR化 | 機能ごとに可否・料金が異なる |
| P1 | Settings → Code security | CodeQL/code scanning、dependency review、secret scanning・push protectionを評価・設定 | **非公開**リポジトリでは該当のGitHub Code Security / Secret Protection等の契約を要する機能がある。未契約なら承認済み代替検査を別途選び、同等性を検証 |
| P1 | Copilot・Actionsの請求設定 | 利用プランと課金方式を確認し、使用量・予算・超過時停止と担当者を決める | AI利用とActions実行の費用を別に追う。個人と組織では設定・課金先が異なる |
| P1 | Agentsポリシー / Agentic Workflows | Issueの実装着手前に不足情報・検証案を提案させる小規模な試行 | 決定的なビルド・テストは通常Actionsに残す。CI失敗時のAutofixはAgent Mergeの別デモで扱う |
| P2 | Settings → Environments / Actions | 配備先決定後、staging/productionを分離。対象ブランチ・承認・秘密値・OIDCを設計 | 非公開のFreeではenvironment自体に制限。Pro/Teamでもrequired reviewers等は公開リポジトリのみ。利用不可なら権限で制限した手動リリース等の代替を設計 |
| P2 | アプリ・運用基盤 | feature flagをデフォルトOFFで導入、段階的公開、監視、ロールバック手順 | GitHub標準機能だけでフラグ評価やトラフィック制御が完成するわけではない。DBはexpand/contract等で旧新バージョンを両立 |

単独開発者しかいない状態では「独立した人による承認」は実現しない。保護ルールを迂回したまま承認済みと扱わず、協力者を追加するか、人の独立承認を未達リスクとして明記する。2026年12月16日にユーザーが承認した[単独デモ例外](formal-specification.md#単独デモ用の本人確認)は、所有者本人の明示確認と必須承認0件で進めるものであり、独立承認ではない。ビルド・テスト要件は維持する。

費用管理では、古いpremium requestsの説明を現行の全プランにそのまま適用しない。組織・Enterpriseの従量課金ではAI creditsを使い、Business / Enterpriseの追加利用は既定で有効と案内されている。個人プランや一部の旧契約では条件が異なるため、実際の請求画面と契約を確認してから予算・超過時停止を設定する。Agent MergeのAI利用は、それを有効にした人に請求される。[出典 6・13・16](#出典)

GitHub Agentic Workflowsは2026年6月にpublic previewが告知された。Markdownの指示と設定をコンパイルしたActionsワークフローとして実行し、既定の読取り中心の権限と宣言したsafe outputs等で操作を制御する。導入時は現在の提供状況・制限を再確認する。従来のActionsと違い、同じ入力でもAI出力が変動し得るため、品質ゲートの判定そのものには使わない。[出典 4・5](#出典)

## 4. 最新機能を使った実演候補

各シナリオは、対象機能が利用可能で、試行の範囲・費用を承認した場合に行う。着手前チェックはリポジトリ内に定義し、GitHub上での試行は別途行う。

### A. 仕様から並列実装・レビューまで

1. 人が課金仕様のレビューを完了し、独立した小さなIssueを2件用意する。例: Flowの料金計算とテナント画面の一覧。
2. 人が受入条件と変更対象を明示し、Copilotへ別々のブランチで委任する。依存する契約変更は先にマージする。
3. Actionsで単体・DB・UIの必要なテストを実行し、Copilot code reviewで指摘を得る。
4. 人が根拠・差分・テストを確認し、必要な修正を依頼してPRを承認する。
5. 各PRの待ち時間と手戻りを記録し、並列化によってレビュー待ちが増えていないか確認する。

### B. CI失敗からの復旧

1. 隔離したデモ用ブランチでテストが失敗する変更を一時的に作り、PRのActions失敗を発生させる。本流に既知の不具合は入れない。
2. 対応環境ではAgent Mergeの**Fix failed Actions workflows**を選ぶか、Copilotに原因調査を依頼する。
3. 提案がテストの無効化や期待値の安易な変更ではなく、仕様を満たすことを人が確認する。
4. 必須チェック再実行・独立レビュー後に判断し、原因と所要時間を記録する。

### C. マージ競合・待ち行列

同一ブランチから独立した小PRを用意し、競合を起こした際に手動解決とAgent Mergeを比較する。queueは高頻度マージの待ちが測定された場合だけ別途評価する。競合修正後は課金・DB・権限の意味を人が確認する。

### D. リリースと安全な復旧

配備先が決まった後に、保護されたデモ環境へ同じビルド成果物を配備し、フラグOFF→限定ON→OFFを試す。DB移行は旧版との互換性を確認し、アプリのロールバックとデータ復旧を別々に手順化する。利用できない承認機能は実現済みと説明しない。

### E. Agentic Workflowによる着手前チェック

1. [ワークフロー定義](../.github/workflows/issue-readiness.md)と[生成済みのロックファイル](../.github/workflows/issue-readiness.lock.yml)を既定ブランチに反映する。個人所有リポジトリでは利用条件・費用を確認し、Copilot推論用に `COPILOT_GITHUB_TOKEN` をActionsシークレットに設定する。[公式の認証手順](https://github.github.com/gh-aw/reference/auth/#copilot_github_token)に従い、トークンはソースに保存しない。
2. 実装着手前の開いているIssueに、リポジトリの書込み権限を持つ担当者が `/issue-readiness` を新規コメントとして投稿する。Agentic WorkflowはIssueと仕様を読み、起点Issueにだけ提案コメントを最大1件書く。Issueの編集・担当や状態変更・実装は行わない。
3. 人が関連AC、未決事項、受入条件、検証案を確認し、合意した内容をIssue本文に反映してから実装を委任する。CI失敗時のAutofixは[Bの復旧デモ](#b-ci失敗からの復旧)に分ける。

定義を変更した場合は、生成ファイルを手で編集せず `gh aw compile issue-readiness --strict` で再生成する（初回は v1.4.8）。試行時は、受入条件の一部が不足した小さなデモIssueで、提案が不足を指摘し、自動で実装に進まないことを確認する。

## 5. 測定設計

### 5.1 ベースラインと比較

- 先に従来フローのベースラインを取り、その後に1施策ずつ導入する。可能なら難易度・領域・担当者を揃えたタスクを交互に実施する。
- 人のみとAI支援で、受入条件、テスト、レビュー強度、実行環境を揃える。AIありでチェックを減らさない。
- 小規模デモの数件だけでは統計的な因果関係を主張せず、事例・中央値・個々の観察値を併記する。手戻りと失敗も記録する。
- 例として計測対象は「IssueがReadyになってからstagingに反映されるまで」。配備環境がない間は「マージまで」を**代替指標**とし、productionへのDORA指標として扱わない。
- 計測値で個人を順位付けしない。AI利用率、生成行数、PR数だけを個人の生産性としない。

### 5.2 指標・定義・取得先

| 指標 | 定義・分母 | 取得元 / 頻度 |
| --- | --- | --- |
| Issue着手待ち | Readyに入ってから初回着手までの経過時間。中央値とp90 | Projectの状態変更履歴。週次 |
| エージェント開始・完了時間 | 委任から実作業開始、開始から完了まで。失敗・中断も別計上 | セッション履歴・Actionsログ。試行ごと |
| 初回レビュー待ち | PRをレビュー可能にしてから人の最初のレビューまで。Draft期間を含めない | PRイベント・レビュー履歴。週次 |
| PRリードタイム | Ready for reviewからマージまで。差戻しと再レビューの時間を含む | PRイベント。週次 |
| CIキュー / 実行 | job作成から開始、開始から完了まで。中央値とp90、取消は別計上 | Actions job履歴。週次 |
| flake率 | 同一コミット・同一テストを、修正なしに再実行して失敗→成功した件数 / 失敗した対象実行件数 | CI再実行の記録。定期確認。外部サービス障害は分類 |
| 競合率 / マージ待ち | 対象PRのうち競合した割合、最終承認・必須チェック充足からマージまでの時間 | PR履歴・キュー記録。週次 |
| 差戻し率 | 人の初回レビュー後に仕様違反を修正したPR数 / レビュー済みPR数 | PRレビュー・ラベル。週次。単なる表記指摘は含めない |
| 変更リードタイム | productionに入った変更について、コミットからproductionデプロイまで | デプロイ記録とコミットSHAの対応。production導入後 |
| デプロイ頻度 | productionへのデプロイ数 / 期間 | デプロイ記録。production導入後 |
| 変更失敗率 | 即時の介入が必要なproductionデプロイ数 / productionデプロイ総数 | インシデントとデプロイ記録。production導入後 |
| 失敗デプロイ復旧時間 | productionで失敗を検知してからサービスを回復するまでの時間 | インシデント記録。production導入後 |
| デプロイ手戻り率 | productionインシデントに伴う計画外デプロイ数 / productionデプロイ総数 | インシデント・デプロイ記録。production導入後 |
| コスト / 完了変更 | 観測期間の対象実験に帰属するAI・Actions・外部実行費用 / 同期間の完了変更数 | 請求・使用量と実験記録。共有費用の按分方法を明記 |

DORAの現行ガイドは上記のデリバリー性能指標を5つ定義している。[出典 9](#出典) PR時間やstagingは有益な先行・代替指標だが、productionの測定値と混同しない。

Copilotの使用量ダッシュボード・APIは組織/Enterprise向けのものが中心であり、この個人所有リポジトリで使えると仮定しない。利用不能ならPR・Actions履歴と手動の実験記録を使う。ダッシュボードで示される相関は因果関係の証明ではなく、クライアントやテレメトリー設定によって計測範囲も異なる。[出典 10](#出典)

### 5.3 最初の改善仮説

以下は**測定開始後にチームで決める目標のたたき台**であり、現状値や効果の実績ではない。

| 仮説 | 試す施策 | 成功の見方 | 悪化を防ぐ条件 |
| --- | --- | --- | --- |
| 環境準備が委任時間を支配する | setup stepsと再現可能な依存復元 | 初回準備失敗率と作業開始までの中央値が低下 | 同じテストと依存バージョンを維持 |
| 速い実装でレビューが詰まる | 小PR・WIP制限・Copilotの事前レビュー | 人の初回レビュー待ちと差戻し率が低下 | 人の承認と失敗系テストを省略しない |
| CI待ちが長い | 計測後に独立ジョブ並列化とキャッシュ | CIキュー＋実行時間の中央値・p90が低下 | 必須テスト数・信頼性を落とさず、コストも記録 |
| 競合がマージを遅らせる | 作業分割、必要ならqueueとAgent Merge | 競合解消時間・承認後待ちが低下 | 意味的な競合と再実行結果を人が確認 |

## 6. 導入順序と確認チェックリスト

### Phase 0: 利用条件・仕様の確認

- [ ] 課金仕様の[D-01〜D-08](requirements.md#8-レビューで確定する事項)を合意する。
- [ ] リポジトリの管理者、利用するGitHubプラン、Copilotプラン、請求主体、許容予算を確認する。
- [ ] 非公開リポジトリでRulesets・レビュー必須・Code Security・Secret Protection・Environments・Agent Mergeをそれぞれ利用できるか確認する。
- [ ] 独立レビュー担当、秘密情報・外部MCPの扱い、データ持出し・モデル利用ポリシーを決める。
- [ ] デモ環境と配備先、計測担当者、ベースライン期間を決める。未決定ならproductionデプロイを前提としない。

### Phase 1: 基礎ガードレールと計測

- [ ] Issue・PRテンプレート、リポジトリ指示、担当者とレビュー運用をPRで作成・検証する。
- [ ] Actionsで再現可能なビルド・テストを実行し、対象ブランチの保護と必須チェックを設定する。
- [ ] コスト・PR・CI履歴を記録し、AI支援前のベースラインを取る。
- [ ] 変更例を投入して、失敗したチェック・権限不足・無承認のPRが通らないことを確認する。

### Phase 2: エージェント・並列化

- [ ] Copilot利用ポリシー・ライセンスとActionsベース環境のセットアップを確認する。
- [ ] 小さい独立Issueを委任し、セッション・PR・CI・人のレビューを追跡する。
- [ ] CI並列化・キャッシュ・Agent Mergeを個別に試し、測定値と品質を比較する。
- [ ] 依存するタスクや同一DB変更は競合を避け、並列化の対象から外す。

### Phase 3: マージ・リリースの最適化

- [ ] 競合やマージ待ちが実測上の制約ならmerge queueを試す。`merge_group`と必須チェックを検証する。
- [ ] 対象環境の分離・認可・承認・ロールバック・監視を準備してからデプロイを自動化する。
- [ ] 必要性と安全性を確認した限定タスクのみAgentic Workflowsで自動化する。
- [ ] 導入前後の流量・品質・待ち時間・費用を振り返り、効果がない施策は元に戻す。

## 7. 導入状況と次回からの運用

リポジトリ内の定義とGitHub側で有効な設定は別物である。以下の定義をデフォルトブランチに反映し、利用条件と実行結果を確認してから、次回の追加カスタマイズに適用する。今回の基盤整備には遡及しない。

| 区分 | 対象 | 状態・次の操作 |
| --- | --- | --- |
| リポジトリ内構成 | Issue・PRテンプレート、Copilot Instructions / Skills | `.github/` に定義。[使い分け](#開発用-instructions-と-skills)を参照 |
| リポジトリ内構成 | Actionsの環境スモーク、アプリの検証、Copilot setup steps | 環境スモークとアプリのE2Eは別ジョブ・コマンド。GitHub上の実行・対象セッションへの適用は反映後に確認する |
| リポジトリ内構成 | Issueの着手前チェック | [手動起動のAgentic Workflow](#e-agentic-workflowによる着手前チェック)を定義済み。認証設定・GitHub上の試行は未実施 |
| GitHub側で確認後に設定 | Actions許可、Rulesetsまたはブランチ保護、必須チェック、レビュー、Dependabot等 | 管理者・権限・プラン・費用・組織ポリシーを確認する。定義を置いただけでは有効にならない |
| アプリ実装 | React/.NETのビルド・lint・単体、SQLiteを使うアプリE2E | [開発手順](development.md#検証コマンド)を参照。実行していない検証を成功扱いしない |
| リポジトリ内構成 | サービス固有のCopilot Review Instructions / Skill | `.github/` に定義。PR headで手動レビューを試し、指摘の精度を確認する |
| GitHub側で確認後に設定 | Copilot code reviewの有効化・自動レビュー、CODEOWNERS、Agent Merge、merge queue、追加のAgentic Workflows、外部MCP | 利用条件・コスト・権限とレビュー体制を確認し、必要なものだけ別途導入する |
| 初期デモ対象外 | 本番認証・配備、決済・会計連携、実サービス提供 | 既存の要件に従い実施しない |

### 開発用 Instructions と Skills

[リポジトリ共通の指示](../.github/copilot-instructions.md)には全変更で守るルールを置く。[パス別 Instructions](../.github/instructions/)には React / TypeScript、ASP.NET Core、SQLite、Playwright の規約を置き、`applyTo` の対象ファイルを扱うときに適用する。[クライアント別の対応表](https://docs.github.com/en/copilot/reference/custom-instructions-support)を確認し、自動適用されない環境では対象の指示ファイルを明示して参照する。Copilotアプリでは [`.github/github-app.yml`](../.github/github-app.yml) が共通指示を案内する。アプリが設定の確認を求めた場合は内容をレビューして承認する。

反復する作業手順は [Agent Skills仕様](https://agentskills.io/specification) に沿い、`description` に利用条件を記述する。対応クライアントでは依頼に応じて読み込まれる。明示的に使う場合は、たとえば次のように依頼する。

| Skill | 依頼例 |
| --- | --- |
| [`saas-billing-change`](../.github/skills/saas-billing-change/SKILL.md) | 「`/saas-billing-change` を使い、段階課金の境界値と締め済み明細への影響を確認して」 |
| [`saas-tenant-lifecycle`](../.github/skills/saas-tenant-lifecycle/SKILL.md) | 「`/saas-tenant-lifecycle` を使い、サービス有効化の前提と再送時の契約件数を確認して」 |
| [`saas-e2e-validation`](../.github/skills/saas-e2e-validation/SKILL.md) | 「`/saas-e2e-validation` を使い、月次締めのPlaywright失敗を切り分けて」 |
| [`code-review`](../.github/skills/code-review/SKILL.md) | 「`/code-review` を使い、このPRの変更を関連ACと課金・テナント不変条件に照らしてレビューして」 |

設定を変更するときは、Instructionsの対象パスと対象外パス、Skillsのメタデータと参照先、検証コマンドを確認する。対応クライアントでは新しいセッションで、対象ファイルの指示が使われ、上のような依頼で対応するSkillが読み込まれることを確認する。業務ルールと検証手順の正本は `docs/` とし、詳細を設定ファイルに重複して持たせない。

### 次回の作業手順

1. 人がIssueに仕様リンク、受入条件、対象外、依存、検証方法、未決事項を記入する。課金・権限などの未承認事項は合意するまで実装上の前提にしない。
2. 共有インターフェースと依存関係を先に確定する。Fleetなどによる並列作業は独立したIssue・変更範囲に限定し、同じDBマイグレーションや状態遷移、共通ファイルの編集は直列に統合する。利用できない場合は通常のIssue・ブランチ作業で進める。
3. PRに変更理由、検証結果、仕様・課金・権限・DBへの影響と未実施事項を記載する。Actionsの結果と差分を確認し、失敗や未実行を成功扱いにしない。
4. 人がレビューし、利用可能な保護ルールと必須チェックを満たしてからマージする。独立レビュアーがいない場合は未達リスクとして明記し、迂回したまま独立承認済みと扱わない。
5. PR・CIの待ち時間、失敗・差戻し、利用費用を記録する。GitHubの利用量機能を使えない場合はPR/Actions履歴と手動記録で代替する。利用環境・費用が確認できない自動化は有効化しない。

### GitHub管理者による確認

- リポジトリ管理者、GitHub/Copilotの契約、Actions許可、請求主体・予算、データ持出しと外部連携のポリシーを確認する。
- PR上のActions成功・失敗を実際に確認してから、利用可能なRulesetsまたはブランチ保護に対象ブランチ・レビュー・必須チェックを設定する。失敗や未承認がマージを阻止することも検証する。利用できなければ手動確認と未達リスクを記録する。
- ActionsベースのCopilot setupはデフォルトブランチ反映後に手動実行と実セッションログで確認する。cloud sandboxやローカルFleetには適用されない。セットアップが失敗してもエージェントは不完全な環境で開始し得るため、ログを確認する。
- Dependabot等のセキュリティ機能とCODEOWNERSは契約・権限・担当者を確認する。未設定や利用できない機能は代替策とともに記録する。

## 出典

以下はいずれも2026年12月15日に確認した一次情報。製品ページは更新される。

1. [DORA: State of AI-assisted Software Development 2025](https://dora.dev/research/2025/dora-report/) — AIと組織システム。
2. [GitHub Docs: Copilot on GitHub.com and GitHub Mobile](https://docs.github.com/en/copilot/concepts/copilot-surfaces/copilot-on-github) — cloud sandboxとActionsベースの違い、利用条件。
3. [GitHub Docs: Copilot customization cheat sheet](https://docs.github.com/en/copilot/reference/customization-cheat-sheet) — 指示・カスタムエージェント・skills・MCPとクライアント別対応。
4. [GitHub Changelog: GitHub Agentic Workflows public preview（2026-06-11）](https://github.blog/changelog/2026-06-11-github-agentic-workflows-is-now-in-public-preview/) — プレビュー告知。
5. [GitHub Docs: GitHub Agentic Workflows](https://docs.github.com/en/copilot/concepts/agent-capabilities/agent-powered-workflows-and-operations/about-github-agentic-workflows) — 実行方式、safe outputs、要件、コスト。
6. [GitHub Docs: Agent Merge](https://docs.github.com/en/copilot/how-tos/copilot-on-github/use-copilot-agents/watch-and-fix-pull-requests) — 前提、対象外、Actions環境、auto-mergeとの違い。
7. [GitHub Docs: Managing a merge queue](https://docs.github.com/en/repositories/configuring-branches-and-merges-in-your-repository/configuring-pull-request-merges/managing-a-merge-queue) — queueの適用場面と`merge_group`。
8. [GitHub Docs: Troubleshooting required status checks](https://docs.github.com/en/pull-requests/collaborating-with-pull-requests/collaborating-on-repositories-with-code-quality-features/troubleshooting-required-status-checks) — スキップされた必須チェックの注意点。
9. [DORA: Software delivery performance metrics](https://dora.dev/guides/dora-metrics/) — 現行5指標の定義。
10. [GitHub Docs: Copilot usage metrics](https://docs.github.com/en/copilot/concepts/billing-and-usage/copilot-usage-metrics/copilot-metrics) — メトリクスの種類・対象・制限。
11. [GitHub Docs: Deployments and environments](https://docs.github.com/en/actions/reference/workflows-and-actions/deployments-and-environments) — 非公開リポジトリの承認等の利用条件。
12. [GitHub Docs: About GitHub Advanced Security](https://docs.github.com/en/get-started/learning-about-github/about-github-advanced-security) — Code Security / Secret Protectionと非公開リポジトリ。
13. [GitHub Docs: Copilot billing and usage](https://docs.github.com/en/copilot/concepts/billing-and-usage) — 現行課金体系と個人・組織別の情報。
14. [GitHub Docs: Configure the development environment for agents on GitHub Actions](https://docs.github.com/en/copilot/how-tos/copilot-on-github/customize-copilot/customize-cloud-agent/customize-the-agent-environment) — setup stepsの適用範囲。
15. [GitHub Docs: Governance controls for Copilot](https://docs.github.com/en/enterprise-cloud@latest/copilot/concepts/enterprise/governance-controls) — ポリシー・予算・Rulesets・監査の関係。
16. [GitHub Docs: Usage-based billing for organizations and enterprises](https://docs.github.com/en/copilot/concepts/billing-and-usage/organizations-and-enterprises/billing) — AI credits、追加利用、予算。
