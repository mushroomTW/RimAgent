"""RimAgent benchmark 備份、統計與比較。

  python benchmark.py backup <run_id> <備份資料夾>   從 run_test_cycle 的隔離存檔複製 RimAgent/ 與 Player.log
  python benchmark.py report <備份資料夾>            每輪總結、各題結果、各工具失敗率、每次工具失敗的內容與下一步，同時寫成 report.md
  python benchmark.py compare <備份資料夾> ...       多份備份並排比較；題組雜湊不同時警告
  python benchmark.py dashboard <備份根資料夾>       掃描底下所有備份，依 modVersion 畫成 <備份根資料夾>/dashboard.html
"""

import contextlib
import io
import json
import os
import shutil
import statistics
import sys
from collections import Counter, defaultdict

SAVEDATA_ROOT = os.path.join(os.environ.get("LOCALAPPDATA", ""), "RimWorldModCli", "test-savedata")
# 錯誤後面常接補充提示，截太短會看不到模型實際讀到的線索。
RESULT_CHARS = 500


def read_jsonl(path):
    with open(path, encoding="utf-8") as f:
        return [json.loads(line) for line in f if line.strip()]


def find_rimagent_folder(backup):
    for candidate in (os.path.join(backup, "isolated", "RimAgent"), os.path.join(backup, "RimAgent"), backup):
        if os.path.isfile(os.path.join(candidate, "Benchmark.jsonl")):
            return candidate
    return None


def rimagent_folder(backup):
    return find_rimagent_folder(backup) or sys.exit(f"找不到 Benchmark.jsonl：{backup}")


def load(backup):
    folder = rimagent_folder(backup)
    rows = read_jsonl(os.path.join(folder, "Benchmark.jsonl"))
    index_path = os.path.join(folder, "runs", "index.jsonl")
    index = read_jsonl(index_path) if os.path.isfile(index_path) else []
    summaries = [r for r in rows if r.get("note") == "summary"]
    tasks = [r for r in rows if "task" in r]
    # 在玩家存檔跑時 index 前面有之前的運行紀錄；run 是開跑時的 UTC yyyyMMddHHmmss（Benchmark.cs RunId）。
    runs = [s["run"] for s in summaries if s.get("run")]
    if runs:
        start = min(runs)
        index = [e for e in index if e.get("ts", "").replace("-", "").replace("T", "").replace(":", "")[:14] >= start]
    # 題目依序執行，重試的題目佔 attempts 個運行紀錄。佈置失敗、送出前出錯的題目沒有紀錄，所以用指令比對；
    # 運行紀錄的 text 超過長度會截斷加「…」。舊備份沒有 instruction 欄位，只能按順序配對。
    cursor = 0
    for task in tasks:
        attempts = 0 if task.get("detail", "").startswith("setup: ") else task.get("attempts", 1)
        instruction = task.get("instruction")
        files = []
        while len(files) < attempts and cursor < len(index):
            text = index[cursor].get("text", "").rstrip("…")
            if instruction is not None and not (text and instruction.startswith(text)):
                break
            files.append(os.path.join(folder, "runs", index[cursor]["file"]))
            cursor += 1
        task["runFiles"] = files
    return summaries, tasks


def tool_events(run_file):
    if not os.path.isfile(run_file):
        return []
    return [e for e in read_jsonl(run_file) if e.get("t") == "tool" and "agent" not in e]


def failures(tasks):
    for task in tasks:
        for run_file in task["runFiles"]:
            events = tool_events(run_file)
            for i, e in enumerate(events):
                if e.get("ok") is False:
                    following = events[i + 1] if i + 1 < len(events) else None
                    yield task, run_file, e, following


def short(text, limit=RESULT_CHARS):
    text = str(text).replace("\n", " ")
    return text if len(text) <= limit else text[:limit] + "…"


def _print_task_summary(tasks):
    by_task = defaultdict(list)
    for t in tasks:
        by_task[(t["tier"], t["task"])].append(t)
    print("\n## 各題（多輪合計）")
    print("| 題目 | 通過 | 無效 | 平均工具 | 工具失敗 | 平均秒數 | 失敗說明 |")
    print("|---|---|---|---|---|---|---|")
    for (tier, task), runs in by_task.items():
        valid = [r for r in runs if not r["invalid"]]
        passed = sum(1 for r in valid if r["ok"])
        details = "; ".join(sorted({r["detail"] for r in runs if not r["ok"] and r["detail"]}))
        print(f"| {tier}/{task} | {passed}/{len(valid)} | {len(runs) - len(valid)} | "
              f"{statistics.mean(r['tools'] for r in runs):.1f} | {sum(r['toolFailures'] for r in runs)} | "
              f"{statistics.mean(r['seconds'] for r in runs):.0f} | {short(details, 80)} |")


