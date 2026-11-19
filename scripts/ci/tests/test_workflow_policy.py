import copy
import importlib.util
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import time
import unittest
from contextlib import redirect_stdout, redirect_stderr
import io
from unittest.mock import patch

SCRIPTS = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location("policy", SCRIPTS / "workflow_policy.py")
policy = importlib.util.module_from_spec(spec)
spec.loader.exec_module(policy)
spec = importlib.util.spec_from_file_location("runner", SCRIPTS / "run-tests.py")
runner = importlib.util.module_from_spec(spec)
spec.loader.exec_module(runner)
SHA = "a" * 40
REPOSITORY = "owner/project"


def run(number=1, **overrides):
    result = dict(id=number, run_number=number, run_attempt=1, head_sha=SHA,
                  event="push", head_branch="dev", status="completed", conclusion="success",
                  path=".github/workflows/ci.yml", repository={"full_name": REPOSITORY},
                  head_repository={"full_name": REPOSITORY}, html_url="https://example.com/run")
    return dict(result, **overrides)


def jobs():
    return [dict(name=name, head_sha=SHA, status="completed", conclusion="success")
            for name in ("CI Quality Gate", "Release Readiness")]


class ChangeSelectionTests(unittest.TestCase):
    def test_web_and_docs_do_not_build_desktop(self):
        self.assertEqual(policy.select_changes(["website/package-lock.json", "docs/cli.md"]),
                         {"desktop": False})

    def test_docs_still_have_a_successful_gate(self):
        selection = policy.select_changes(["README.md", "docs/linux.md"])
        self.assertEqual(selection, {"desktop": False})
        needs = {name: {"result": "skipped"} for name in policy.DESKTOP_JOBS}
        needs.update({"workflow-validation": {"result": "success"},
                      "release-readiness": {"result": "skipped"}})
        policy.verify_results(needs, **selection)

    def test_website_and_bot_configuration_do_not_select_desktop(self):
        for path in ["website/src/index.astro", ".github/workflows/pages.yml", ".github/dependabot.yml"]:
            with self.subTest(path=path):
                self.assertEqual(policy.select_changes([path]), {"desktop": False})
                self.assertTrue(policy.select_changes([path, "src/Changed.cs"])["desktop"])

    def test_common_and_unknown_inputs_cannot_skip_desktop(self):
        for path in ["VERSION", "global.json", "Directory.Packages.props", "src/Foo.cs",
                     "tests/Foo.cs", "docs/man/crossmacro.1", "scripts/packaging/rpm/build.sh",
                     "flatpak/nuget-sources.json", "new-build-config"]:
            with self.subTest(path=path):
                self.assertTrue(policy.select_changes([path])["desktop"])

    def test_ci_policy_changes_validate_desktop(self):
        for path in [".github/workflows/ci.yml", "scripts/ci/workflow_policy.py"]:
            self.assertEqual(policy.select_changes([path]), {"desktop": True})

    def test_manual_and_missing_diff_are_full(self):
        self.assertTrue(all(policy.select_changes([]).values()))
        self.assertTrue(all(policy.select_changes(["docs/foo.md"], full=True).values()))

    def test_deleted_and_renamed_source_is_included(self):
        with patch.object(policy.subprocess, "check_output", return_value=b"src/deleted.cs\0docs/new.md\0") as call:
            paths = policy.changed_paths({"before": "b" * 40}, "push", SHA)
        self.assertIn("--no-renames", call.call_args.args[0])
        self.assertTrue(policy.select_changes(paths)["desktop"])

    def test_unresolvable_base_falls_back_to_full(self):
        with patch.object(policy.subprocess, "check_output", side_effect=subprocess.CalledProcessError(128, "git")):
            self.assertEqual(policy.changed_paths({"before": "b" * 40}, "push", SHA), [])
        self.assertEqual(policy.changed_paths({"before": "0" * 40}, "push", SHA), [])

    def test_pr_uses_event_base_and_tested_merge_sha(self):
        with patch.object(policy.subprocess, "check_output", return_value=b"website/foo.astro\0") as call:
            policy.changed_paths({"pull_request": {"base": {"sha": "b" * 40}}}, "pull_request", SHA)
        self.assertEqual(call.call_args.args[0][-3:], ["b" * 40, SHA, "--"])


