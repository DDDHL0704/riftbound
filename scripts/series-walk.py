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


def check_capacity():
    api = 'repos/' + os.environ['GITHUB_REPOSITORY'] + '/actions/workflows/backend-l2.yml/runs'
    active = set()
    for status in ('in_progress', 'queued', 'waiting', 'pending', 'requested'):
        payload = subprocess.check_output(['gh', 'api', f'{api}?event=pull_request&status={status}&per_page=100'])
        for run in json.loads(payload)['workflow_runs']:
            active.add((run['head_repository']['id'], run['head_branch']))
        if len(active) >= 2:
            sys.exit('至少两个 PR 正在运行或排队等待 L2，本次不启动走局。')


def summarize(mode, seeds, lines):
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


def main(action):
    mode = os.environ['WALK_MODE']
    args = MODES[mode]
    parts = ranges(*(int(os.environ[k]) for k in ('FIRST_SEED', 'SEED_COUNT', 'SHARDS')))
    if action == 'plan':
        if mode in ('pairs', 'rules sealed', 'rules draft') and f'"{args[-1]}"' not in Path('tools/SeriesWalk/Program.cs').read_text():
            sys.exit(f'当前分支的 SeriesWalk 尚未接入 {mode}，请选择包含该模式的分支。')
        check_capacity()
        with open(os.environ['GITHUB_OUTPUT'], 'a') as out:
            print('shards=' + json.dumps(list(range(len(parts)))), file=out)
    elif action == 'run':
        index = int(os.environ['SHARD'])
        seeds = parts[index]
        OUTPUT.mkdir(parents=True, exist_ok=True)
        command = ['dotnet', 'tools/SeriesWalk/bin/Release/net10.0/SeriesWalk.dll',
                   *args, str(seeds.start), str(len(seeds))]
        with (OUTPUT / f'{index}.log').open('wb') as log:
            return subprocess.run(command, stdout=log, stderr=subprocess.STDOUT).returncode
    elif action == 'summary':
        problems = []
        for i, seeds in enumerate(parts):
            path = OUTPUT / f'{i}.log'
            try:
                problems.extend(summarize(mode, seeds, path.read_text().splitlines() if path.exists() else []))
            except (ValueError, IndexError, KeyError) as error:
                problems.append(f'{seeds.start}–{seeds.stop - 1} 输出不完整，请检查分片 {i} 附件 ({error})')
        with open(os.environ['GITHUB_STEP_SUMMARY'], 'a') as out:
            print(f'## {mode} · {parts[0].start}–{parts[-1].stop - 1} · {len(parts)} 个分片', file=out)
            print('完整输出见 walk-output 附件，保留 3 天。', file=out)
            print('<pre>' + html.escape('\n'.join(problems) or '全部种子完成，未报告不符。') + '</pre>', file=out)
        return int(bool(problems))
    else:
        raise ValueError(action)


if __name__ == '__main__':
    sys.exit(main(sys.argv[1]))
