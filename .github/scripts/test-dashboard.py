import argparse
import json
import math
import os
from datetime import datetime
from html import escape
from pathlib import Path
from xml.etree import ElementTree


SUITES = {
    "web-unit": ("Web 単体 (Vitest)", "web-unit.xml"),
    "api-unit": ("API 単体 (xUnit)", "api-unit.trx"),
    "app-e2e": ("実アプリ E2E・API/DB 統合", "app-e2e.xml"),
    "smoke": ("環境スモーク", "smoke.xml"),
    "lean-spec": ("Lean 仕様・証明・シナリオ検査", "lean-spec.xml"),
    "lean-negative": ("Lean 破綻検出の負例検査", "lean-negative.xml"),
    "lean-conformance": ("Lean / C# 適合 (xUnit)", "lean-conformance.trx"),
}
GROUPS = {
    "app": ("web-unit", "api-unit", "app-e2e"),
    "smoke": ("smoke",),
    "formal": ("lean-spec", "lean-negative", "lean-conformance"),
}
OUTCOMES = {"success": "成功", "failure": "失敗", "skipped": "未実行", "cancelled": "中止"}
COUNTS = ("passed", "failed", "skipped")


def metrics(path):
    root = ElementTree.parse(path).getroot()
    if path.suffix == ".trx":
        counters = root.find("./{*}ResultSummary/{*}Counters")
        times = root.find("./{*}Times")
        if counters is None or times is None:
            raise ValueError("invalid TRX")
        duration = (
            datetime.fromisoformat(times.attrib["finish"]) - datetime.fromisoformat(times.attrib["start"])
        ).total_seconds()
        total, passed, skipped = (int(counters.attrib[key]) for key in ("total", "passed", "notExecuted"))
        failed = total - passed - skipped
    else:
        suites = root.findall("testsuite") if root.tag == "testsuites" else [root]
        if not suites or any(suite.tag != "testsuite" for suite in suites):
            raise ValueError("invalid JUnit")
        total = sum(int(suite.attrib["tests"]) for suite in suites)
        failures, errors, skipped = (
            sum(int(suite.get(key, "0")) for suite in suites) for key in ("failures", "errors", "skipped")
        )
        failed = failures + errors
        passed = total - failed - skipped
        duration = float(root.attrib["time"]) if "time" in root.attrib else sum(
            float(suite.get("time", "0")) for suite in suites
        )
    if min(passed, failed, skipped) < 0 or duration < 0 or not math.isfinite(duration):
        raise ValueError("invalid test metrics")
    return {"passed": passed, "failed": failed, "skipped": skipped, "duration": duration}


def collect(directory, group):
    results = {}
    for key, (_, filename) in SUITES.items():
        if key not in GROUPS[group]:
            continue
        outcome = os.environ.get(key.upper().replace("-", "_") + "_OUTCOME", "") or "skipped"
        result = {"outcome": outcome}
        if outcome in {"success", "failure"}:
            try:
                result.update(metrics(directory / filename))
            except (OSError, ElementTree.ParseError, KeyError, ValueError):
                print(f"::warning::{key}: test report missing or invalid; counts unavailable.")
        results[key] = result
    with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as output:
        print(f"tests={json.dumps(results, separators=(',', ':'))}", file=output)


def valid_counts(result):
    return isinstance(result, dict) and all(type(result.get(key)) is int and result[key] >= 0 for key in COUNTS)


def load_state(path):
    try:
        state = json.loads(path.read_text(encoding="utf-8"))
        if state.get("schema") != 1 or not isinstance(state.get("suites"), dict):
            raise ValueError("invalid state")
        return state
    except (OSError, ValueError, AttributeError):
        return {"schema": 1, "commit": None, "suites": {}}


def read_results():
    return (
        json.loads(os.environ["APP_TESTS"] or "{}")
        | json.loads(os.environ["SMOKE_TESTS"] or "{}")
        | json.loads(os.environ.get("FORMAL_TESTS") or "{}")
    )