class QualityGateTests(unittest.TestCase):
    def setUp(self):
        self.needs = {name: {"result": "success"} for name in policy.DESKTOP_JOBS}
        self.needs.update({"workflow-validation": {"result": "success"},
                           "release-readiness": {"result": "success"}})

    def test_all_selected_jobs_are_required(self):
        policy.verify_results(self.needs, True)
        for name in self.needs:
            for result in ["failure", "cancelled", "skipped", None]:
                with self.subTest(name=name, result=result):
                    needs = copy.deepcopy(self.needs)
                    needs[name]["result"] = result
                    with self.assertRaises(ValueError):
                        policy.verify_results(needs, True)

    def test_missing_job_cannot_turn_gate_green(self):
        del self.needs["package-flatpak"]
        with self.assertRaises(ValueError):
            policy.verify_results(self.needs, True)

    def test_readiness_does_not_wait_on_itself(self):
        del self.needs["release-readiness"]
        policy.verify_results(self.needs, True, readiness=True)


class ReleaseGateTests(unittest.TestCase):
    def test_only_new_release_assets_require_matching_dispatch_commit(self):
        other = "b" * 40
        for publish, existing, dispatch, allowed in [
            ("true", "false", other, False),
            ("true", "false", SHA, True),
            ("false", "false", other, True),
            ("false", "true", other, True),
            ("true", "true", other, True),
        ]:
            with self.subTest(publish=publish, existing=existing, dispatch=dispatch), tempfile.TemporaryDirectory() as tmp:
                output = Path(tmp) / "output"
                env = dict(os.environ, GITHUB_SHA=dispatch, SOURCE_SHA=SHA, GITHUB_OUTPUT=str(output),
                           PUBLISH_RELEASE=publish, PUBLISH_EXISTING_RELEASE=existing)
                result = subprocess.run([sys.executable, str(SCRIPTS / "workflow_policy.py"), "release-source"],
                                        env=env, capture_output=True, text=True, timeout=10)
                if allowed:
                    self.assertEqual(result.returncode, 0, result.stderr)
                    self.assertEqual(output.read_text().strip(), f"source_tag_sha={SHA}")
                else:
                    self.assertNotEqual(result.returncode, 0)
                    self.assertIn("dispatch commit", result.stderr)
                    self.assertFalse(output.exists())

    def test_success_is_exact_source_and_latest_run(self):
        self.assertEqual(policy.latest_trusted_run([run(2), run(1)], SHA, REPOSITORY)["id"], 2)
        policy.verify_ci_jobs(jobs(), SHA)

    def test_failed_or_running_latest_run_does_not_use_old_success(self):
        for overrides in [dict(conclusion="failure"), dict(status="in_progress", conclusion=None),
                          dict(conclusion="cancelled")]:
            with self.subTest(overrides=overrides), self.assertRaises(ValueError):
                policy.latest_trusted_run([run(1), run(2, **overrides)], SHA, REPOSITORY)

    def test_untrusted_or_wrong_sources_are_rejected(self):
        for overrides in [dict(head_sha="b" * 40), dict(event="pull_request"),
                          dict(head_branch="feature"), dict(path=".github/workflows/fake.yml"),
                          dict(head_repository={"full_name": "fork/project"})]:
            with self.subTest(overrides=overrides), self.assertRaises(ValueError):
                policy.latest_trusted_run([run(**overrides)], SHA, REPOSITORY)

    def test_latest_attempt_cannot_reuse_previous_attempt_success(self):
        with self.assertRaises(ValueError):
            policy.latest_trusted_run([run(), run(run_attempt=2, conclusion="failure")], SHA, REPOSITORY)

    def test_docs_only_or_duplicate_or_wrong_sha_gate_is_rejected(self):
        for entries in [jobs()[:1], jobs() + jobs()[:1],
                        [dict(j, head_sha="b" * 40) for j in jobs()],
                        [jobs()[0], dict(jobs()[1], conclusion="skipped")]]:
            with self.subTest(entries=entries), self.assertRaises(ValueError):
                policy.verify_ci_jobs(entries, SHA)

    def test_api_fetches_jobs_for_exact_latest_attempt(self):
        current = run(run_attempt=3)
        with patch.object(policy, "api", side_effect=[[current], jobs()]) as call:
            self.assertEqual(policy.verify_source_ci(REPOSITORY, SHA), current)
        self.assertIn("/attempts/3/jobs", call.call_args.args[0])

    def test_incomplete_api_response_fails_closed(self):
        with patch.object(policy, "api", return_value=[]), self.assertRaises(ValueError):
            policy.verify_source_ci(REPOSITORY, SHA)


