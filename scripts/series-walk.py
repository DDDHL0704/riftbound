"""Run the existing SeriesWalk CLI on disjoint ranges, and account for every seed."""
import html
import json
import os
from pathlib import Path
import subprocess
import sys

MODES = {'rules single': ['rules', 'single'], 'rules series': ['rules', 'series'],
         'rules sealed': ['rules', 'sealed'], 'rules draft': ['rules', 'draft'],
         'battlefields': ['battlefields'], 'pairs': ['pairs'], 'prompts': ['prompts'], 'resume': ['resume']}
OUTPUT = Path('var/series-walk')


def ranges(first, count, shards):
    if first < 0 or count < 1 or first + count > 2147483647 or not 1 <= shards <= 5:
        raise ValueError('需要非负的起始种子、正数场次和 1–5 个分片，范围不能超出 Int32')
    shards = min(count, shards)
    return [range(first + count * i // shards, first + count * (i + 1) // shards) for i in range(shards)]


def workflow_runs(workflow, query):
    api = f"repos/{os.environ['GITHUB_REPOSITORY']}/actions/workflows/{workflow}/runs"
    payload = subprocess.check_output(['gh', 'api', f'{api}?{query}&per_page=100'])
    return json.loads(payload)['workflow_runs']


def active_l2_prs():
    for status in ('in_progress', 'queued', 'waiting', 'pending', 'requested'):
        for run in workflow_runs('backend-l2.yml', f'event=pull_request&status={status}'):
            yield run['head_repository']['id'], run['head_branch']


def check_capacity(shards, current_id, running_ids, l2_prs):
    # The plan step itself is already in progress. Pending walks use no runners.
    others = set(running_ids) - {current_id}
    if len(others) >= 2:
        sys.exit('::error::已有 2 批或以上走局正在运行，请等其中一批结束后再试。')
    if others and shards > 4:
        sys.exit('::error::已有 1 批走局正在运行，第二批最多 4 个分片。请选择 1–4 个分片或等前一批结束。')
    active = set()
    for pr in l2_prs:
        active.add(pr)
        if len(active) >= 2:
            sys.exit('::error::至少两个 PR 正在运行或排队等待 L2，请等到只剩一个或没有时再试。')


def summarize(mode, seeds, lines, unseen=None):
    seen, problems = set(), []
    for line in lines:
        tag, _, rest = line.strip().partition(' ')
        if (mode.startswith('rules ') or mode in ('prompts', 'resume')) and tag in ('DONE', 'STOP'):
            row, end = json.JSONDecoder().raw_decode(rest)
            seed = row['seed']
            if row['failures']:
                problems.append(f"{seed} {row['failures']} " + ' / '.join(row['examples'][:2]))
            if signals := (row.get('limited') or {}).get('signals'):
                problems.append(f"{seed} 提示不符 {len(signals)} 项 " + ' / '.join(signals[:2]))
            if tag == 'STOP':
                problems.append(f'{seed} 中断{rest[end:]}')
            elif unseen:
                unseen.difference_update(row['seenCards'])
        elif mode == 'pairs' and tag in ('DIFF', 'PAIR'):
            seed, _, detail = rest.partition(' ')
            if tag == 'DIFF':
                problems.append(rest)
                continue
            if int(detail.split()[2]):
                problems.append(f"{seed} 配对差异 {detail.split()[2]} 项")
        elif mode == 'battlefields' and tag in ('PASS', 'FAIL'):
            seed = rest.split()[0]
            if tag == 'FAIL':
                problems.append(rest)
        else:
            continue
        seed = int(seed)
        if seed in seen or seed not in seeds:
            problems.append(f'{seed} 重复或超出分片范围')
        seen.add(seed)
    # Also catch an empty or truncated artifact when the runner died partway through.
    expected = seeds.start
    for seed in sorted(s for s in seen if s in seeds) + [seeds.stop]:
        if seed > expected:
            problems.append(f'{expected}–{seed - 1} 缺少结果')
        expected = seed + 1
    return problems


def preferred_cards(mode, text):
    cards = text.replace(',', ' ').replace('、', ' ').split()
    if cards and mode not in ('rules single', 'rules sealed', 'rules draft'):
        raise ValueError('此模式不支持优先牌号')
    return list(dict.fromkeys(cards))


def main(action):
    mode = os.environ['WALK_MODE']
    args = MODES[mode]
    shards = int(os.environ['SHARDS'])
    parts = ranges(int(os.environ['FIRST_SEED']), int(os.environ['SEED_COUNT']), shards)
    cards = preferred_cards(mode, os.environ.get('PREFERRED_CARDS', ''))
    if action == 'plan':
        if mode in ('pairs', 'rules sealed', 'rules draft') and f'"{args[-1]}"' not in Path('tools/SeriesWalk/Program.cs').read_text():
            sys.exit(f'当前分支的 SeriesWalk 尚未接入 {mode}，请选择包含该模式的分支。')
        running = workflow_runs('series-walk.yml', 'status=in_progress')
        check_capacity(shards, int(os.environ['GITHUB_RUN_ID']), (run['id'] for run in running), active_l2_prs())
        with open(os.environ['GITHUB_OUTPUT'], 'a') as out:
            print('shards=' + json.dumps(list(range(len(parts)))), file=out)
    elif action == 'run':
        index = int(os.environ['SHARD'])
        seeds = parts[index]
        OUTPUT.mkdir(parents=True, exist_ok=True)
        command = ['dotnet', 'tools/SeriesWalk/bin/Release/net10.0/SeriesWalk.dll',
                   *args, str(seeds.start), str(len(seeds))]
        if cards:
            path = OUTPUT / 'preferred.txt'
            path.write_text('\n'.join(cards) + '\n', encoding='utf-8')
            command.append(str(path))
        with (OUTPUT / f'{index}.log').open('wb') as log:
            return subprocess.run(command, stdout=log, stderr=subprocess.STDOUT).returncode
    elif action == 'summary':
        problems = []
        unseen = set(cards)
        for i, seeds in enumerate(parts):
            path = OUTPUT / f'{i}.log'
            try:
                problems.extend(summarize(mode, seeds, path.read_text().splitlines() if path.exists() else [], unseen))
            except (ValueError, IndexError, KeyError) as error:
                problems.append(f'{seeds.start}–{seeds.stop - 1} 输出不完整，请检查分片 {i} 附件 ({error})')
        with open(os.environ['GITHUB_STEP_SUMMARY'], 'a') as out:
            print(f'## {mode} · {parts[0].start}–{parts[-1].stop - 1} · {len(parts)} 个分片', file=out)
            print('完整输出见 walk-output 附件，保留 3 天。', file=out)
            if cards:
                print(f'已完成对局公开出现的优先牌号 {len(cards) - len(unseen)}/{len(cards)}。', file=out)
                if unseen:
                    print('未出现的牌号可用于下一批。<pre>' + html.escape(','.join(sorted(unseen))) + '</pre>', file=out)
            print('<pre>' + html.escape('\n'.join(problems) or '全部种子完成，未报告不符。') + '</pre>', file=out)
        return int(bool(problems))
    else:
        raise ValueError(action)


if __name__ == '__main__':
    sys.exit(main(sys.argv[1]))