def save_state(path):
    results = read_results()
    if any(not valid_counts(results.get(key)) or results[key].get("outcome") != "success" or results[key]["failed"]
           for key in SUITES):
        raise ValueError("all test suites must have successful, complete results")
    state = {
        "schema": 1,
        "commit": os.environ["GITHUB_SHA"],
        "suites": {key: {count: results[key][count] for count in COUNTS} for key in SUITES},
    }
    path.write_text(json.dumps(state, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")


def delta(current, previous):
    if current is None or previous is None:
        return '<span class="delta neutral">比較なし</span>'
    change = current - previous
    if change == 0:
        return '<span class="delta neutral">±0 件</span>'
    direction = "up" if change > 0 else "down"
    return f'<span class="delta {direction}">{"+" if change > 0 else "−"}{abs(change)} 件</span>'


def render(directory):
    results = read_results()
    baseline = load_state(Path(os.environ.get("BASELINE_FILE", ".github/test-results-state.json")))
    previous = baseline["suites"]
    current_complete = all(valid_counts(results.get(key)) for key in SUITES)
    previous_complete = all(valid_counts(previous.get(key)) for key in SUITES)
    summaries = []
    for label, key in (("総テスト・検査数", "total"), ("成功", "passed"), ("失敗", "failed"), ("スキップ", "skipped")):
        def total(data):
            return sum(sum(data[suite][count] for count in COUNTS) if key == "total" else data[suite][key]
                       for suite in SUITES)

        current_value = total(results) if current_complete else None
        previous_value = total(previous) if previous_complete else None
        summaries.append(
            f'<article class="metric"><span>{label}</span><strong>{current_value if current_value is not None else "—"}</strong>'
            f'<div>{delta(current_value, previous_value)} <small>前回比</small></div></article>'
        )

    rows = []
    for key, (title, _) in SUITES.items():
        result = results.get(key, {})
        prior = previous.get(key)
        outcome = OUTCOMES.get(result.get("outcome"), "不明")
        status_class = result.get("outcome") if result.get("outcome") in OUTCOMES else ""
        if valid_counts(result):
            current_total = sum(result[count] for count in COUNTS)
            cells = "".join(f'<td>{result[count]}</td>' for count in COUNTS)
            duration = f'{float(result["duration"]):.1f} 秒'
        else:
            current_total = None
            cells = "<td>—</td>" * len(COUNTS)
            duration = "—"
        previous_total = sum(prior[count] for count in COUNTS) if valid_counts(prior) else None
        data = (f' data-current="{current_total}"' if current_total is not None else "") + (
            f' data-previous="{previous_total}"' if previous_total is not None else ""
        )
        rows.append(
            f'<tr{data}><th scope="row">{title}</th><td><span class="status {status_class}">{outcome}</span></td>'
            f'<td>{previous_total if previous_total is not None else "—"}</td>'
            f'<td><b>{current_total if current_total is not None else "—"}</b></td>'
            f'<td>{delta(current_total, previous_total)}</td>{cells}<td>{duration}</td></tr>'
        )

    run_url = f'{os.environ["GITHUB_SERVER_URL"]}/{os.environ["GITHUB_REPOSITORY"]}/actions/runs/{os.environ["GITHUB_RUN_ID"]}'
    (directory / "ci-test-dashboard.html").write_text(f"""<!doctype html>
<html lang="ja">
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>Test pulse | CI テストダッシュボード</title>
<style>
  * {{ box-sizing: border-box; }}
  body {{ margin: 0; background: #f2f5fa; color: #17243b; font: 15px/1.5 system-ui, sans-serif; }}
  main {{ max-width: 1180px; margin: auto; padding: 38px 28px 56px; }}
  header {{ display: flex; flex-wrap: wrap; align-items: end; justify-content: space-between; gap: 20px; margin-bottom: 26px; }}
  .eyebrow {{ color: #4365bb; font-size: 12px; font-weight: 800; letter-spacing: .14em; }}
  h1 {{ font-size: clamp(26px, 4vw, 36px); letter-spacing: -.04em; margin: 5px 0; }}
  h2 {{ margin: 0; font-size: 19px; }}
  p {{ color: #65748b; margin: 5px 0; }}
  a {{ color: #315dc2; }}
  .link {{ background: white; border: 1px solid #dfe6f0; border-radius: 12px; padding: 10px 15px; font-weight: 700; text-decoration: none; }}
  .summary {{ display: grid; grid-template-columns: repeat(4, 1fr); gap: 14px; margin-bottom: 20px; }}
  .metric, .panel {{ background: white; border: 1px solid #e3eaf3; border-radius: 16px; box-shadow: 0 5px 22px #263e6810; }}
  .metric {{ padding: 20px; }}
  .metric > span, small {{ color: #6a7b94; font-weight: 600; }}
  .metric strong {{ display: block; font-size: 32px; line-height: 1.3; margin: 5px 0 10px; }}
  .metric small {{ font-size: 12px; }}
  .delta {{ display: inline-block; font-size: 12px; font-weight: 750; padding: 3px 8px; border-radius: 8px; white-space: nowrap; }}
  .delta.up {{ color: #2152b3; background: #eaf1ff; }}
  .delta.down {{ color: #a35318; background: #fff0e2; }}
  .delta.neutral {{ color: #68778c; background: #f0f3f7; }}
  .panel {{ padding: 24px; margin-bottom: 20px; }}
  .panel-head {{ display: flex; justify-content: space-between; align-items: start; gap: 16px; flex-wrap: wrap; }}
  .legend {{ display: flex; gap: 16px; font-size: 12px; color: #65748b; font-weight: 700; }}
  .swatch {{ display: inline-block; width: 10px; height: 10px; border-radius: 3px; margin-right: 5px; }}
  canvas {{ width: 100%; height: auto; margin: 18px 0 0; }}
  .results {{ overflow-x: auto; margin-top: 12px; }}
  table {{ width: 100%; border-collapse: collapse; text-align: left; }}
  th, td {{ border-bottom: 1px solid #eef2f7; padding: 14px 12px; white-space: nowrap; }}
  thead th {{ color: #77869b; font-size: 12px; }}
  tbody th {{ font-weight: 650; }}
  .status {{ color: #52657e; background: #f1f5f9; padding: 4px 8px; border-radius: 7px; font-size: 12px; font-weight: 700; }}
  .status.success {{ color: #16764a; background: #e7f7ee; }}
  .status.failure {{ color: #ad2935; background: #ffeaec; }}
  .status.skipped, .status.cancelled {{ color: #8a591e; background: #fff1df; }}
  .metadata {{ display: flex; flex-wrap: wrap; gap: 10px 26px; font-size: 12px; color: #75849a; }}
  code {{ overflow-wrap: anywhere; color: #435674; }}
  .note {{ font-size: 12px; margin-top: 14px; }}
  @media (max-width: 700px) {{ main {{ padding: 24px 16px; }} .summary {{ grid-template-columns: repeat(2, 1fr); }} .panel {{ padding: 18px; }} }}
</style>
<main>
  <header>
    <div><span class="eyebrow">CI / TEST INSIGHTS</span><h1>テストダッシュボード</h1><p>今回の実行結果と、mainでの前回成功時の比較</p></div>
    <a class="link" href="{escape(run_url, quote=True)}">Actions実行ログ ↗</a>
  </header>
  <section class="summary" aria-label="テスト結果のサマリー">{''.join(summaries)}</section>
  <section class="panel">
    <div class="panel-head"><div><h2>テスト・検査数の推移</h2><p>テスト群ごとの総件数を前回と比較</p></div>
      <div class="legend"><span><i class="swatch" style="background:#cbd5e6"></i>前回</span><span><i class="swatch" style="background:#426be8"></i>今回</span></div></div>
    <canvas width="1000" height="{len(SUITES) * 52 + 12}" aria-hidden="true" hidden></canvas>
  </section>
  <section class="panel">
    <div><h2>テスト結果の内訳</h2><p>件数の増減と実行状態</p></div>
    <div class="results"><table aria-label="テスト結果">
      <thead><tr><th scope="col">テスト</th><th scope="col">状態</th><th scope="col">前回</th><th scope="col">今回</th>
        <th scope="col">差分</th><th scope="col">成功</th><th scope="col">失敗</th><th scope="col">スキップ</th><th scope="col">所要時間</th></tr></thead>
      <tbody>{''.join(rows)}</tbody></table></div>
    <p class="note">— は結果データなし。未実行のテスト群と実行内のスキップは別です。増減は件数の差であり、品質や個別テストの追加・削除を示すものではありません。</p>
    <p class="note">Lean仕様欄はimport・ビルド・公理監査・生成ケース一致の4検査、負例欄は4つの破綻検出です。定理・宣言数ではありません。Lean / C#欄は生成した料金ケースを比較するxUnitテストで、API単体欄には重複計上しません。</p>
  </section>
  <div class="metadata">
    <span>PR: <code>{escape(os.environ["PR_HEAD_SHA"])}</code></span>
    <span>検証コミット: <code>{escape(os.environ["GITHUB_SHA"])}</code></span>
    <span>比較元: <code>{escape(str(baseline.get("commit") or "なし"))}</code></span>
  </div>
</main>
<script>
  const canvas = document.querySelector("canvas");
  const ctx = canvas.getContext("2d");
  const rows = [...document.querySelectorAll("tbody tr")].map(row => ({{
    label: row.querySelector("th").textContent,
    current: row.hasAttribute("data-current") ? Number(row.dataset.current) : null,
    previous: row.hasAttribute("data-previous") ? Number(row.dataset.previous) : null
  }}));
  const max = Math.max(0, ...rows.flatMap(row => [row.current || 0, row.previous || 0]));
  if (ctx && max > 0) {{
    ctx.font = "15px system-ui";
    rows.forEach((row, index) => {{
      const y = 8 + index * 52;
      ctx.fillStyle = "#354760";
      ctx.fillText(row.label, 0, y + 23, 235);
      [row.previous, row.current].forEach((count, status) => {{
        if (count === null) return;
        const width = count / max * 600;
        ctx.fillStyle = status === 0 ? "#cbd5e6" : "#426be8";
        ctx.fillRect(245, y + status * 17, width, 12);
        ctx.fillStyle = "#52657e";
        ctx.fillText(String(count), 252 + width, y + status * 17 + 11);
      }});
    }});
    canvas.hidden = false;
  }}
</script>
</html>
""", encoding="utf-8")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("command", choices=["collect", "render", "save-state"])
    parser.add_argument("group", choices=list(GROUPS), nargs="?")
    args = parser.parse_args()
    directory = Path(os.environ["RUNNER_TEMP"])
    if args.command == "collect":
        if not args.group:
            parser.error("collect requires a group")
        collect(directory, args.group)
    elif args.command == "render":
        render(directory)
    else:
        save_state(Path(".github/test-results-state.json"))