class ReleaseStateTests(unittest.TestCase):
    def test_stable_public_release_can_publish(self):
        self.assertTrue(policy.release_state("v1.4.0", "auto", "false")["can_publish_external"])

    def test_draft_and_prerelease_cannot_publish_to_stable_channels(self):
        for tag, override, draft in [("v1.4.0", "auto", "true"), ("v1.4.0-pre.1", "auto", "false"),
                                     ("v1.4.0", "true", "false"), ("v1.4.0-pre.1", "false", "false")]:
            with self.subTest(tag=tag, override=override, draft=draft):
                self.assertFalse(policy.release_state(tag, override, draft)["can_publish_external"])

    def test_existing_release_uses_actual_state_instead_of_retry_defaults(self):
        existing = dict(tag_name="v1.4.0", draft=False, prerelease=False)
        self.assertTrue(policy.release_state("v1.4.0", "true", "true", existing)["can_publish_external"])
        for key in ["draft", "prerelease"]:
            self.assertFalse(policy.release_state("v1.4.0", "false", "false", dict(existing, **{key: True}))["can_publish_external"])

    def test_missing_or_mismatched_release_state_is_rejected(self):
        for state in [{}, dict(tag_name="v1.3.0", draft=False, prerelease=False),
                      dict(tag_name="v1.4.0", draft="false", prerelease=False)]:
            with self.assertRaises(ValueError):
                policy.release_state("v1.4.0", "auto", "false", state)


class DevGateTests(unittest.TestCase):
    def test_superseded_source_is_skipped_without_build(self):
        with patch.object(policy, "api", return_value={"object": {"sha": "b" * 40}}):
            self.assertFalse(policy.verify_dev_ci(REPOSITORY, SHA))

    def test_docs_only_ci_keeps_git_channels_tracking(self):
        entries = [jobs()[0], dict(jobs()[1], conclusion="skipped")]
        with patch.object(policy, "api", side_effect=[{"object": {"sha": SHA}}, [run()], entries]):
            self.assertTrue(policy.verify_dev_ci(REPOSITORY, SHA))

    def test_failed_or_missing_quality_gate_never_publishes(self):
        for entries in [[], [dict(jobs()[0], conclusion="failure")],
                        [dict(jobs()[0], head_sha="b" * 40)], jobs() + jobs()[:1]]:
            with self.subTest(entries=entries), patch.object(policy, "api", side_effect=[
                    {"object": {"sha": SHA}}, [run()], entries]), self.assertRaises(ValueError):
                policy.verify_dev_ci(REPOSITORY, SHA)

    def test_new_failed_ci_attempt_never_publishes(self):
        with patch.object(policy, "api", side_effect=[{"object": {"sha": SHA}},
                [run(1), run(2, conclusion="failure")]]), self.assertRaises(ValueError):
            policy.verify_dev_ci(REPOSITORY, SHA)

    def test_untrusted_runs_never_publish(self):
        for untrusted in (run(event="pull_request"), run(head_repository={"full_name": "fork/project"}),
                          run(head_sha="b" * 40)):
            with self.subTest(run=untrusted), patch.object(policy, "api", side_effect=[
                    {"object": {"sha": SHA}}, [untrusted]]), self.assertRaises(ValueError):
                policy.verify_dev_ci(REPOSITORY, SHA)

    def test_desktop_ci_is_published(self):
        with patch.object(policy, "api", side_effect=[{"object": {"sha": SHA}}, [run()], jobs()]):
            self.assertTrue(policy.verify_dev_ci(REPOSITORY, SHA))


