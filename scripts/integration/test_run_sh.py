"""Offline runner opt-in/portability checks; fake launchers never invoke dotnet."""
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest


RUNNER = Path(__file__).with_name("run.sh")
DEVNET = Path(__file__).resolve().parents[2] / "test" / "devnet" / "devnet.sh"
TOOLS = DEVNET.with_name("tools.json")
SPEC = DEVNET.with_name("shelley-spec.json")
DEVNET_FILTER = "Category=Integration&Known!=F2&FullyQualifiedName!~DijkstraIntegrationTests&FullyQualifiedName!~BlockfrostPreprodParametersMatchCli"


class RunnerOptInTests(unittest.TestCase):
    def invoke(self, arguments, inherited_opt_in, *, with_heavy=True, packages=None, with_wallet=True, magic=None, part=None):
        with tempfile.TemporaryDirectory(prefix="chrysalis-runner-safety-") as directory:
            heavy = Path(directory) / ("heavy" if with_heavy else "dotnet")
            heavy.write_text(
                f"#!{sys.executable}\nimport json, os, sys\n"
                "print(json.dumps({'opt_in': os.environ.get('CHRYSALIS_IT_FUNDED'), 'arguments': sys.argv[1:], 'packages': os.environ.get('NUGET_PACKAGES'), 'launcher': os.path.basename(sys.argv[0]), 'dijkstra': os.environ.get('CHRYSALIS_DIJKSTRA_PROBES')}))\n"
            )
            heavy.chmod(0o755)
            environment = {
                "PATH": directory + os.pathsep + os.defpath,
                "HOME": directory,
                "CHRYSALIS_WALLET_KEY_FILE": "synthetic-wallet-path-never-opened",
                "CHRYSALIS_IT_FUNDED": inherited_opt_in,
            }
            if not with_wallet:
                environment.pop("CHRYSALIS_WALLET_KEY_FILE")
            if packages is not None:
                environment["NUGET_PACKAGES"] = packages
            if part is not None:
                environment["CHRYSALIS_DEVNET_PART"] = part
            if magic is not None:
                environment["CHRYSALIS_NETWORK_MAGIC"] = str(magic)
            output = subprocess.check_output([str(RUNNER), *arguments], env=environment, text=True, stderr=subprocess.PIPE)
            return json.loads(output)

    def test_dijkstra_sync_clears_inherited_funding_without_wallet(self):
        result = self.invoke(["--dijkstra"], "1", with_wallet=False)
        self.assertIsNone(result["opt_in"])
        self.assertEqual("1", result["dijkstra"])
        self.assertIn("Category=Integration&FullyQualifiedName~NodeToNodeSyncKeepsEveryBlockAcrossTheFork", result["arguments"])

    def test_dijkstra_funding_needs_its_explicit_flag(self):
        result = self.invoke(["--dijkstra", "--funded"], "0")
        self.assertEqual("1", result["opt_in"])
        self.assertIn("Category=Integration&FullyQualifiedName~ConwaySelfTransferKeepsTheDijkstraNodesAnswer", result["arguments"])

    def test_dijkstra_funded_flag_order_is_equivalent(self):
        forward = self.invoke(["--dijkstra", "--funded", "--no-build"], "0")
        reverse = self.invoke(["--funded", "--dijkstra", "--no-build"], "0")
        self.assertEqual(forward["arguments"], reverse["arguments"])
        self.assertEqual(forward["dijkstra"], reverse["dijkstra"])

    def test_dijkstra_uses_the_portable_launcher_and_cache(self):
        result = self.invoke(["--dijkstra"], "1", with_heavy=False, with_wallet=False)
        self.assertEqual("dotnet", result["launcher"])
        self.assertIsNone(result["opt_in"])
        self.assertTrue(result["packages"].endswith("/.nuget/packages"))

    def test_empty_launcher_uses_legacy_nounset_safe_expansion(self):
        # Current CI Bash cannot reproduce the pre-4.4 nounset-array bug. Keep
        # its portable expansion explicit, alongside the runtime fallback test.
        source = RUNNER.read_text()
        self.assertNotIn('exec "${launcher[@]}"', source)
        self.assertIn('${launcher[@]+"${launcher[@]}"}', source)

    def test_preserves_preconfigured_package_cache(self):
        result = self.invoke([], "0", packages="/synthetic/preconfigured/cache")
        self.assertEqual("/synthetic/preconfigured/cache", result["packages"])
        self.assertEqual("heavy", result["launcher"])

    def test_runs_dotnet_directly_when_heavy_is_absent(self):
        result = self.invoke([], "0", with_heavy=False)
        self.assertEqual("dotnet", result["launcher"])
        self.assertEqual("test", result["arguments"][0])

    def test_default_cache_uses_portable_home_location(self):
        result = self.invoke([], "0")
        self.assertTrue(result["packages"].endswith("/.nuget/packages"))
        self.assertIn("chrysalis-runner-safety-", result["packages"])

    def test_default_clears_inherited_funding_opt_in(self):
        self.assertIsNone(self.invoke([], "1")["opt_in"])

    def test_include_known_clears_inherited_funding_opt_in(self):
        self.assertIsNone(self.invoke(["--include-known"], "1")["opt_in"])

    def test_funded_sets_explicit_opt_in_for_this_invocation_only(self):
        result = self.invoke(["--funded"], "0")
        self.assertEqual("1", result["opt_in"])
        self.assertIn("Category=Integration&FullyQualifiedName~FundedIntegrationTests", result["arguments"])

    def test_devnet_opts_in_and_excludes_what_the_devnet_cannot_serve(self):
        result = self.invoke(["--devnet", "--no-build"], "0", magic="42")
        self.assertEqual("1", result["opt_in"])
        self.assertIsNone(result["dijkstra"])
        self.assertIn(
            "Category=Integration&Known!=F2&FullyQualifiedName!~DijkstraIntegrationTests&FullyQualifiedName!~BlockfrostPreprodParametersMatchCli",
            result["arguments"],
        )
        self.assertIn("--no-build", result["arguments"])
        self.assertEqual(["--", "--filter", "Category=Integration&Known!=F2&FullyQualifiedName!~DijkstraIntegrationTests&FullyQualifiedName!~BlockfrostPreprodParametersMatchCli"], result["arguments"][-3:])

    def test_devnet_refuses_another_network(self):
        for magic in ("1", None):
            with tempfile.TemporaryDirectory(prefix="chrysalis-runner-safety-") as directory:
                marker = Path(directory) / "ran"
                heavy = Path(directory) / "heavy"
                heavy.write_text(f"#!{sys.executable}\nfrom pathlib import Path\nPath({str(marker)!r}).write_text('ran')\n")
                heavy.chmod(0o755)
                env = {"PATH": directory + os.pathsep + os.defpath, "HOME": directory}
                if magic is not None:
                    env["CHRYSALIS_NETWORK_MAGIC"] = magic
                result = subprocess.run([str(RUNNER), "--devnet"], env=env, text=True, capture_output=True)
                self.assertEqual(2, result.returncode)
                self.assertIn("run.sh --devnet: CHRYSALIS_NETWORK_MAGIC is not the devnet's", result.stderr)
                self.assertFalse(marker.exists())

    def test_devnet_sh_keeps_a_failure_status(self):
        result = subprocess.run(["bash", str(DEVNET)], text=True, capture_output=True)
        self.assertEqual(2, result.returncode)
        self.assertIn("Usage:", result.stderr)
        self.assertNotIn("Devnet: ready", result.stdout + result.stderr)

    def test_devnet_tools_pins_are_amd64(self):
        tools = json.loads(TOOLS.read_text())
        self.assertEqual([(t["name"], t["version"]) for t in tools], [("cardano-node", "11.1.3"), ("cardano-cli", "10.13.1.0"), ("ogmios", "v7.0.0"), ("kupo", "v2.12.0")])
        self.assertEqual([t["members"] for t in tools], [{"bin/cardano-node": "cardano-node", "bin/cardano-cli": "cardano-cli"}, {"cardano-cli-x86_64-linux": "cardano-cli"}, {"bin/ogmios": "ogmios"}, {"bin/kupo": "kupo"}])
        for tool in tools:
            self.assertRegex(tool["url"], r"-(linux-amd64|x86_64-linux)\.(tar\.gz|zip)$")
            self.assertNotRegex(tool["url"], "arm64|aarch64")
            self.assertRegex(tool["sha256"], "^[0-9a-f]{64}$")

    def test_devnet_part_narrows_the_selection(self):
        part = "FundedSelfTransferMatchesCliAndIsConfirmed"
        result = self.invoke(["--devnet", "--no-build"], "0", magic="42", part=part)
        self.assertEqual(["--", "--filter", f"{DEVNET_FILTER}&FullyQualifiedName~{part}"], result["arguments"][-3:])
        self.assertEqual(["--", "--filter", "Category=Integration&Known!=F2"], self.invoke([], "0", part=part)["arguments"][-3:])

    def test_devnet_part_refuses_filter_syntax(self):
        for part in ("a|b", "a&b", "a!b", "a~b", "(a)", "a b", "a=b", "a" * 129):
            with self.subTest(part=part[:12]):
                with self.assertRaises(subprocess.CalledProcessError) as refused:
                    self.invoke(["--devnet", "--no-build"], "0", magic="42", part=part)
                self.assertEqual(2, refused.exception.returncode)
                self.assertIn("run.sh --devnet: CHRYSALIS_DEVNET_PART must be a test-name fragment", refused.exception.stderr)

    def genesis_spec_seen(self, variant):
        """Runs devnet.sh up to its genesis call with a stub cli that saves the --spec-shelley file it is given: (exit status, stderr, that file's text or None)."""
        with tempfile.TemporaryDirectory(prefix="chrysalis-devnet-variant-") as directory:
            root = Path(directory)
            cli = root / "tools" / "cardano-node" / "cardano-cli"
            cli.parent.mkdir(parents=True)
            cli.write_text(f'#!/usr/bin/env bash\nwhile [ "$#" -gt 0 ]; do [ "$1" = --spec-shelley ] && cp "$2" {str(root / "seen")!r}; shift; done\nexit 1\n')
            cli.chmod(0o755)
            (root / "ram").mkdir()
            env = {"PATH": os.environ["PATH"], "CHRYSALIS_DEVNET_VARIANT": variant}
            result = subprocess.run(["bash", str(DEVNET), str(root / "tools"), str(root / "ram"), str(root / "out"), "--", "true"], env=env, text=True, capture_output=True)
            return result.returncode, result.stderr, (root / "seen").read_text() if (root / "seen").exists() else None

    def test_devnet_variant_selects_the_genesis_spec(self):
        committed = SPEC.read_bytes()
        for variant, major in (("default", 10), ("pv11", 11)):
            with self.subTest(variant=variant):
                status, _, seen = self.genesis_spec_seen(variant)
                self.assertIsNotNone(seen)
                spec = json.loads(seen)
                self.assertEqual((status, spec["protocolParams"]["protocolVersion"]["major"], spec["networkMagic"]), (1, major, 42))
        self.assertEqual(committed, SPEC.read_bytes())

    def test_devnet_unknown_variant_is_refused_before_genesis(self):
        status, stderr, seen = self.genesis_spec_seen("pv12")
        self.assertEqual((2, None), (status, seen))
        self.assertIn("devnet.sh: unknown variant", stderr)

    def test_devnet_funds_the_rc_output(self):
        # The stub cli stops devnet.sh at the genesis call, so the funding block never runs here: this reads its text.
        lines = [line.strip() for line in DEVNET.read_text().splitlines()]
        start = lines.index('"$cli" latest transaction build \\')
        end = next(index for index in range(start, len(lines)) if lines[index].startswith("--out-file"))
        self.assertEqual(
            ['--tx-out "$addr+1000000000" \\', '--tx-out "$addr+5000000" \\', '--tx-out "$addr+2000000000000" \\'],
            [line for line in lines[start:end] if line.startswith("--tx-out")],
        )
        self.assertEqual(1, lines.count('export CHRYSALIS_IT_COLLATERAL_TXIN="$setup#1"'))

    def constitution_block(self):
        """devnet.sh's text between its two marker comments for the constitution script, which sits right after the genesis call."""
        text = DEVNET.read_text()
        begin, end = "# BEGIN constitution script (DEVNET-RC-2)\n", "# END constitution script (DEVNET-RC-2)\n"
        self.assertEqual((1, 1), (text.count(begin), text.count(end)))
        head, rest = text.split(begin)
        self.assertTrue(head.rstrip().endswith('--out-dir "$d/data" >/dev/null'))
        return rest.split(end)[0]

    def run_constitution_block(self, genesis):
        """Runs that block on sample genesis text, as devnet.sh would after its genesis call (the stub cli of genesis_spec_seen stops it earlier): (exit status, stderr, the text afterwards)."""
        with tempfile.TemporaryDirectory(prefix="chrysalis-devnet-constitution-") as directory:
            file = Path(directory) / "data" / "conway-genesis.json"
            file.parent.mkdir()
            file.write_text(genesis)
            script = "exec 3>&2\nset -euo pipefail\n" + self.constitution_block()
            result = subprocess.run(["bash", "-c", script], env={"PATH": os.environ["PATH"], "d": directory}, text=True, capture_output=True)
            return result.returncode, result.stderr, file.read_text()

    def test_devnet_gives_the_constitution_its_script(self):
        sample = '{\n  "constitution": {\n    "anchor": {"url": "", "dataHash": "00"}\n  },\n  "other": 1\n}\n'
        status, stderr, seen = self.run_constitution_block(sample)
        self.assertEqual(0, status, stderr)
        genesis = json.loads(seen)
        self.assertRegex(genesis["constitution"].pop("script"), "^[0-9a-f]{56}$")
        self.assertEqual(json.loads(sample), genesis)

    def test_devnet_refuses_a_genesis_without_one_constitution(self):
        for sample in ('{"other": 1}\n', '{\n  "constitution": {\n  },\n  "again": {\n    "constitution": {\n    }\n  }\n}\n'):
            with self.subTest(sample=sample[:8]):
                status, stderr, seen = self.run_constitution_block(sample)
                self.assertEqual((2, sample), (status, seen))
                self.assertIn("does not have exactly one constitution", stderr)


if __name__ == "__main__":
    unittest.main()