def _print_tool_stats(tasks):
    calls, fails = Counter(), Counter()
    for t in tasks:
        for run_file in t["runFiles"]:
            for e in tool_events(run_file):
                calls[e["tool"]] += 1
                if e.get("ok") is False:
                    fails[e["tool"]] += 1
    print("\n## 各工具")
    print("| 工具 | 呼叫 | 失敗 | 失敗率 |")
    print("|---|---|---|---|")
    for tool, n in sorted(calls.items(), key=lambda p: (-fails[p[0]], -p[1])):
        print(f"| {tool} | {n} | {fails[tool]} | {fails[tool] / n:.0%} |")


def _format_next_step(following):
    if following is None:
        return "（題目結束）"
    status = "ok" if following.get("ok") else "FAIL"
    return f"{following['tool']} {status}"


def report(backup):
    summaries, tasks = load(backup)
    print(f"# {backup}")
    for s in summaries:
        print(f"- run {s['run']} {s['model']} {s['reasoning']} tier={s['tier']} taskSet={s['taskSet']}: "
              f"{s['passed']}/{s['total']} invalid={s['invalid']} tools={s['toolCalls']} failed={s['toolFailures']} "
              f"inPerPass={s.get('inPerPass')} secondsPerPass={s.get('secondsPerPass')} seed={s.get('seed')}")
    _print_task_summary(tasks)
    _print_tool_stats(tasks)
    print("\n## 每次工具失敗")
    for task, run_file, e, following in failures(tasks):
        after = _format_next_step(following)
        print(f"- {task['task']} `{e['tool']}` {short(json.dumps(e.get('args', {}), ensure_ascii=False), 120)}\n"
              f"  → {short(e.get('result', ''))}\n  下一步：{after}（{os.path.basename(run_file)}）")


def _collect_task_keys(data):
    all_tasks = []
    for _, tasks in data.values():
        for t in tasks:
            key = (t["tier"], t["task"])
            if key not in all_tasks:
                all_tasks.append(key)
    return all_tasks


def _task_counts_for_key(backups, data, key):
    counts = []
    for b in backups:
        runs = [t for t in data[b][1] if (t["tier"], t["task"]) == key and not t["invalid"]]
        counts.append((sum(1 for r in runs if r["ok"]), len(runs)))
    return counts


def _print_compare_tasks(backups, data, names):
    all_tasks = _collect_task_keys(data)
    print("\n| 題目 | " + " | ".join(names) + " |")
    print("|---|" + "---|" * len(names))
    for key in all_tasks:
        counts = _task_counts_for_key(backups, data, key)
        rates = {p / n for p, n in counts if n}
        if len(rates) > 1 or any(p < n for p, n in counts):
            print(f"| {key[0]}/{key[1]} | " + " | ".join(f"{p}/{n}" if n else "-" for p, n in counts) + " |")
    print("\n（只列出各份結果不同或沒有全過的題目）")


def _format_pass_rate(summaries):
    p, t = sum(s["passed"] for s in summaries), sum(s["total"] for s in summaries)
    return f"{p}/{t} ({p / t:.1%})" if t else "-"


def _format_fail_rate(summaries):
    c, f = sum(s["toolCalls"] for s in summaries), sum(s["toolFailures"] for s in summaries)
    return f"{f}/{c} ({f / c:.1%})" if c else "-"


def _format_per_pass(key, summaries):
    values = [s[key] for s in summaries if s.get(key) is not None]
    return f"{statistics.mean(values):,.1f}" if values else "-"


def compare(backups):
    data = {b: load(b) for b in backups}
    task_sets = {s["taskSet"] for summaries, _ in data.values() for s in summaries}
    if len(task_sets) > 1:
        print(f"警告：題組雜湊不同 {sorted(task_sets)}，只比較共同題目，整體通過率不能直接比。\n")
    names = [os.path.basename(os.path.normpath(b)) for b in backups]
    print("| 指標 | " + " | ".join(names) + " |")
    print("|---|" + "---|" * len(names))

    def metric(label, fn):
        print(f"| {label} | " + " | ".join(fn(data[b][0]) for b in backups) + " |")

    metric("輪數", lambda s: str(len(s)))
    metric("模型", lambda s: ", ".join(sorted({x["model"] for x in s})))
    metric("通過", _format_pass_rate)
    metric("工具失敗", _format_fail_rate)
    metric("inPerPass", lambda s: _format_per_pass("inPerPass", s))
    metric("secondsPerPass", lambda s: _format_per_pass("secondsPerPass", s))
    _print_compare_tasks(backups, data, names)


