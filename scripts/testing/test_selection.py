"""Selection safety: unknown/shared paths widen; overlapping areas execute once."""
import importlib.util
import json
from pathlib import Path
import unittest

SPEC = importlib.util.spec_from_file_location('lean_runner', Path(__file__).with_name('run.py'))
runner = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(runner)
MIGRATION_SPEC = importlib.util.spec_from_file_location('migration_inventory', Path(__file__).with_name('migration_inventory.py'))
migrations = importlib.util.module_from_spec(MIGRATION_SPEC)
MIGRATION_SPEC.loader.exec_module(migrations)
ROOT = Path(__file__).resolve().parents[3]

class SelectionTests(unittest.TestCase):
    def make_plan(self, repo, paths, tier='targeted'):
        directory = ROOT/repo
        manifest = json.loads((directory/'testing/plan.json').read_text(encoding='utf-8'))
        return runner.plan(directory,manifest,tier,paths)

    def test_unknown_path_widens_even_alongside_known_feature(self):
        areas,wide = runner.select_areas(['src/features/orders/a.ts','src/features/newfeature/a.ts'])
        self.assertTrue(wide)
        self.assertEqual(set(runner.AREAS),areas)

    def test_shared_money_widens_all_consumers(self):
        self.assertTrue(runner.select_areas(['src/utils/money.ts'])[1])

    def test_docs_and_screenshots_select_no_business_tests(self):
        self.assertEqual((set(),False),runner.select_areas(['docs/release.md','artifacts/a.png']))

    def test_tooling_is_not_a_business_change(self):
        self.assertEqual((set(),False),runner.select_areas(['scripts/testing/run.py','testing/plan.json']))

    def test_credit_dependencies_are_selected_only_once(self):
        p = self.make_plan('Farmer-Web',['src/features/debt/repayment.tsx','src/features/returns/detail.tsx'])
        ids = [t['id'] for t in p['tasks']]
        self.assertEqual(len(set(ids)),len(ids))
        self.assertIn('test-debt-repayment',ids)
        self.assertIn('test-money-input',ids)
        self.assertIn('test-returns',ids)

    def test_backend_uses_one_filter_per_assembly(self):
        p = self.make_plan('Backend-Agrisage',['src/AgriSage.Application/Features/Orders/Order.cs','src/AgriSage.Application/Features/Debt/Payment.cs'])
        commands = [t for t in p['tasks'] if 'argv' in t]
        self.assertEqual(2,len(commands))
        for task in commands:
            tokens = task['argv'][-1].split('|')
            self.assertEqual(len(tokens),len(set(tokens)))

    def test_full_web_excludes_scripts_that_write_real_api(self):
        p = self.make_plan('Management-Webs',[],tier='full')
        self.assertIn('test-inventory-workflows',[t['id'] for t in p['tasks']])
        self.assertIn('test-sales-fulfillment-cod',[t['id'] for t in p['tasks']])
        self.assertFalse(any('real-api' in t['id'] or 'test-local-' in t['id'] for t in p['tasks']))

    def test_mobile_smoke_does_not_load_skipped_live_or_visual_suites(self):
        p = self.make_plan('Farmer-Mobile',[],tier='smoke')
        args = p['tasks'][0]['argv']
        self.assertFalse(any('/visual/' in a or '/live/' in a for a in args))
        self.assertEqual(3,p['tasks'][0]['files'])
        self.assertFalse(any(t['id']=='native' for t in self.make_plan('Farmer-Mobile',['integration_test/local_online_credit_test.dart'],tier='smoke')['tasks']))

    def test_mobile_full_preserves_all_golden_widths_and_text_scales(self):
        p = self.make_plan('Farmer-Mobile',[],tier='full')
        visual = next(t for t in p['tasks'] if t['id']=='visual')
        self.assertIn('test/visual/text_scale_test.dart',visual['argv'])
        self.assertIn('test/visual/auth_screenshots_test.dart',visual['argv'])
        self.assertNotIn('--update-goldens',visual['argv'])

    def test_ui_change_includes_corresponding_golden(self):
        p = self.make_plan('Farmer-Mobile',['lib/features/debt/screens/debt_screen.dart'])
        visual = next(t for t in p['tasks'] if t['id']=='visual')
        self.assertIn('test/visual/debt_screenshots_test.dart',visual['argv'])

    def test_native_change_is_explicitly_blocked_without_coordinated_fixture(self):
        p = self.make_plan('Farmer-Mobile',['integration_test/local_online_credit_test.dart'])
        self.assertTrue(any(t['id']=='native' and 'blocked' in t for t in p['tasks']))

    def test_external_opt_in_cannot_leak_from_parent_environment(self):
        import os
        from unittest.mock import patch
        with patch.dict(os.environ,{'AGRISAGE_DB_TESTS':'1','AGRISAGE_CREDIT_TEST_CONNECTION_STRING':'remote','LIVE_API':'1','SCREENSHOTS':'1','Database__Host':'remote'}):
            env = runner.local_environment(ROOT)
        for key in ('AGRISAGE_DB_TESTS','AGRISAGE_CREDIT_TEST_CONNECTION_STRING','LIVE_API','SCREENSHOTS','Database__Host'):
            self.assertNotIn(key,env)

    def test_inserted_older_migration_is_not_hidden_by_latest_id(self):
        result = migrations.compare(['20261215090000_ExactClientMoneyWriteSafety','20261218170606_PreserveInterestBreaks'],['20261218170606_PreserveInterestBreaks'])
        self.assertEqual('FAIL',result['status'])
        self.assertEqual(['20261215090000_ExactClientMoneyWriteSafety'],result['missing'])

    def test_migration_set_order_does_not_matter(self):
        self.assertEqual('PASS',migrations.compare(['old','new'],['new','old'])['status'])

    def test_unknown_target_migration_is_reported_as_drift(self):
        result = migrations.compare(['known'],['known','unexpected'])
        self.assertEqual('FAIL',result['status'])
        self.assertEqual(['unexpected'],result['unexpected'])

    def test_backend_credit_change_selects_clean_clients(self):
        scopes = {name:[] for name in runner.REPOS}
        scopes['Backend-Agrisage'] = ['src/AgriSage.Application/Features/Debt/DebtContracts.cs']
        propagated = runner.propagate_backend(scopes)
        for client in runner.REPOS[1:]:
            self.assertIn('credit',runner.select_areas(propagated[client])[0])

    def test_backend_test_only_change_does_not_retest_clean_clients(self):
        scopes = {name:[] for name in runner.REPOS}
        scopes['Backend-Agrisage'] = ['tests/AgriSage.UnitTests/Domain/Features/Debt/DebtTests.cs']
        self.assertEqual(scopes,runner.propagate_backend(scopes))

    def test_successful_exit_with_zero_matching_tests_is_not_pass(self):
        self.assertEqual('FAIL',runner.result_status(0,{},True))

    def test_all_skipped_tests_are_blocked_not_pass(self):
        self.assertEqual('BLOCKED',runner.result_status(0,{'NOT RUN':4},True))

    def test_failed_assertion_is_not_hidden_by_other_passing_tests(self):
        self.assertEqual('FAIL',runner.result_status(1,{'PASS':164,'FAIL':78},True))

    def test_unit_test_only_edit_does_not_run_backend_integration(self):
        p = self.make_plan('Backend-Agrisage',['tests/AgriSage.UnitTests/Domain/Features/Debt/DebtTests.cs'])
        self.assertEqual(['unit'],[t['id'] for t in p['tasks']])

    def test_mobile_test_only_edit_runs_exact_file(self):
        path = 'test/features/orders/checkout_screen_test.dart'
        p = self.make_plan('Farmer-Mobile',[path])
        self.assertEqual(1,p['tasks'][0]['files'])
        self.assertEqual(path,p['tasks'][0]['argv'][-1])

    def test_shared_currency_format_requires_visual_regression(self):
        p = self.make_plan('Farmer-Mobile',['lib/core/utils/money.dart'])
        visual = next(t for t in p['tasks'] if t['id']=='visual')
        self.assertIn('test/visual/debt_screenshots_test.dart',visual['argv'])
        self.assertIn('test/visual/payment_screenshots_test.dart',visual['argv'])

    def test_native_only_edit_does_not_recompile_widget_suite(self):
        p = self.make_plan('Farmer-Mobile',['integration_test/local_online_credit_test.dart'])
        self.assertEqual(['native'],[t['id'] for t in p['tasks']])

    def test_generated_failure_png_does_not_trigger_another_golden_run(self):
        p = self.make_plan('Farmer-Mobile',['test/features/orders/checkout_screen_test.dart','test/visual/failures/320_cart_testImage.png'])
        self.assertEqual(['widget-unit'],[t['id'] for t in p['tasks']])

    def test_source_images_are_not_ignored_like_generated_qa_images(self):
        self.assertTrue(runner.select_areas(['src/assets/logo.svg'])[1])
        self.assertEqual((set(),False),runner.select_areas(['test/visual/failures/logo_testImage.png']))

    def test_mobile_asset_or_font_change_requires_visual_checks(self):
        for path in ['assets/logo.png','assets/fonts/Inter.ttf']:
            p = self.make_plan('Farmer-Mobile',[path])
            self.assertTrue(any(t['id']=='visual' for t in p['tasks']),path)

    def test_windows_path_separators_do_not_drop_exact_file_selection(self):
        p = self.make_plan('Farmer-Mobile',[r'test\features\orders\checkout_screen_test.dart'])
        self.assertEqual(['widget-unit'],[t['id'] for t in p['tasks']])
        self.assertEqual(1,p['tasks'][0]['files'])

    def test_git_changes_keep_deleted_rename_source_and_unicode_paths(self):
        from unittest.mock import patch
        with patch.object(runner.subprocess,'check_output',return_value='src/debt/cũ.ts\0src/returns/new.ts\0'.encode('utf-8')) as command:
            paths = runner.changed(ROOT/'Farmer-Web')
        self.assertEqual(['src/debt/cũ.ts','src/returns/new.ts'],paths)
        self.assertIn('--no-renames',command.call_args_list[0].args[0])
        self.assertIn('-z',command.call_args_list[0].args[0])
        self.assertEqual({'credit','returns'},runner.select_areas(paths)[0])

    def test_farmer_ci_and_workspace_selector_use_the_same_manifest(self):
        import subprocess
        for paths in [['src/features/debt/DebtPage.tsx'],['src/assets/logo.svg'],['src/features/returns/ReturnsPage.tsx'],['docs/help.md']]:
            with self.subTest(paths=paths):
                raw = subprocess.check_output(['node','testing/ci.mjs','--no-smoke','--paths',*paths],cwd=ROOT/'Farmer-Web')
                ci = json.loads(raw)['scripts']
                local = [t['argv'][1] for t in self.make_plan('Farmer-Web',paths)['tasks'] if 'argv' in t]
                self.assertEqual(sorted(ci),sorted(local))

    def test_manifest_edits_schedule_configuration_checks_once(self):
        scopes = {name:['testing/plan.json'] for name in runner.REPOS}
        checks = runner.configuration_checks(scopes,ROOT)
        self.assertEqual(['selection-safety','farmer-ci-safety'],[t['id'] for t in checks])

    def test_business_only_edits_do_not_repeat_configuration_checks(self):
        self.assertEqual([],runner.configuration_checks({'Farmer-Web':['src/features/debt/DebtPage.tsx']},ROOT))

if __name__ == '__main__':
    unittest.main()
