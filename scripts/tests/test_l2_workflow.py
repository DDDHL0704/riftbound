import itertools
import json
import os
import re
from pathlib import Path
import subprocess
import tempfile
import textwrap
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[2]


class DailyWorkflowTests(unittest.TestCase):
    def test_rule_builds_and_consumers_isolate_the_pinned_sdk_from_runner_rollforward(self):
        # setup-dotnet's default shared directory can contain a newer SDK that
        # global.json's latestFeature selects despite installing the requested one.
        self.assertEqual('latestFeature', json.loads((ROOT / 'global.json').read_text())['sdk']['rollForward'])
        for filename, jobs, install_dir in [
                ('backend-l2.yml', ('prepare', 'rule_suite'), 'riftbound-l2-dotnet'),
                ('native-desktop.yml', ('rule_prepare', 'rule_shards'), 'riftbound-rule-dotnet')]:
            text = (ROOT / '.github/workflows' / filename).read_text()
            blocks = dict(re.findall(r'^  ([a-z0-9_]+):\n(.*?)(?=^  [a-z0-9_]+:\n|\Z)',
                                     text.split('jobs:\n', 1)[1], re.M | re.S))
            for job in jobs:
                setup = blocks[job].split('      - uses: actions/setup-dotnet@', 1)[1].split('\n      - ', 1)[0]
                with self.subTest(workflow=filename, job=job):
                    self.assertIn('DOTNET_INSTALL_DIR: ${{ runner.temp }}/' + install_dir, setup)
                    if job == 'rule_suite':
                        self.assertNotIn('8.0.x', setup)
                        self.assertIn("if: steps.runner_sdk.outputs.matches != 'true'", setup)
                        check = blocks[job].split('      - uses: actions/setup-dotnet@', 1)[0]
                        self.assertIn('BUILD_SDK: ${{ needs.prepare.outputs.sdk }}', check)
                        self.assertIn('if [ "$(dotnet --version)" = "$BUILD_SDK" ]; then', check)
                    else:
                        self.assertIn('8.0.x', setup)
                    self.assertIn('10.0.403' if job.endswith('prepare') else 'outputs.sdk }}', setup)
                    self.assertNotIn('10.0.x', setup)

    def workflow(self):
        return (ROOT / '.github/workflows/backend-l2.yml').read_text()

    def jobs(self):
        return dict(re.findall(r'^  ([a-z0-9_]+):\n(.*?)(?=^  [a-z0-9_]+:\n|\Z)',
                               self.workflow().split('jobs:\n', 1)[1], re.M | re.S))

    def test_complete_shards_share_preparation_and_the_derived_targeted_gate(self):
        text, jobs = self.workflow(), self.jobs()
        self.assertEqual(['l2_required'], [job for job in jobs if 'sparse-checkout:' in jobs[job]])
        self.assertIn('sparse-checkout: scripts\n', jobs['l2_required'])
        self.assertEqual({'prepare', 'rule_suite', 'web_client', 'l2_required'}, set(jobs))
        self.assertIn('name: L2 required', jobs['l2_required'])
        self.assertIn('needs: [prepare, rule_suite, web_client]', jobs['l2_required'])
        self.assertIn('if: ${{ !cancelled() }}', jobs['l2_required'])
        self.assertNotIn('always()', text)
        self.assertIn('scripts/run-l2-targeted.py', jobs['l2_required'])
        self.assertIn('RIFTBOUND_TARGETED: ${{ steps.targeted.outcome }}', jobs['l2_required'])
        self.assertIn('RIFTBOUND_QUALITY: ${{ needs.prepare.outputs.quality }}', jobs['l2_required'])
        self.assertNotIn('dotnet test', jobs['l2_required'])
        self.assertIn('scripts/l2-distributed.py shard', jobs['rule_suite'])
        self.assertIn('fail-fast: false', jobs['rule_suite'])
        self.assertIn('max-parallel: 9', jobs['rule_suite'])
        self.assertIn('shard: [shard-1, shard-2, shard-3, shard-4, shard-5, shard-6, shard-7, shard-8, shard-9]', jobs['rule_suite'])
        self.assertIn('--shards 9', jobs['prepare'])
        for forbidden in ['services:', 'needs.postgres', 'needs.native_network', 'needs.related_network',
                          'continue-on-error', 'Riftbound.NativeNetworkSmoke', 'test_process_restart',
                          'unittest discover -s scripts/tests -v']:
            self.assertNotIn(forbidden, text)
        self.assertIn('Build API and conformance once', jobs['prepare'])
        for pattern in ["-p 'test_l2*.py'", '-p test_ci_change_scope.py', '-p test_rules_runner.py',
                        '-p test_main_l2_reuse.py']:
            self.assertIn(pattern, jobs['prepare'])

    def test_walk_tools_only_compile_after_conformance_in_a_fresh_prepare(self):
        prepare = self.jobs()['prepare']
        plan, tools = prepare.split('- name: Compile SeriesWalk and RoomLifecycle\n', 1)
        self.assertIn('scripts/l2-distributed.py prepare', plan)
        step = tools.split('\n      - ', 1)[0]
        self.assertIn("if: steps.scope.outputs.rules != 'false' && steps.reuse.outputs.reused != 'true'", step)
        for project in ['SeriesWalk', 'RoomLifecycle']:
            self.assertIn(f'dotnet build tools/{project} -c Release -m:1 --no-dependencies', step)
        self.assertNotRegex(step, r'dotnet (run|test)')
        self.assertIn('$SECONDS', step)
        self.assertIn('$GITHUB_STEP_SUMMARY', step)

    def test_card_effect_audits_run_before_build_on_unverified_backend_changes(self):
        prepare = self.jobs()['prepare']
        audit = prepare.split('- name: Card effect audit safeguards\n', 1)[1].split('\n      - ', 1)[0]
        self.assertIn("if: steps.scope.outputs.rules != 'false' && steps.reuse.outputs.reused != 'true'", audit)
        self.assertIn('(cd scripts/tests && ls test_*audit.py) | xargs -P 4', audit)
        # The command looks in this folder only.
        self.assertEqual({ROOT / 'scripts/tests'}, {path.parent for path in (ROOT / 'scripts').rglob('test_*audit.py')})
        self.assertLess(prepare.index('Card effect audit safeguards'), prepare.index('actions/setup-dotnet@'))

    def test_the_audit_command_runs_every_file_and_fails_with_any_of_them(self):
        audit = self.jobs()['prepare'].split('- name: Card effect audit safeguards\n', 1)[1].split('\n      - ', 1)[0]
        command = textwrap.dedent(audit.split('run: |\n', 1)[1])
        with tempfile.TemporaryDirectory() as folder:
            tests = Path(folder) / 'scripts/tests'
            tests.mkdir(parents=True)
            # They import each other's helpers by file name.
            for name, imported in [('one', 'unittest'), ('two', 'test_one_audit'), ('three', 'test_two_audit')]:
                (tests / f'test_{name}_audit.py').write_text(
                    f'import unittest\nimport {imported}\n\nclass T(unittest.TestCase):\n    def test_{name}(self):\n        self.assertEqual(1, 1)\n')
            passed = subprocess.run(['bash', '-e', '-c', command], cwd=folder, capture_output=True, text=True)
            self.assertEqual((0, 3), (passed.returncode, passed.stdout.count('Ran 1 test')), passed.stderr)
            failing = tests / 'test_two_audit.py'
            failing.write_text(failing.read_text().replace('1, 1', '1, 2'))
            failed = subprocess.run(['bash', '-e', '-c', command], cwd=folder, capture_output=True, text=True)
            self.assertNotEqual(0, failed.returncode)
            self.assertIn('FAIL: test_two', failed.stdout)
            self.assertEqual(3, failed.stdout.count('Ran 1 test'))

    def test_the_web_client_is_built_and_tested_whenever_it_changed(self):
        job = self.jobs()['web_client']
        self.assertIn("if: needs.prepare.outputs.web != 'false'", job)
        for command in ['npm ci', 'npm run build', 'node --test scripts/*.test.mjs']:
            self.assertIn('run: ' + command + '\n', job)
        self.assertIn('RIFTBOUND_WEB_CLIENT: ${{ needs.web_client.result }}', self.jobs()['l2_required'])

    def test_an_exemption_is_rechecked_before_selecting_jobs_and_the_gate_only_verifies_receipts(self):
        jobs = self.jobs()
        self.assertNotRegex(jobs['prepare'], r'(?m)^    if:')
        self.assertIn("if: needs.prepare.outputs.rules != 'false' && needs.prepare.outputs.reused != 'true'", jobs['rule_suite'])
        self.assertIn("if: steps.scope.outputs.rules != 'false' && steps.reuse.outputs.reused != 'true'", jobs['prepare'])
        self.assertEqual(2, jobs['prepare'].count('scripts/ci-change-scope.py --docs-pr-only --allow-main-docs --event'))
        self.assertIn('--recheck var/qa/l2-quality/scope-candidate.json', jobs['prepare'])
        self.assertLess(jobs['prepare'].index('--recheck'), jobs['prepare'].index('actions/setup-dotnet@'))
        self.assertIn('--verify-exemption var/qa/l2-quality', jobs['l2_required'])
        self.assertIn('scripts/main-l2-reuse.py', jobs['prepare'])
        self.assertIn('--verify-receipt var/qa/l2-reuse/decision.json', jobs['l2_required'])
        self.assertIn('--checkout var/qa/l2-gate/checkout.json', jobs['l2_required'])
        self.assertNotIn('--require-docs', jobs['l2_required'])
        self.assertIn("if: needs.prepare.outputs.rules == 'false'", jobs['l2_required'])
        # An uncertain scope emits L3 and therefore enters the normal full-build/nine-shard path. Conditions ask for the
        # rule suite and not for a tier: L1 and L2 have full=false as well, and only an exempt tier may skip it.
        self.assertNotRegex(self.workflow(), r'outputs\.tier [!=]=')
        self.assertNotIn('outputs.full', self.workflow())

    def test_actual_gate_preconditions_reject_every_unsuccessful_stage(self):
        block = self.jobs()['l2_required'].split("python3 - <<'PYGATE'\n", 1)[1].split('          PYGATE', 1)[0]
        code = compile(textwrap.dedent(block), 'workflow-gate', 'exec')
        outcomes = ['success', 'failure', 'cancelled', 'skipped', '', 'in_progress']
        for tier, reused, web in itertools.product(['DOCS', 'WEB', 'L1', 'L2', 'L3', ''], ['false', 'true'], ['true', 'false', '']):
            expected = ('success', 'success', 'skipped' if tier in ('DOCS', 'WEB') or reused == 'true' else 'success',
                        'skipped' if web == 'false' and tier != 'WEB' else 'success')
            for values in itertools.product(outcomes, repeat=4):
                env = dict(zip(['RIFTBOUND_PREPARE', 'RIFTBOUND_QUALITY', 'RIFTBOUND_RULE_SUITE', 'RIFTBOUND_WEB_CLIENT'], values),
                           RIFTBOUND_TIER=tier, RIFTBOUND_REUSED=reused, RIFTBOUND_WEB_CHANGED=web)
                # The gate reads these seven names only. Merging them into the whole environment 46,656 times took 15 s.
                with patch.object(os, 'environ', env):
                    try:
                        exec(code, {})
                        accepted = True
                    except SystemExit:
                        accepted = False
                self.assertEqual(values == expected, accepted, (tier, reused, web, values))

    def test_latest_pr_or_main_sha_is_used_by_every_checkout_and_test_receipt(self):
        text = self.workflow()
        self.assertEqual(4, text.count('ref: ${{ github.sha }}'))
        self.assertEqual(6, text.count('--event-sha "$GITHUB_SHA"'))
        self.assertIn('--commit "$GITHUB_SHA"', text)
        self.assertIn('group: l2-${{ github.event.pull_request.number || github.ref }}', text)
        self.assertIn("cancel-in-progress: ${{ github.event_name != 'workflow_dispatch' }}", text)
        triggers = text.split('permissions:', 1)[0]
        for name in ['pull_request:', 'workflow_dispatch:']:
            self.assertIn(name, triggers)
        self.assertIn("pull_request:\n    branches: [main, 'legacy/**']", triggers)
        self.assertNotIn('push:', triggers)
        self.assertNotIn('schedule:', triggers)
        self.assertIn('scheduled_main:', triggers)
        self.assertIn("inputs.scheduled_main && 'Scheduled main L2'", text)
        self.assertNotIn('paths:', triggers)

    def test_main_reuse_has_read_access_to_the_required_github_records(self):
        permissions = self.workflow().split('permissions:', 1)[1].split('concurrency:', 1)[0]
        self.assertIn('actions: read', permissions)
        self.assertIn('contents: read', permissions)
        self.assertIn('pull-requests: read', permissions)

    def test_closed_pr_cleanup_uses_the_pr_group_without_publishing_a_required_check(self):
        text = (ROOT / '.github/workflows/backend-l2-close.yml').read_text()
        triggers = text.split('permissions:', 1)[0]
        self.assertIn('pull_request:', triggers)
        self.assertIn("pull_request:\n    branches: [main, 'legacy/**']", triggers)
        self.assertIn('types: [closed]', triggers)
        self.assertNotIn('push:', triggers)
        self.assertNotIn('workflow_dispatch:', triggers)
        self.assertIn('group: l2-${{ github.event.pull_request.number }}', text)
        self.assertIn('group: l2-${{ github.event.pull_request.number || github.ref }}', self.workflow())
        self.assertIn('cancel-in-progress: true', text)
        # A skipped/successful closure check must never satisfy branch protection
        # after reopening a PR whose complete rule verification was canceled.
        self.assertNotIn('L2 required', text)
        self.assertNotIn('types:', self.workflow().split('permissions:', 1)[0])