def _dashboard_task(task):
    tool_stats = defaultdict(lambda: [0, 0])
    for run_file in task["runFiles"]:
        for e in tool_events(run_file):
            tool_stats[e["tool"]][0] += 1
            if e.get("ok") is False:
                tool_stats[e["tool"]][1] += 1
    return {"tier": task["tier"], "p": int(task["ok"] and not task["invalid"]), "v": int(not task["invalid"]),
            "inv": int(task["invalid"]), "tools": task.get("tools", 0), "fails": task.get("toolFailures", 0),
            "sec": task.get("seconds", 0), "in": task.get("in", 0), "toolStats": dict(tool_stats)}


def _arm(row, default_reasoning):
    # 比較模式（survey、skills）在同一份備份裡交替跑兩組設定，每一行都帶自己那組的欄位（Benchmark.cs 寫入 surveyTool、skillsHidden）。
    return row.get("reasoning") or default_reasoning, row.get("surveyTool"), bool(row.get("skillsHidden"))


def _arm_variant(survey_tool, skills_hidden):
    parts = ([f"survey:{survey_tool}"] if survey_tool else []) + (["無技能"] if skills_hidden else [])
    return " · ".join(parts)


def _merge_task_rows(tasks):
    merged = {}
    for task in tasks:
        row = _dashboard_task(task)
        key = f"{task['tier']}/{task['task']}"
        if key not in merged:
            merged[key] = row
            continue
        target = merged[key]
        for field in ("p", "v", "inv", "tools", "fails", "sec", "in"):
            target[field] += row[field]
        for tool, (calls, fails) in row["toolStats"].items():
            stats = target["toolStats"].setdefault(tool, [0, 0])
            stats[0] += calls
            stats[1] += fails
    return merged


def _dashboard_backup(path):
    summaries, tasks = load(path)
    if not summaries:
        return []
    default_reasoning = summaries[0]["reasoning"]
    arms = list(dict.fromkeys(_arm(s, default_reasoning) for s in summaries))
    entries = []
    for arm in arms:
        arm_summaries = [s for s in summaries if _arm(s, default_reasoning) == arm]
        first = arm_summaries[0]
        entries.append({"name": os.path.basename(os.path.normpath(path)), "run": first["run"],
                        "modVersion": first.get("modVersion") or "?", "model": first["model"], "reasoning": arm[0],
                        "variant": _arm_variant(arm[1], arm[2]), "taskSet": first["taskSet"], "rounds": len(arm_summaries),
                        "tasks": _merge_task_rows(t for t in tasks if _arm(t, default_reasoning) == arm)})
    return entries


def dashboard(root):
    backups, skipped = [], []
    for name in sorted(os.listdir(root)):
        path = os.path.join(root, name)
        if not os.path.isdir(path):
            continue
        if find_rimagent_folder(path) is None:
            skipped.append(f"{name}（沒有 Benchmark.jsonl）")
            continue
        entries = _dashboard_backup(path)
        if not entries:
            skipped.append(f"{name}（沒有 summary，可能中途停止）")
        backups.extend(entries)
    # JSON 裡的 < 只會出現在字串中，換成 < 讓 HTML 剖析器不會在 <script> 內切換狀態（如 <!--、</script>）。
    data = json.dumps({"backups": backups, "skipped": skipped}, ensure_ascii=False).replace("<", "\\u003c")
    with open(os.path.join(os.path.dirname(os.path.abspath(__file__)), "dashboard.html"), encoding="utf-8") as f:
        html = f.read().replace("__BENCHMARK_DATA__", data)
    out = os.path.join(root, "dashboard.html")
    with open(out, "w", encoding="utf-8") as f:
        f.write(html)
    print(os.path.abspath(out))


def backup(run_id, dest):
    source = os.path.join(SAVEDATA_ROOT, run_id)
    if not os.path.isdir(source):
        sys.exit(f"找不到隔離存檔：{source}")
    os.makedirs(dest, exist_ok=True)
    shutil.copytree(os.path.join(source, "RimAgent"), os.path.join(dest, "isolated", "RimAgent"), dirs_exist_ok=True)
    log = os.path.join(source, "Player.log")
    if os.path.isfile(log):
        shutil.copy2(log, os.path.join(dest, "isolated", "Player.log"))
    print(os.path.abspath(dest))


if __name__ == "__main__":
    if len(sys.argv) >= 3 and sys.argv[1] == "report":
        buffer = io.StringIO()
        with contextlib.redirect_stdout(buffer):
            report(sys.argv[2])
        with open(os.path.join(sys.argv[2], "report.md"), "w", encoding="utf-8") as f:
            f.write(buffer.getvalue())
        print(buffer.getvalue(), end="")
    elif len(sys.argv) >= 3 and sys.argv[1] == "compare":
        compare(sys.argv[2:])
    elif len(sys.argv) == 3 and sys.argv[1] == "dashboard":
        dashboard(sys.argv[2])
    elif len(sys.argv) == 4 and sys.argv[1] == "backup":
        backup(sys.argv[2], sys.argv[3])
    else:
        sys.exit(__doc__)
