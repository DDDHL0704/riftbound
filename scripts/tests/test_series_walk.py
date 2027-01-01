import importlib.util
from pathlib import Path
import unittest

spec = importlib.util.spec_from_file_location('series_walk', Path(__file__).parents[1] / 'series-walk.py')
walk = importlib.util.module_from_spec(spec)
spec.loader.exec_module(walk)


class SeriesWalkTests(unittest.TestCase):
    def test_preferred_card_file_keeps_print_ids_and_order(self):
        for mode in ('rules single', 'rules sealed', 'rules draft'):
            self.assertEqual(['OGN·013/298', 'VEN·052', 'UNL-001/219'], walk.preferred_cards(
                mode, 'OGN·013/298、VEN·052, UNL-001/219\nVEN·052'))
        self.assertEqual([], walk.preferred_cards('pairs', ''))
        with self.assertRaises(ValueError):
            walk.preferred_cards('rules series', 'VEN·052')

    def test_first_walk_allows_five_shards_even_if_it_is_already_listed(self):
        walk.check_capacity(5, 10, [], [])
        walk.check_capacity(5, 10, [10], [])

    def test_second_walk_allows_four_shards_but_not_five(self):
        walk.check_capacity(4, 10, [9, 10], [(1, 'a/pr')])
        with self.assertRaisesRegex(SystemExit, '最多 4 个分片'):
            walk.check_capacity(5, 10, [9], [])

    def test_two_other_walks_block_even_one_shard(self):
        with self.assertRaisesRegex(SystemExit, '已有 2 批'):
            walk.check_capacity(1, 10, [8, 9, 10], [])

    def test_l2_counts_distinct_pr_branches_across_running_and_queued_runs(self):
        walk.check_capacity(5, 10, [], [(1, 'a/pr'), (1, 'a/pr')])
        with self.assertRaisesRegex(SystemExit, '两个 PR.*L2'):
            walk.check_capacity(4, 10, [10], [(1, 'a/pr'), (1, 'b/pr')])

    def test_ranges_are_contiguous_balanced_and_never_empty(self):
        for count in (1, 3, 40, 301):
            shards = walk.ranges(783, count, 5)
            self.assertEqual(min(count, 5), len(shards))
            self.assertEqual(list(range(783, 783 + count)), [s for part in shards for s in part])
            self.assertLessEqual(max(map(len, shards)) - min(map(len, shards)), 1)

    def test_out_of_bounds(self):
        for args in ((-1, 1, 1), (0, 0, 1), (1, 1, 0), (1, 5, 6), (2147483646, 2, 1)):
            with self.assertRaises(ValueError):
                walk.ranges(*args)

    def test_rules_distinguishes_done_with_findings_from_stop(self):
        messages = walk.summarize('rules series', range(10, 13), [
            'STOP {"seed":12,"failures":{},"examples":[]} InvalidOperationException',
            'DONE {"seed":10,"failures":{"score":1},"examples":["2/7 score"]}',
            'DONE {"seed":11,"failures":{},"examples":[]}'])
        self.assertEqual(2, len(messages))
        self.assertIn('12 中断 InvalidOperationException', messages[0])
        self.assertIn('2/7 score', messages[1])

    def test_prompt_mismatch_and_incomplete_series(self):
        self.assertEqual(['prompts'], walk.MODES['prompts'])
        messages = walk.summarize('prompts', range(1, 4), [
            'DONE {"seed":1,"failures":{},"examples":[]}',
            'STOP {"seed":2,"failures":{},"examples":[]} InvalidOperationException',
            'DONE {"seed":3,"failures":{"missing":1},"examples":["1/3 missing MOVE_UNIT"]}'])
        self.assertEqual(2, len(messages))
        self.assertIn('2 中断', messages[0])
        self.assertIn('1/3 missing MOVE_UNIT', messages[1])

    def test_limited_summary_reports_prompt_mismatch_even_without_rule_failures(self):
        for mode in ('sealed', 'draft'):
            self.assertEqual(['rules', mode], walk.MODES['rules ' + mode])
            messages = walk.summarize('rules ' + mode, range(1, 2), [
                'DONE {"seed":1,"failures":{},"examples":[],"limited":{"signals":["2/7 missing reaction"]}}'])
            self.assertEqual(['1 提示不符 1 项 2/7 missing reaction'], messages)

    def test_pairs_and_battlefields(self):
        pairs = walk.summarize('pairs', range(1, 3), [
            'DIFF 1 88 alice/MOVE_UNIT mirror field', 'PAIR 2 standard 55 0 {}', 'PAIR 1 sealed 120 1 {}'])
        self.assertIn('1 88 alice/MOVE_UNIT mirror field', pairs)
        self.assertEqual(['8 game 1 step 6 error'], walk.summarize('battlefields', range(8, 10),
                         ['PASS 9 series 2 88 10 18', 'FAIL 8 game 1 step 6 error']))

    def test_resume_requires_a_final_result_for_every_seed(self):
        self.assertEqual(['7 中断 InvalidOperationException', '8–8 缺少结果'],
                         walk.summarize('resume', range(6, 9), [
                             'HIT 6 1/5/READY t7 payment',
                             'DONE {"seed":6,"failures":{},"examples":[]}',
                             'STOP {"seed":7,"failures":{},"examples":[]} InvalidOperationException',
                             'DIFF 8 13 -> 1/17/PASS t19 views']))
        self.assertIn('blocked', walk.summarize('resume', range(3, 4), [
            'DONE {"seed":3,"failures":{"blocked":1},"examples":["1/12"]}'])[0])

    def test_missing_duplicate_and_unexpected_seed_cannot_pass(self):
        messages = walk.summarize('battlefields', range(1, 5), ['PASS 1', 'PASS 1', 'PASS 4', 'PASS 5'])
        self.assertEqual(3, len(messages))
        self.assertIn('2–3 缺少结果', messages)