class PublicationIdentityTests(unittest.TestCase):
    def test_lightweight_and_annotated_tags_resolve_to_exact_commit(self):
        commit = {"object": {"type": "commit", "sha": SHA}}
        for responses in [[commit], [{"object": {"type": "tag", "sha": "b" * 40}}, commit]]:
            with self.subTest(responses=responses), patch.object(policy, "api", side_effect=responses):
                policy.verify_tag(REPOSITORY, "v1.4.0", SHA)

    def test_moved_tag_and_noncommit_tag_are_rejected(self):
        for obj in [{"type": "commit", "sha": "b" * 40}, {"type": "tree", "sha": SHA}]:
            with patch.object(policy, "api", return_value={"object": obj}), self.assertRaises(ValueError):
                policy.verify_tag(REPOSITORY, "v1.4.0", SHA)

    def test_numeric_version_order_ignores_drafts_and_prereleases(self):
        release = dict(tag_name="v1.10.0", draft=False, prerelease=False)
        self.assertTrue(policy.has_newer_stable_release("v1.9.0", [release]))
        self.assertFalse(policy.has_newer_stable_release("v1.10.0", [release]))
        for state in [dict(release, draft=True), dict(release, prerelease=True),
                      dict(release, tag_name="v1.10.0-rc.1")]:
            self.assertFalse(policy.has_newer_stable_release("v1.9.0", [state]))

    def test_external_publication_checks_actual_release_and_rejects_downgrade(self):
        release = dict(tag_name="v1.4.0", draft=False, prerelease=False)
        with patch.object(policy, "verify_tag"), patch.object(policy, "api", side_effect=[release, [release]]):
            policy.verify_external_release(REPOSITORY, "v1.4.0", SHA)
        with patch.object(policy, "verify_tag"), patch.object(policy, "api", side_effect=[release, [dict(release, tag_name="v1.5.0")]]), self.assertRaises(ValueError):
            policy.verify_external_release(REPOSITORY, "v1.4.0", SHA)
        with patch.object(policy, "verify_tag"), patch.object(policy, "api", return_value=dict(release, draft=True)), self.assertRaises(ValueError):
            policy.verify_external_release(REPOSITORY, "v1.4.0", SHA)

    def test_release_list_uses_utf8_and_reads_every_page(self):
        response = subprocess.CompletedProcess([], 0, stdout=json.dumps([[{"tag_name": "v1.4.0"}], [{"tag_name": "v1.5.0"}]]))
        with patch.object(policy.subprocess, "run", return_value=response) as call:
            self.assertEqual(len(policy.api("repos/example/releases", "__root__")), 2)
        self.assertIn("--paginate", call.call_args.args[0])
        self.assertEqual(call.call_args.kwargs["encoding"], "utf-8")


class TestRunnerTests(unittest.TestCase):
    def test_platform_suites_and_integration_environments_are_preserved(self):
        for platform, count in [("Linux", 10), ("Windows", 9), ("MacOS", 9)]:
            with self.subTest(platform=platform):
                commands = list(runner.test_commands(platform, Path("/repo")))
                self.assertEqual(len(commands), count)
                self.assertTrue(any("CrossMacro.Mcp.Tests.csproj" in " ".join(c) for c, _ in commands))
                self.assertEqual(any("CrossMacro.Daemon.Tests.csproj" in " ".join(c) for c, _ in commands), platform == "Linux")
                results = [c[c.index("--results-directory") + 1] for c, _ in commands]
                self.assertEqual(len(set(results)), count)
                for command, env in commands:
                    self.assertIn("--blame-hang-timeout", command)
                    self.assertIn("--no-build", command)
                    self.assertIn("--no-restore", command)
                    if "CrossMacro.Infrastructure.Tests.csproj" in " ".join(command):
                        self.assertEqual(env["CROSSMACRO_PROCESS_INTEGRATION_TESTS"], "1")
        linux = list(runner.test_commands("Linux", Path("/repo")))
        self.assertEqual(sum(env.get("CROSSMACRO_DBUS_INTEGRATION_TESTS") == "1" for _, env in linux), 2)
        self.assertEqual(sum(env.get("CROSSMACRO_DAEMON_INTEGRATION_TESTS") == "1" for _, env in linux), 1)

    def run_fake_suites(self, first="passed", stale=False):
        calls = []
        success = ('<TestRun xmlns="urn:test"><Results><UnitTestResult outcome="Passed" />'
                   '<UnitTestResult outcome="Passed" /><UnitTestResult outcome="NotExecuted" /></Results>'
                   '<ResultSummary outcome="Completed"><Counters total="3" executed="2" passed="2" failed="0" '
                   'notExecuted="0" /></ResultSummary></TestRun>')
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            report = root / "artifacts/test-results/Linux/Core/results.trx"
            if stale:
                report.parent.mkdir(parents=True)
                report.write_text(success)

            def execute(command, *_):
                calls.append(command)
                mode = first if len(calls) == 1 else "passed"
                target = Path(command[command.index("--results-directory") + 1]) / "results.trx"
                if mode == "timeout":
                    raise subprocess.TimeoutExpired(command, 1)
                if mode != "missing":
                    content = success
                    if mode == "failed":
                        content = content.replace('passed="2" failed="0"', 'passed="1" failed="1"')
                        content = content.replace('outcome="Passed"', 'outcome="Failed"', 1)
                    elif mode == "empty":
                        content = content.replace('executed="2" passed="2"', 'executed="0" passed="0"')
                        content = content.replace('outcome="Passed"', 'outcome="NotExecuted"')
                    elif mode == "aborted":
                        content = content.replace('outcome="Completed"', 'outcome="Failed"')
                    elif mode == "malformed":
                        content = '<invalid'
                    target.write_text(content)
                return 9 if mode == "exit-failed" else 0

            with patch.object(runner, "run_bounded", side_effect=execute), \
                    patch.dict(os.environ, {"GITHUB_STEP_SUMMARY": str(root / "summary.md")}), \
                    redirect_stdout(io.StringIO()), redirect_stderr(io.StringIO()):
                code = runner.run_suites("Linux", root)
            records = json.loads((root / "artifacts/test-results/Linux/summary.json").read_text())
            self.assertIn("Core", (root / "summary.md").read_text())
            return code, records, calls

    def test_all_suites_report_counts_without_rebuilding(self):
        code, records, calls = self.run_fake_suites()
        self.assertEqual(code, 0)
        self.assertEqual(len(calls), 10)
        self.assertTrue(all(record["status"] == "passed" for record in records))
        self.assertEqual(records[0]["tests"]["notExecuted"], 1)

    def test_failed_or_hung_suite_does_not_hide_other_results(self):
        for mode in ["failed", "exit-failed", "timeout"]:
            with self.subTest(mode=mode):
                code, records, calls = self.run_fake_suites(first=mode)
                self.assertNotEqual(code, 0)
                self.assertEqual(len(calls), 10)
                self.assertEqual(records[0]["status"], "failed")
                self.assertTrue(all(record["status"] == "passed" for record in records[1:]))

    def test_zero_exit_requires_fresh_nonempty_valid_report(self):
        for mode in ["missing", "empty", "malformed", "aborted"]:
            with self.subTest(mode=mode):
                code, records, _ = self.run_fake_suites(first=mode, stale=True)
                self.assertNotEqual(code, 0)
                self.assertEqual(records[0]["status"], "failed")

    def test_every_repository_test_project_is_registered(self):
        runner.validate_project_coverage(SCRIPTS.parents[1])

    def test_new_test_project_cannot_be_silently_omitted(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            for platform in ("Linux", "Windows", "MacOS"):
                for command, _ in runner.test_commands(platform, root):
                    for argument in command:
                        if argument.endswith('.csproj'):
                            path = Path(argument)
                            path.parent.mkdir(parents=True, exist_ok=True)
                            path.touch()
            runner.validate_project_coverage(root)
            (root / "tests/New.Tests.csproj").touch()
            with self.assertRaisesRegex(ValueError, 'New.Tests.csproj'):
                runner.validate_project_coverage(root)

    def test_process_exit_code_is_preserved(self):
        self.assertEqual(runner.run_bounded([sys.executable, "-c", "raise SystemExit(9)"],
                                          SCRIPTS, dict(os.environ), timeout=10), 9)

    @unittest.skipUnless(sys.platform == "linux", "Linux process-tree acceptance")
    def test_hung_suite_times_out(self):
        with self.assertRaises(subprocess.TimeoutExpired):
            runner.run_bounded([sys.executable, "-c", "import time; time.sleep(60)"],
                               SCRIPTS, dict(os.environ), timeout=1)

    @unittest.skipUnless(sys.platform == "linux", "Linux process-tree acceptance")
    def test_terminating_a_suite_also_terminates_its_children(self):
        with tempfile.TemporaryDirectory() as directory:
            pid_file = Path(directory) / "child.pid"
            code = ("import os, subprocess, sys, time; from pathlib import Path; "
                    "child = subprocess.Popen([sys.executable, '-c', 'import time; time.sleep(60)']); "
                    "temporary = Path(sys.argv[1] + '.tmp'); temporary.write_text(str(child.pid)); "
                    "os.replace(temporary, sys.argv[1]); time.sleep(60)")
            with subprocess.Popen([sys.executable, "-c", code, str(pid_file)], start_new_session=True) as suite:
                try:
                    self.wait_until(pid_file.exists, "the suite to start its child")
                    child_pid = int(pid_file.read_text())
                finally:
                    runner.terminate_process_tree(suite)
            # A killed child is briefly a zombie (or still being torn down) until it is reaped.
            self.wait_until(lambda: self.process_state(child_pid) in {None, "Z", "X"}, "the child to be terminated")

    @staticmethod
    def process_state(pid):
        try:
            return Path(f"/proc/{pid}/stat").read_text().rsplit(")", 1)[1].split()[0]
        except (FileNotFoundError, ProcessLookupError):
            return None

    def wait_until(self, condition, description, timeout=30):
        deadline = time.monotonic() + timeout
        while not condition():
            if time.monotonic() > deadline:
                self.fail(f"Timed out waiting for {description}")
            time.sleep(0.01)

class WorkflowSecurityTests(unittest.TestCase):
    def verify_git_copr(self, change=None, command="verify-security"):
        root = SCRIPTS.parents[1]
        text = (root / ".github/workflows/copr-git.yml").read_text()
        if change is not None:
            old, new = change
            if old not in text:
                self.fail("Workflow mutation no longer targets the publication boundary")
            text = text.replace(old, new, 1)
        with tempfile.TemporaryDirectory() as directory:
            workflow = Path(directory) / "copr-git.yml"
            workflow.write_text(text)
            return subprocess.run(
                ["dotnet", "run", "--file", str(SCRIPTS / "CrossMacroCI.cs"),
                 "--", command, "--repo-root", str(root), "--workflow", str(workflow)],
                capture_output=True, text=True, timeout=90)

    def test_git_copr_verified_automatic_publication_is_accepted(self):
        for command in ("verify-triggers", "verify-security"):
            with self.subTest(command=command):
                result = self.verify_git_copr(command=command)
                self.assertEqual(result.returncode, 0, result.stdout + result.stderr)

    def test_git_copr_rejects_bypassed_verification_or_untrusted_workflow(self):
        changes = [
            ("    needs: verify-ci", "    needs: []"),
            ("needs.verify-ci.outputs.publish == 'true'", "true"),
            ("needs.verify-ci.outputs.publish == 'true'", "needs.verify-ci.outputs.publish == 'true' || true"),
            ("github.event.workflow_run.event == 'push'", "true"),
            ("github.repository == 'alper-han/CrossMacro'", "true"),
            ("github.event.workflow_run.head_branch == 'dev'", "true"),
            ("github.event.workflow_run.head_repository.full_name == github.repository", "true"),
            ("github.event.workflow_run.conclusion == 'success'", "true"),
            ("github.event.workflow_run.conclusion == 'success'", "github.event.workflow_run.conclusion == 'success' || true"),
            ("workflow_policy.py verify-dev-ci", "workflow_policy.py select"),
            ("ref: ${{ github.sha }}", "ref: ${{ github.event.workflow_run.head_sha }}"),
            ("publish: ${{ steps.policy.outputs.publish }}", "publish: 'true'"),
            ("ref: ${{ github.event.workflow_run.head_sha }}", "ref: dev"),
            ("        id: policy", "        id: policy\n        if: false"),
            ("          fetch-depth: 0", "          fetch-depth: 1"),
        ]
        for change in changes:
            with self.subTest(change=change):
                result = self.verify_git_copr(change)
                self.assertNotEqual(result.returncode, 0, result.stdout + result.stderr)

    def test_git_copr_direct_push_trigger_is_rejected(self):
        result = self.verify_git_copr(("on:\n", "on:\n  push:\n"), "verify-triggers")
        self.assertNotEqual(result.returncode, 0, result.stdout + result.stderr)

    def test_git_copr_credentials_cannot_reach_source_build_or_verification(self):
        changes = [
            ("    runs-on: ubuntu-latest", "    env:\n      COPR_TOKEN: ${{ secrets.COPR_TOKEN }}\n    runs-on: ubuntu-latest"),
            ("          SRPM_OUTDIR:", "          COPR_TOKEN: ${{ secrets.COPR_TOKEN }}\n          SRPM_OUTDIR:"),
        ]
        for change in changes:
            with self.subTest(change=change):
                result = self.verify_git_copr(change)
                self.assertNotEqual(result.returncode, 0, result.stdout + result.stderr)

    def test_git_copr_ambiguous_sources_never_reach_submission(self):
        workflow = (SCRIPTS.parents[1] / ".github/workflows/copr-git.yml").read_text()
        step = workflow.split("      - name: Submit dev SRPM and wait for COPR\n", 1)[1]
        step = step.split("      - name: Cleanup COPR credentials", 1)[0]
        script = "\n".join(line[10:] for line in step.split("        run: |\n", 1)[1].splitlines())
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            for name in ["first.src.rpm", "second.src.rpm"]:
                (root / name).touch()
            cli = root / "copr-cli"
            cli.write_text('#!/bin/sh\ntouch "$PUBLICATION_ATTEMPT"\n')
            cli.chmod(0o755)
            config = root / "copr.conf"
            attempted = root / "attempted"
            environment = dict(os.environ, PATH=str(root) + os.pathsep + os.environ["PATH"],
                               SRPM_OUTDIR=str(root), COPR_CONFIG=str(config),
                               COPR_LOGIN="fixture-login", COPR_TOKEN="fixture-token",
                               SOURCE_SHA=SHA, CI_RUN_URL="https://example.invalid/ci",
                               PUBLICATION_ATTEMPT=str(attempted))
            result = subprocess.run(["bash", "-c", script], env=environment,
                                    capture_output=True, text=True, timeout=10)
            self.assertNotEqual(result.returncode, 0, result.stdout + result.stderr)
            self.assertFalse(attempted.exists())
            self.assertFalse(config.exists())


    def test_git_copr_superseded_source_skips_srpm_build(self):
        workflow = (SCRIPTS.parents[1] / ".github/workflows/copr-git.yml").read_text()
        step = workflow.split("      - name: Build dev SRPM without publication credentials\n", 1)[1]
        step = step.split("      - name: Submit dev SRPM", 1)[0]
        script = "\n".join(line[10:] for line in step.split("        run: |\n", 1)[1].splitlines())
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            git = root / "git"
            git.write_text('#!/bin/sh\nprintf "%s\\trefs/heads/dev\\n" "$CURRENT_SHA"\n')
            git.chmod(0o755)
            builder = root / "scripts/packaging/rpm/build-srpm.sh"
            builder.parent.mkdir(parents=True)
            builder.write_text('touch "$BUILD_ATTEMPT"\n')
            attempted = root / "built"
            output = root / "output"
            environment = dict(os.environ, PATH=str(root) + os.pathsep + os.environ["PATH"],
                               SOURCE_SHA=SHA, CURRENT_SHA="b" * 40, BUILD_ATTEMPT=str(attempted),
                               SRPM_OUTDIR=str(root), GITHUB_OUTPUT=str(output))
            for current in ("b" * 40, SHA):
                with self.subTest(current=current):
                    environment["CURRENT_SHA"] = current
                    result = subprocess.run(["bash", "-c", script], cwd=root, env=environment,
                                            capture_output=True, text=True, timeout=10)
                    self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
                    self.assertEqual(attempted.exists(), current == SHA)
                    self.assertEqual(output.exists(), current == SHA)

    def test_draft_release_cannot_reconfigure_or_submit_copr(self):
        workflow = (SCRIPTS.parents[1] / ".github/workflows/release.yml").read_text()
        step = workflow.split("      - name: Submit COPR source build\n", 1)[1]
        step = step.split("      - name: Cleanup COPR credentials", 1)[0]
        script = "\n".join(line[10:] for line in step.split("        run: |\n", 1)[1].splitlines())
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            gh = root / "gh"
            gh.write_text('#!/bin/sh\ncase "$2" in\n'
                          '  */git/ref/tags/*) printf \'{"object":{"type":"commit","sha":"%s"}}\\n\' "$SOURCE_SHA";;\n'
                          '  *) printf \'{"tag_name":"v1.5.0","draft":true,"prerelease":false}\\n\';;\nesac\n')
            cli = root / "copr-cli"
            cli.write_text('#!/bin/sh\ntouch "$PUBLICATION_ATTEMPT"\n')
            for executable in (gh, cli):
                executable.chmod(0o755)
            config, attempted = root / "copr.conf", root / "attempted"
            environment = dict(os.environ, PATH=str(root) + os.pathsep + os.environ["PATH"],
                               COPR_CONFIG=str(config), COPR_LOGIN="fixture-login", COPR_TOKEN="fixture-token",
                               SOURCE_SHA=SHA, SOURCE_TAG="v1.5.0", GITHUB_REPOSITORY=REPOSITORY,
                               PUBLICATION_ATTEMPT=str(attempted))
            result = subprocess.run(["bash", "-c", script], cwd=SCRIPTS.parents[1], env=environment,
                                    capture_output=True, text=True, timeout=10)
            self.assertNotEqual(result.returncode, 0, result.stdout + result.stderr)
            self.assertFalse(attempted.exists())
            self.assertFalse(config.exists())

    def verify_copr(self, omitted_guard=None):
        root = SCRIPTS.parents[1]
        text = (root / '.github/workflows/release.yml').read_text()
        if omitted_guard is not None:
            block = re.search(r'(?ms)^  publish-copr:\n.*?(?=^  [A-Za-z0-9_-]+:|\Z)', text)
            if block is None:
                self.fail('COPR publication job is missing')
            changed = block.group().replace(omitted_guard, 'true')
            text = text[:block.start()] + changed + text[block.end():]
        with tempfile.TemporaryDirectory() as directory:
            workflow = Path(directory) / 'release.yml'
            workflow.write_text(text)
            return subprocess.run(
                ['dotnet', 'run', '--file', str(SCRIPTS / 'CrossMacroCI.cs'),
                 '--', 'verify-security', '--repo-root', str(root),
                 '--workflow', str(workflow)],
                capture_output=True, text=True, timeout=90)

    def test_copr_publication_contract_is_accepted(self):
        result = self.verify_copr()
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)

    def test_copr_without_explicit_opt_in_is_rejected(self):
        result = self.verify_copr("github.event.inputs.publish_copr == 'true'")
        self.assertNotEqual(result.returncode, 0)

    def test_copr_requires_both_release_eligibility_guards(self):
        for guard in ["needs.build-core.outputs.can_publish_external == 'true'",
                      "needs.verify-existing-release.outputs.can_publish_external == 'true'"]:
            with self.subTest(guard=guard):
                self.assertNotEqual(self.verify_copr(guard).returncode, 0)


if __name__ == "__main__":
    unittest.main()
