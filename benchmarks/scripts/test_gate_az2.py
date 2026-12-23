"""AZ2 build handoff, prelude and seal-review regressions."""
import copy
import hashlib
import inspect
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tarfile
from types import SimpleNamespace
from unittest.mock import patch
import xml.etree.ElementTree as ET
import zipfile

import pytest

import gate
import gate_azure_payload
import gate_bundle as bundle
import gate_batch as batch
import gate_prelude as prelude
import gate_prepare as prepare
import gate_schedule as schedule
import gate_session as session
import gate_time as timing
from test_gate import side
from test_gate_time import probe_rule, row


MARKER = dict(schemaVersion=1, mode='build', runnerSha256='a' * 64, imageDigest='sha256:' + 'b' * 64,
              sdkSha512={'10.0.301': 'c' * 128, '11.0.100': 'd' * 128})
CAPSTONE = 'runtimes/linux-x64/native/libcapstone.so'
NATIVE_FIXTURE = 'runtimes/linux-x64/native/libfixture.so'


def deps():
    target = '.NETCoreApp,Version=v11.0'
    graph = {'Gee.External.Capstone/2.3.0': {'runtimeTargets': {CAPSTONE: dict(rid='linux-x64', assetType='native')}}}
    return dict(runtimeTarget={'name': target}, targets={target: graph}, libraries=dict.fromkeys(graph, {}))


def test_container_prepare_rejects_native_mac(tmp_path, azure, monkeypatch):
    root = tmp_path / 'root'
    monkeypatch.setattr(gate, 'REPO', root / 'project')
    monkeypatch.setattr(gate.runner, 'DOTNET_ROOT', root / 'sdk')
    monkeypatch.setattr(sys, 'platform', 'darwin')
    monkeypatch.setattr(prepare, 'checked_local', lambda **kwargs: (None, {}))
    monkeypatch.setattr(prepare, 'build', lambda *args, **kwargs: None)
    args = SimpleNamespace(build_only=True, mode='release', baseline='a', candidate='b',
                           output='benchmarks/out/container-prepared')
    with pytest.raises(ValueError, match='gcp-container'):
        prepare.command(args)


def test_container_cli_requires_canonical_guest_and_forwards_phase(tmp_path, azure, monkeypatch):
    repo = tmp_path / 'project'
    repo.mkdir()
    monkeypatch.setattr(prepare, 'CONTAINER_ROOT', tmp_path)
    monkeypatch.setattr(gate, 'REPO', repo)
    monkeypatch.setattr(sys, 'platform', 'linux')
    monkeypatch.setattr(prepare.os, 'uname', lambda: SimpleNamespace(machine='x86_64', release='fake-linux'))
    monkeypatch.chdir(repo)
    monkeypatch.delenv('WSL_DISTRO_NAME', raising=False)
    for key, path in {'DOTNET_ROOT': 'sdk/11.0.100', 'CHRYSALIS_DOTNET10_ROOT': 'sdk/10.0.301',
                      'CHRYSALIS_GATE_LOCAL': 'settings.json', 'CHRYSALIS_CONTAINER_BUILD_MARKER': 'build-marker.json',
                      'NUGET_PACKAGES': 'packages', 'CHRYSALIS_NUGET_SOURCE': 'nuget'}.items():
        monkeypatch.setenv(key, str(tmp_path / path))
    public = {key: str(tmp_path / key) for key in ('corporaRoot', 'pinnedBaseline', 'linuxDotnetRoot', 'flyPythonRoot')}
    session.save(tmp_path / 'settings.json', public)
    session.save(tmp_path / 'build-marker.json', MARKER)
    args = SimpleNamespace(build_only=True, mode='release', baseline='a', candidate='b', plan=None,
                           output='benchmarks/out/container-prepared')
    with patch.object(prepare, 'build') as build:
        for phase in ('restore', 'build'):
            monkeypatch.setenv('CHRYSALIS_CONTAINER_BUILD_PHASE', phase)
            prepare.command(args)
            build.assert_called_with(args, repo / args.output, public, marker=MARKER, phase=phase)
        monkeypatch.setenv('WSL_DISTRO_NAME', 'fake-host')
        with pytest.raises(ValueError, match='gcp-container'):
            prepare.command(args)
        args.build_only, args.from_prepared = False, repo  # import inside the guest path
        with pytest.raises(ValueError, match='launcher host'):
            prepare.command(args)


@pytest.mark.parametrize('pinned', [False, True])
def test_container_stage_reuses_restore_without_network_source(tmp_path, monkeypatch, pinned):
    (tmp_path / 'NuGet.Config').write_text(
        '<configuration><packageSources><add key="staging" value="source-packages" /></packageSources>'
        '<packageSourceMapping><packageSource key="staging"><package pattern="*" /></packageSource>'
        '</packageSourceMapping></configuration>')
    source = tmp_path / 'source'; source.mkdir()
    (source / 'global.json').write_text('{"sdk":{"version":"11.0.100"}}')
    stage = tmp_path / 'stage'; stage.mkdir()
    (stage / 'Chrysalis.Benchmarks.csproj').write_text('<Project></Project>')
    harness = stage / 'Chrysalis.Benchmarks.dll'
    sdk = '10.0.301' if pinned else '11.0.100'
    root = tmp_path / sdk
    monkeypatch.setattr(gate.runner, 'DOTNET_ROOT', tmp_path / '11.0.100')
    monkeypatch.setenv('CHRYSALIS_DOTNET10_ROOT', str(tmp_path / '10.0.301'))
    feed = tmp_path / 'feed & local'
    monkeypatch.setenv('CHRYSALIS_NUGET_SOURCE', str(feed))
    monkeypatch.setenv('NUGET_PACKAGES', str(tmp_path / 'packages'))
    config = stage / 'offline.NuGet.Config'
    calls = []
    def execute(argv, *args, **kwargs):
        gate.stage_worker(*argv[3:])
    def child(command, *, env, **kwargs):
        assert env['DOTNET_ROOT'] == str(root) and env['NUGET_PACKAGES'] == str(tmp_path / 'packages')
        assert Path(command[0]) == root / 'dotnet'
        calls.append(command)
        return 0
    info = dict(commit=gate.PIN if pinned else 'a', treeId='b')
    local = dict(pinnedBaseline='pinned')
    inputs = dict(harness={}, harnessProject='', client={}, clientProject='')
    with patch.object(gate, 'export_side', return_value=source) as export, \
         patch.object(gate.runner, 'stage', return_value=(stage, harness, None)), patch.object(gate, 'measurement_inputs', return_value=inputs), \
         patch.object(gate, 'check_pinned', return_value={'assemblySha256s': {}}), \
         patch.object(gate, 'pinned_references'), patch.object(gate, 'execute_logged', side_effect=execute), \
         patch.object(prepare, 'restore_pinned_native') as repair, \
         patch.object(gate.subprocess, 'call', side_effect=child):
        gate.stage_side(info, 'side', tmp_path, local, prepare_phase='restore')
        assert [cmd[2:6] for cmd in calls] == [
            ['restore', str(project), '--configfile', str(config)]
            for project in (stage / 'Chrysalis.Benchmarks.csproj', stage / 'client/ReplayClient.csproj')
        ]
        assert all('--source' not in cmd and cmd.count('--configfile') == 1 for cmd in calls)
        settings = ET.parse(config).getroot()
        assert settings.tag == 'configuration'
        clear, source_entry = settings.find('packageSources')
        assert clear.tag == 'clear' and source_entry.tag == 'add'
        assert set(source_entry.attrib) == {'key', 'value'} and source_entry.get('value') == str(feed)
        mapping, = settings.find('packageSourceMapping')
        assert mapping.tag == 'packageSource' and mapping.attrib == {'key': source_entry.get('key')}
        pattern, = mapping
        assert pattern.tag == 'package' and pattern.attrib == {'pattern': '*'}
        gate.stage_side(info, 'side', tmp_path, local, prepare_phase='build')
        assert export.call_count == 1 + pinned
        assert repair.call_count == int(pinned)
    assert len(calls) == 4 and all(cmd[2] == 'build' and '--no-restore' in cmd
                                   and not {'--source', '--configfile'}.intersection(cmd) for cmd in calls[2:])


def test_legacy_prepare_refuses_lost_runtime_targets_from_real_deps():
    # Native package and its BenchmarkDotNet parent projected from the archived 1.7.14 graph.
    value = prepare.json_file(Path(__file__).parent / 'testdata/az2-legacy-native.deps.json')
    prepare.validate_deps(value, 'net10.0', 'Chrysalis.Benchmarks.deps.json')
    # The direct-reference rebuild omitted the original package runtime target.
    target = value['targets'][value['runtimeTarget']['name']]
    name = next(name for name in target if name.startswith('Gee.External.Capstone/'))
    target.pop(name)
    value['libraries'].pop(name)
    with pytest.raises(ValueError, match='does not resolve Linux-x64'):
        prepare.validate_deps(value, 'net10.0', 'ReplayClient.deps.json')


def test_restore_pinned_native_keeps_managed_deps_unchanged(tmp_path, monkeypatch):
    original = Path(__file__).parent / 'testdata/az2-legacy-native.deps.json'
    source = prepare.json_file(original)
    pinned = tmp_path / 'pinned'
    pinned.mkdir()
    (pinned / 'Chrysalis.Benchmarks.deps.json').write_bytes(original.read_bytes())
    monkeypatch.setattr(prepare, 'PINNED_DEPS_SHA256', bundle.sha(original))
    graph = source['targets'][source['runtimeTarget']['name']]
    selected = graph['Gee.External.Capstone/2.3.0']['runtimeTargets']
    client = tmp_path / 'client'
    direct = copy.deepcopy(source)
    capstone = direct['targets'][source['runtimeTarget']['name']].pop('Gee.External.Capstone/2.3.0')
    direct['targets'][source['runtimeTarget']['name']]['Gee.External.Capstone/2.3.0.0'] = {'runtime': capstone['runtime']}
    direct['libraries'].pop('Gee.External.Capstone/2.3.0')
    direct['libraries']['Gee.External.Capstone/2.3.0.0'] = {'type': 'reference'}
    harness_deps = tmp_path / 'harness' / 'Chrysalis.Benchmarks.deps.json'
    session.save(harness_deps, direct)
    session.save(client / 'ReplayClient.deps.json', direct)
    assert not (client / harness_deps.name).exists()
    dll = client / 'Gee.External.Capstone.dll'
    dll.write_bytes(b'Pinned managed bytes')
    feed = tmp_path / 'feed'
    package = feed / 'gee.external.capstone/2.3.0/gee.external.capstone.2.3.0.nupkg'
    package.parent.mkdir(parents=True)
    platform_binary = b'Linux-x64 native bytes'
    with zipfile.ZipFile(package, 'w') as archive:
        archive.writestr(CAPSTONE, platform_binary)
    monkeypatch.setattr(prepare, 'PINNED_CAPSTONE_SHA256', '0' * 64)
    with pytest.raises(ValueError, match='Pinned native Capstone digest differs'):
        prepare.restore_pinned_native(client, harness_deps, pinned, feed)
    assert not (client / CAPSTONE).exists()
    monkeypatch.setattr(prepare, 'PINNED_CAPSTONE_SHA256', hashlib.sha256(platform_binary).hexdigest())
    prepare.restore_pinned_native(client, harness_deps, pinned, feed)
    assert (client / CAPSTONE).read_bytes() == platform_binary
    assert dll.read_bytes() == b'Pinned managed bytes' and prepare.json_file(harness_deps) == direct
    for name in prepare.DEPS_FILES:
        final = prepare.json_file(client / name)
        assert prepare.validate_deps(final, 'net10.0', name) == {CAPSTONE}
        assert final['targets'][source['runtimeTarget']['name']]['Gee.External.Capstone/2.3.0.0'].pop('runtimeTargets') == selected
        assert final == direct
    # Even reattesting a different .so in all portable hashes cannot substitute the pinned asset.
    def pack_legacy(path):
        members = [*prepare.DEPS_FILES, CAPSTONE]
        hashes = {name: bundle.sha(client / name) for name in members}
        prepare.pack(client, path, members, {prepare.MARKER_FILE: bundle.gate_encoded(MARKER)})
        return hashes
    tfms = dict.fromkeys(prepare.DEPS_FILES, 'net10.0')
    good = tmp_path / 'good.tar.gz'
    prepare.verify_payload(good, MARKER, tfms, expected_hashes=pack_legacy(good))
    (client / CAPSTONE).write_bytes(b'reattested substitute')
    bad = tmp_path / 'bad.tar.gz'
    with pytest.raises(ValueError, match='Pinned native Capstone digest differs'):
        prepare.verify_payload(bad, MARKER, tfms, expected_hashes=pack_legacy(bad))


def test_unrelated_suite_modules_may_lack_capstone():
    target = '.NETCoreApp,Version=v11.0'
    graph = {'Suite/1.0.0': {}}
    module = dict(runtimeTarget={'name': target}, targets={target: graph}, libraries=dict.fromkeys(graph, {}))
    prepare.validate_deps(module, 'net11.0', 'Suite.deps.json', require_capstone=False)
    with pytest.raises(ValueError, match='native assets'):
        prepare.validate_deps(module, 'net11.0', 'ReplayClient.deps.json')


@pytest.mark.parametrize('pinned', [False, True])
def test_path_map_covers_both_builds(tmp_path, pinned):
    source = tmp_path / 'source'
    source.mkdir()
    (source / 'global.json').write_text('{"sdk":{"version":"11.0.100"}}')
    staged = tmp_path / 'staged'
    staged.mkdir()
    (staged / 'Chrysalis.Benchmarks.csproj').write_text('<Project></Project>')
    harness = staged / 'Chrysalis.Benchmarks.dll'
    with patch.object(gate, 'export_side', return_value=source), \
         patch.object(gate.runner, 'stage', return_value=(staged, harness, None)), \
         patch.object(gate, 'check_pinned', return_value={'assemblySha256s': {}}), \
         patch.object(gate, 'pinned_references'), patch.object(gate, 'execute_logged'), \
         patch.object(gate, 'measurement_inputs', return_value=dict(harness={}, harnessProject='', client={}, clientProject='')):
        gate.stage_side(dict(commit=gate.PIN if pinned else 'a', treeId='b'), 'side', tmp_path,
                        dict(pinnedBaseline='pinned'))
    jobs = json.loads((tmp_path / 'build/side-staging.job.json').read_text())['commands']
    assert [item['label'] for item in jobs if f'-p:PathMap={tmp_path}=/_/' in item['command']] == ['harness-build', 'client-build']


@pytest.mark.parametrize('name', ['../../outside', '/absolute', 'a/../normalized', './a', 'C:/drive', 'a\\b'])
def test_handoff_refuses_noncanonical_paths(name):
    with pytest.raises(ValueError):
        bundle.prepared_path(name)


def test_noise_records_do_not_accept_missing_or_duplicate_rows():
    first = {'id': 'offline', 'machine': 'stub', 'design': 'long', 'sourceSeal': 'stub-seal', 'pairs': 16, 'band': .01}
    second = dict(first, id='tcp')
    assert bundle.merge_noise_records({'offline', 'tcp'}, [[first], [second]]) == {'offline': first, 'tcp': second}
    for entries in ([[first]], [[first, second], [first]]):
        with pytest.raises(ValueError):
            bundle.merge_noise_records({'offline', 'tcp'}, entries)


def observation(spec, job, counts, *, ordering=False):
    def passes(count):
        return [dict(blocks=1020 if job['replay'] != 'micro' else 16, wireBytes=9338100,
                     nsPerBlock=1_000 if job['replay'] != 'micro' else 62_500 * job['microInvocations'],
                     bytesPerBlock=0, startTimestamp=400_000_100, elapsedSinceSeriesStartNs=100, **{'pass': i})
                for i in range(1, count + 1)]
    def groups(stage, length):
        return [dict(stage=stage, passIndex=i, elapsedNs=0, delta=dict.fromkeys(session.COUNTERS, 0),
                     cumulative=dict.fromkeys(session.COUNTERS, 0)) for i in range(length + 1)]
    a, b = counts
    data = dict(runtime=spec['runtime'], warmupPasses=a, passes=b, warmupRows=passes(a), rows=passes(b),
                groupBoundaries=groups('warmup', a) + groups('measured', b), stopwatchFrequency=1_000_000_000,
                invocationsPerPass=job['microInvocations'], filter=job['filter'])
    proof = dict(ordering=dict(markReceived=1, ackSent=200_000_001)) if ordering else {}
    return dict(data=data, identity={key: spec[key] for key in prelude.IDENTITY}, seconds=1,
                marks=['MEASURED_END', 'MEASURED_START'], **proof)


def timed(root, *, ordering=True, a_pairs=0, b_pairs=2, noise=False):
    r = row(pairs=max(2, b_pairs))
    r.update(id='time/micro-demo', replay='micro', microFilter='stub', aPairs=a_pairs, bPairs=b_pairs)
    if noise:
        r.update(provider='azure', corpusId='fixture-corpus')
    d = root / 'clients'
    d.mkdir(exist_ok=True)
    (d / 'ReplayClient.dll').write_text('fixture bytes')
    for spec in r['sides'].values():
        spec.update(client='clients/ReplayClient.dll', harness='clients/Chrysalis.Benchmarks.dll',
                    dllSha256s=gate.closure_hashes(d))
    r['job'] = prepare.replay_job('micro', 'stub')
    plan, = timing.size_sessions([r], 'release', budget=10, probe=probe_rule(), prelude=True)
    plan.update(probeJob=prepare.replay_job('offline', '*'), orderingProof=prepare.ORDERING_WORK if ordering else None)
    if noise:
        plan.update(design='noise-band', repeatAllowed=False)
    return schedule.prepare(plan)


@pytest.mark.parametrize('breaking', [None, 'ordering', 'fixed', 'over-charge', 'over-calibration', 'ordering-work', 'ordering-counters', 'side-work', 'counted-work', 'marks', 'wire-type', 'reject'])
def test_worker_prelude_runs_only_after_kept_probe(tmp_path, monkeypatch, capsys, breaking):
    plan = timed(tmp_path)
    worker = schedule.worker_plan(plan)
    recipe = prelude.recipe(plan)
    workload = next(iter(recipe['rows']))
    order = []

    def fake(spec, job, destination, **kwargs):
        role = 'phase' if destination.parent.name == 'results' else 'probe' if destination.parent.name == 'probe' else destination.name
        order.append((role, job['microInvocations']))
        assert (tmp_path / 'results').is_dir()
        result = observation(spec, job, job['counts'], ordering=job.get('orderingProof'))
        if breaking == 'ordering' and role == 'ordering':
            result['ordering']['ackSent'] = 500_000_000
        if breaking == 'fixed' and role.endswith('-candidate'):
            result['data']['rows'][0]['wireBytes'] += 1
        if (breaking == 'over-charge' and role.endswith('-candidate') or
                breaking == 'over-calibration' and role.endswith('-calibration')):
            result['seconds'] = 9
        if breaking == 'ordering-work' and role == 'ordering':
            for row in result['data']['warmupRows'] + result['data']['rows']:
                row['wireBytes'] += 1
        if breaking == 'ordering-counters' and role == 'ordering':
            result['data']['groupBoundaries'][-2]['delta'][session.COUNTERS[0]] = 1
        if breaking == 'side-work' and role.endswith('-candidate'):
            for row in result['data']['warmupRows'] + result['data']['rows']:
                row['wireBytes'] += 1
        if breaking == 'marks' and role.endswith(('-candidate', '-baseline')):
            result['marks'] = ['MEASURED_START']
        if breaking == 'wire-type' and role.endswith(('-candidate', '-baseline')):
            for row in result['data']['warmupRows'] + result['data']['rows']:
                row['wireBytes'] = False
        if breaking == 'counted-work' and role == 'phase':
            for row in result['data']['warmupRows'] + result['data']['rows']:
                row['wireBytes'] += 1
        return result

    monkeypatch.setenv('P2_MACHINE_CREATED_UNIX', str(int(timing.time.time())))
    monkeypatch.setattr(timing.session, 'member', fake)
    monkeypatch.setattr(timing, 'probe_result', lambda records, rule: dict(decision='rejected' if breaking == 'reject' else 'kept', cv=.01, lag1=.02))
    if breaking == 'reject':
        monkeypatch.setattr(timing.session, 'host_fingerprint', lambda: {'processorCount': 3, 'model name': None})
    flushes = []
    monkeypatch.setattr(timing, 'print', lambda *args, **options: (flushes.append(options.get('flush')), print(*args, **options)), raising=False)
    ok = timing.run(tmp_path, worker, tmp_path / 'results', prelude=recipe)
    out, err = capsys.readouterr()
    lines = out.splitlines()
    assert flushes == [True] * len(lines)
    assert lines[0] == f"gate: start provider fly region iad cutoff {worker['measurementCutoffSeconds']}"
    assert lines[1] == 'gate: host processors 3 model None' if breaking == 'reject' else lines[1].startswith('gate: host processors ')
    assert lines[2] == f"gate: probe {'rejected' if breaking == 'reject' else 'kept'} cv 0.0100 lag1 0.0200"
    assert lines[-1].startswith(f'gate: end exitCode {0 if ok else 2} seconds ') and ('Traceback' in err) == (not ok)
    calibration = f'calibration seconds {9 if breaking == "over-calibration" else 1}.0000 invocations 10 allowance 8'
    assert (f'gate: prelude {workload} {calibration}' in lines) == (breaking != 'reject')
    if breaking in (None, 'over-charge'):
        side = f'candidate seconds {9 if breaking else 1}.0000 projection {13.8 if breaking else 6.8:.4f} allowance 8'
        assert f'gate: prelude {workload} {side}' in lines
    assert ('gate: stopped: Prelude process exceeds sealed charge' in lines) == (breaking == 'over-charge')
    assert any(line.startswith('gate: stopped: ') for line in lines) == (not ok)
    block = f"gate: block {worker['blocks'][0]['workload']} members "
    assert any(line.startswith(block) for line in lines) == (breaking in (None, 'counted-work'))
    assert ok == (breaking in (None, 'reject'))
    assert all(role == 'probe' for role, _ in order[:16])
    if breaking == 'reject':
        assert len(order) == 16 and not (tmp_path / 'prelude').exists()
    elif breaking == 'over-calibration':
        assert order[16:] == [(workload + '-calibration', 16)]
        assert not (tmp_path / 'prelude/applied.json').exists()
    else:
        assert order[16:21] == [(workload + '-calibration', 16), (workload + '-sizing', 10),
                                (workload + '-baseline', 20), (workload + '-candidate', 20), ('ordering', 16)]
        if breaking is None:
            assert all(role == 'phase' and count == 20 for role, count in order[21:])
            assert len(order) == 25
            assert json.loads((tmp_path / 'prelude/applied.json').read_text())[workload]['microInvocations'] == 20
        elif breaking == 'counted-work':
            assert len(order) == 22
        else:
            assert len(order) == 21
    with pytest.raises(FileExistsError):
        timing.run(tmp_path, worker, tmp_path / 'results', prelude=recipe)


# Run 3, session 2 on Azure (21 Nov 2026), per micro row: the calibration (seconds, measured ns per block, blocks),
# then each side (seconds, warm-up ns per block, measured ns per block, blocks).
RUN3_PRELUDE = {
    'hashing': ((0.1586, 1217.2, 6224), (0.1617, 1760.5, 1209.6, 8558), (0.1652, 1764.8, 1218.4, 8558)),
    'signing': ((0.1374, 65046.3, 64), (0.1454, 71775.9, 64365.2, 156), (0.1451, 70662.8, 64561.4, 156)),
    'transactions': ((0.1773, 76704.1, 96), (0.1892, 295248.9, 80400.8, 132), (0.1911, 300685.5, 80326.6, 132)),
    'plutus': ((1.7171, 471306.1, 1344), (0.3560, 1684311.3, 1204504.0, 84), (0.3553, 1679091.9, 1197978.6, 84)),
    'encoding': ((1.6670, 69460.8, 6800), (0.6025, 122430.8, 115241.6, 425), (0.6300, 126364.5, 117111.3, 425)),
    'n2c': ((0.1152, 2509.0, 64), (0.1296, 4252.3, 2308.0, 3988), (0.1290, 4343.3, 2379.1, 3988)),
}


def run3_record(spec, job, seconds, warm, measured, blocks):
    record = observation(spec, job, (1, 1))
    for item, ns in zip(record['data']['warmupRows'] + record['data']['rows'], (warm, measured)):
        item.update(nsPerBlock=ns, blocks=blocks)
    return dict(record, seconds=seconds)


def test_run3_prelude_refused_at_six_seconds_passes_at_catalogue_allowances(tmp_path):
    plan = timed(tmp_path, ordering=False)
    worker, recipe = schedule.worker_plan(plan), prelude.recipe(plan)
    (name, row), = recipe['rows'].items()
    job, specs = worker['workloads'][name], {role: worker['builds'][build] for role, build in row['builds'].items()}
    charges = json.loads((gate.GATE / 'gated.json').read_text())['time'].get('chargeSeconds', {})
    # Run 7 warm pass seconds at inv0 (RUN8 D1 table): every row refused at 6 s, passes catalogue charge with 1.15 margin.
    run7_warm = {'hashing': .00949, 'signing': .00431, 'transactions': .00335, 'plutus': .03805, 'encoding': .02255, 'n2c': .00350}
    refused, short = set(), set()
    for key, ((seconds, ns, blocks), *sides) in RUN3_PRELUDE.items():
        calibration = run3_record(specs['baseline'], job, seconds, ns, ns, blocks)
        inv0 = bundle.calibrate_micro(calibration['data']['rows'][0], bundle.MICRO_PROBE_INVOCATIONS)
        warm = run7_warm[key]
        sizing = observation(specs['baseline'], dict(job, microInvocations=inv0), (180, 60))
        for item in sizing['data']['warmupRows'] + sizing['data']['rows']:
            item.update(nsPerBlock=warm * 1e9 / blocks, blocks=blocks)
        sizing['seconds'] = min(1.5, seconds)
        got_warm, new_inv = bundle.calibrate_micro_warm(sizing['data']['rows'], inv0)
        sized = dict(job, microInvocations=new_inv)
        raw = {f'{name}-{role}.json': run3_record(specs[role], sized, *side) for role, side in zip(('baseline', 'candidate'), sides)}
        projection = max(bundle.micro_warm_process_seconds(item['seconds'], got_warm, inv0, new_inv)
                         for item in raw.values())
        raw[name + '-calibration.json'] = calibration
        raw[name + '-sizing.json'] = sizing
        allowance = charges.get('time/micro-' + key, 8)
        for green, charge in enumerate((6, allowance)):
            try:
                prelude.derive(dict(recipe, rows={name: dict(row, chargeSeconds=charge)}), worker, raw)
            except ValueError as error:
                assert str(error) == prelude.CHARGE_EXCEEDED, key
                (short if green else refused).add(key)
        if allowance < 1.15 * projection:
            short.add(key)
    assert (refused, short) == (set(RUN3_PRELUDE), set())
    # Both sessions through the tracked noise-records plan: select_rows, then time_plans (time_rows and size_sessions).
    config = prepare.azure_config(json.loads((gate.GATE / 'gated.json').read_text()))
    config['time']['noise']['Standard_F8als_v7'] = {}
    audit = json.loads((gate.REPO / 'benchmarks/Chrysalis.Benchmarks/audit-allocations.json').read_text())
    entries = json.loads((gate.GATE / 'plans/noise-records.json').read_text())
    selected = gate.select_rows(SimpleNamespace(mode='release', plan=None, only=None), config, audit, plan_entries=entries)
    seal = dict(gated=config, mode='release', noiseRecords=True, sessionPerRow=False, orderingProof=False,
                rows=[dict(item, sides=dict(baseline=side(), candidate=side())) for item in selected])
    sessions = [[plan[key] for key in ('rawSeconds', 'destroyGuardSeconds', 'measurementCutoffSeconds', 'limitUsd')]
                for plan in prepare.time_plans(seal)]
    assert sessions == [[1518, 2574, 2229, .6306], [4836, 6390, 6045, 1.2824]]


def test_repeat_builder_and_verifier_rehash_kept_parent_archive(tmp_path, monkeypatch):
    parent = tmp_path / 'gate-parent'; parent.mkdir()
    child = tmp_path / 'gate-child'; (child / 'input').mkdir(parents=True)
    plan = timed(parent, ordering=False)
    worker = schedule.worker_plan(plan)
    def fake(build, workload, _destination, counts, **options):
        job = dict(worker['workloads'][workload])
        if 'invocations' in options:
            job['microInvocations'] = options['invocations']
        return observation(worker['builds'][build], job, counts)
    recipe = prelude.recipe(plan)
    prelude.execute(recipe, worker, parent / 'prelude', fake)
    run = parent / 'time/runs/fixture'; run.mkdir(parents=True)
    result_path = run / 'results.tar.gz'
    def write_results():
        with tarfile.open(result_path, 'w:gz') as output:
            output.add(parent / 'prelude', arcname='prelude')
        return bundle.sha(result_path)
    first_archive = write_results()
    records = [dict(session=0, phase='first', decision='kept', app='fixture', archiveSha256=first_archive)]
    session.save(parent / 'time/draws.json', records)
    source = child / 'input/session-0.tar.gz'
    prepare.pack(child, source, [], {'plan.json': bundle.gate_encoded(worker), 'prelude.json': bundle.gate_encoded(recipe)})
    seal = dict(mode='release', timePlans=[plan], files={'input/session-0.tar.gz': bundle.sha(source)})
    original = gate.write_seal(parent, seal)
    seal['retryOf'] = dict(kind='repeat', originalSealId=original, parent=parent.name,
                           firstArchiveSha256=first_archive, repeatIds=[plan['rows'][0]['id']])
    monkeypatch.setattr(timing, 'session_outcome', lambda *args, **kwargs: ('repeat', seal['retryOf']['repeatIds']))
    name = 'input/repeat-0.tar.gz'
    bundle.make_repeat(child, seal, 0, plan['rows'], name)
    assert 'prelude.json' not in prepare.archive_members(child / name)
    assert bundle.verified_bundle(child, seal, name) == (child / name).read_bytes()
    workload = next(iter(recipe['rows']))
    raw_path = parent / f'prelude/raw/{workload}-calibration.json'
    changed = json.loads(raw_path.read_text()); changed['data']['rows'][0]['nsPerBlock'] *= 2
    session.save(raw_path, changed)
    new_hash = write_results()
    for command in (lambda: bundle.make_repeat(child, seal, 0, plan['rows'], name),
                    lambda: bundle.verified_bundle(child, seal, name)):
        with pytest.raises(ValueError, match='archive changed'):
            command()
        records[0]['archiveSha256'] = new_hash
        session.save(parent / 'time/draws.json', records)
        with pytest.raises(ValueError, match='binding changed'):
            command()
        records[0]['archiveSha256'] = first_archive
        session.save(parent / 'time/draws.json', records)


@pytest.fixture
def azure(monkeypatch):
    # Keep AZ1's real shared resolver and file inventories; substitute only its release marker pin.
    def validate(value, expected=None):
        if value != MARKER or expected is not None and value != expected:
            raise ValueError('Missing or untrusted build marker')
        return value
    monkeypatch.setattr(gate_azure_payload, 'validate_build_marker', validate)
    settings = timing.PROVIDERS['azure']
    return settings


def fake_inputs(root):
    def write(name, value='fixture'):
        path = root / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(value)
        return bundle.sha(path)
    for prefix, name in [('runtime', 'dotnet'), ('python', 'bin/python3.12')]:
        session.save(root / prefix / 'sha256.json', {name: write(f'{prefix}/{name}')})
        (root / prefix / name).chmod(0o755)
    session.save(root / 'pinned/closure.json', dict(commit=gate.PIN, assemblySha256s={'Pinned.dll': write('pinned/Pinned.dll')}))
    session.save(root / 'corpus/capture/sha256.json', {name: write(f'corpus/capture/{name}')
                 for name in ('capture.json', 'server-to-client.bin', 'client-to-server.bin')})
    write('corpus/range.json', '{}')
    scripts = {*prepare.host_files(), *prepare.guest_files()}
    for name in scripts:
        write('repo/benchmarks/scripts/' + name)
    session.save(root / f'repo/{prepare.FIXTURES}/sha256.json', {'fixtures/data.cbor': write(f'repo/{prepare.FIXTURES}/fixtures/data.cbor')})
    session.save(root / f'repo/{prepare.FIXTURES}/audit-allocations.json', {'rows': {}})
    return dict(corporaRoot=str(root / 'corpus'), pinnedBaseline=str(root / 'pinned'),
                linuxDotnetRoot=str(root / 'runtime'), flyPythonRoot=str(root / 'python'))


def fake_container(root, monkeypatch, *, mode='release', kind='controls', noise=False, only_bytes=False, commit='a', missing_native=False,
                   baseline_commit='b' * 40, micro_filter='demo-filter'):
    local = fake_inputs(root)
    monkeypatch.setattr(gate, 'REPO', root / 'repo')
    monkeypatch.setattr(gate, 'GATE', root / 'repo/benchmarks/gate')
    az_machine = timing.PROVIDERS['azure']['machine']
    az_noise = {} if noise else {az_machine: {
        row_id: dict(band=0.01, design='long', machine=az_machine, sourceSeal='a' * 64)
        for row_id in ('time/micro-demo', 'time/preprod-offline')}}
    config = dict(defaults={'change': dict(design='long', timePairs={}), 'release': dict(design='long'), 'timePairs': 16},
                  direct={}, replays=['offline'], areas={'fixture': {'time': ['time/micro-*']}},
                  time=dict(noise=az_noise, probe=probe_rule(), option=2, required=['time/micro-demo', 'time/preprod-offline'],
                            micro={'demo': micro_filter}, platform={'provider': 'fly'}))
    if only_bytes:
        config['defaults'][mode]['replayPairs'] = 16
    session.save(gate.GATE / 'gated.json', config)
    plan = gate.REPO / 'selection.json'
    entries = [{'id': 'replay/offline/steady'}] if only_bytes else [{'id': 'time/micro-demo'}, {'id': 'time/preprod-offline'}]
    session.save(plan, dict(entries=entries, noiseRecords=noise, areas=['fixture'] if kind.startswith('batch') else []))

    def stages(args, output, rows, local, *, phase):
        if phase == 'restore':
            return
        assert set(local) == {'corporaRoot', 'pinnedBaseline', 'linuxDotnetRoot', 'flyPythonRoot'}
        arms = []
        for i, sha in enumerate((baseline_commit, commit * 40)):
            dest = output / f'arm-{i}'; dest.mkdir()
            for dll in ('ReplayClient.dll', 'Chrysalis.Benchmarks.dll', 'BenchmarkDotNet.dll'):
                (dest / dll).write_text('harness' if dll != 'ReplayClient.dll' else sha[0])
            (dest / 'ReplayClient.runtimeconfig.json').write_text('{}')
            for name in ('ReplayClient', 'Chrysalis.Benchmarks'):
                graph = deps()
                if name == 'ReplayClient':
                    package = 'Fixture.Native/1.0.0'
                    graph['libraries'][package] = {}
                    graph['targets'][graph['runtimeTarget']['name']][package] = {
                        'runtimeTargets': {NATIVE_FIXTURE: dict(rid='linux-x64', assetType='native')}}
                session.save(dest / (name + '.deps.json'), graph)
            for name in (CAPSTONE, NATIVE_FIXTURE):
                if not (missing_native and name == NATIVE_FIXTURE):
                    path = dest / name
                    path.parent.mkdir(parents=True, exist_ok=True)
                    path.write_bytes(name.encode())
            (dest / CAPSTONE).with_name('libnot_selected.so').write_bytes(b'exclude me')
            arms.append(dict(commit=sha, treeId=sha, sdk='11.0.100', runtime='11.0.0', tfm='net11.0',
                             client=str(dest / 'ReplayClient.dll'), harness=str(dest / 'Chrysalis.Benchmarks.dll'),
                             dllSha256s=gate.closure_hashes(dest)))
        left, right = arms
        left['previousAlpha'] = False
        for item in rows:
            item['sides'] = dict(baseline=gate.public_side(left), candidate=gate.public_side(right))
        return {args.baseline: left, args.candidate: right}, left, right

    monkeypatch.setattr(gate, 'stage_rows', stages)
    monkeypatch.setattr(prepare, 'micro_probes', lambda side, selector: ['DemoBench.Method'])
    if noise and hasattr(prepare, 'rehearse_case'):
        monkeypatch.setattr(prepare, 'rehearse_case', stub_rehearsal_case)
        monkeypatch.setattr(prepare, 'rehearsal_checks', lambda c, a, p, o: dict(
            checks={'ok': o['exitCode'] == (0 if c == 'pass' else 2)},
            status={'exitCode': o['exitCode'], 'probe': 'kept', 'completedAllDeclaredRounds': c == 'pass', 'reason': None if c == 'pass' else prelude.CHARGE_EXCEEDED},
            artefacts=['archive', 'sha256', 'status']))
    if only_bytes:
        replay = dict(id='replay/offline/steady', replay='offline', window='steady')
        corpus = gate.corpus_identity(replay, local)
        key = '|'.join(('offline', 'long', 'steady', '11.0.0', corpus))
        session.save(gate.GATE / 'bands/frozen.json', dict(key=key, row=replay['id'], replay='offline',
                     design='long', window='steady', runtime='11.0.0', corpusId=corpus, purpose='baseline-noise',
                     pairs=10, absoluteNoiseBandBytes=16))
    args = SimpleNamespace(mode=mode, plan=plan, seal_kind=kind, ordering_proof=False, baseline=baseline_commit, candidate=commit * 40, only=None)
    def build(output):
        stage = prepare.build(args, output, local, marker=MARKER, phase='restore')
        assert not output.exists() and (stage / 'restore.json').exists()
        with pytest.raises(ValueError, match='request changed'):
            prepare.build(args, output, local, marker=dict(MARKER, runnerSha256='e' * 64), phase='build')
        try:
            return prepare.build(args, output, local, marker=MARKER, phase='build')
        finally:
            shutil.rmtree(stage)
    build.request = dict(kind='prepare', mode=mode, baseline=args.baseline, candidate=args.candidate,
                         sealKind=kind, plan='selection.json', planSha256=bundle.sha(plan), **TOOLING)
    fake_tooling(monkeypatch, gate.REPO)
    # The arms' tree ids exist in no repository here, so the one numstat call of portable_plan gets an empty answer;
    # every other call goes to the git that fake_tooling installed.
    tooling_git = gate.git
    monkeypatch.setattr(gate, 'git', lambda *args, **kwargs: '' if args[:2] == ('diff', '--numstat') else tooling_git(*args, **kwargs))
    return local, build


def test_transaction_micro_cohort_is_exact():
    config = json.loads((gate.GATE / 'gated.json').read_text())
    assert config['time']['micro']['transactions'].split(',') == [
        'TxBench.SimpleBuildSign', 'TxBench.SimpleBuildFeeSign', 'TxBench.ScriptBuildFeeSign',
        'TxBench.ScriptFee', 'TxBench.ScriptFeeLoop', 'TxBench.LinearFee',
    ]


@pytest.mark.parametrize('pinned', [False, True])
def test_micro_probe_launch(tmp_path, monkeypatch, pinned):
    sdk10, sdk11 = tmp_path / 'sdk10', tmp_path / 'sdk11'
    sdk, runtime = (sdk10, '10.0.9') if pinned else (sdk11, '11.0.0')
    monkeypatch.setenv('CHRYSALIS_DOTNET10_ROOT', str(sdk10))
    monkeypatch.setenv('AZ2_TEST_SECRET_CANARY', 'fixture')
    monkeypatch.setattr(gate.runner, 'DOTNET_ROOT', sdk11)
    client = tmp_path / 'ReplayClient.dll'
    side = dict(commit=gate.PIN if pinned else 'candidate', runtime=runtime, client=str(client))
    reply = '["A.b"]'
    def launch(argv, *, cwd, env, stderr, text, timeout):
        assert argv == [sdk / 'dotnet', '--fx-version', runtime, client, 'micro-probes', 'A.b']
        assert cwd == client.parent and env == dict(session.environment({}), DOTNET_ROOT=str(sdk))
        assert 'AZ2_TEST_SECRET_CANARY' not in env
        if isinstance(reply, subprocess.CalledProcessError):
            raise reply
        return reply
    monkeypatch.setattr(prepare.subprocess, 'check_output', launch)
    assert prepare.micro_probes(side, 'A.b') == ['A.b']
    for reply in ('{}', '[]', '["b"]', '["A.b","A.b"]', 'not JSON'):
        with pytest.raises(ValueError):
            prepare.micro_probes(side, 'A.b')
    reply = subprocess.CalledProcessError(1, 'fixture', stderr='missing method')
    with pytest.raises(ValueError, match='missing method'):
        prepare.micro_probes(side, 'A.b')


@pytest.mark.parametrize('pinned', [[], ['TxBench.SimpleBuildSign'], ['TxBench.FeeTransfer', 'TxBench.SimpleBuildSign']])
def test_container_refuses_paired_micro_method_mismatch(tmp_path, azure, monkeypatch, pinned):
    _, build = fake_container(tmp_path, monkeypatch, baseline_commit=gate.PIN, micro_filter='TxBench.*')
    candidate = ['TxBench.SimpleBuildSign', 'TxBench.FeeTransfer']
    monkeypatch.setattr(prepare, 'micro_probes', lambda side, selector: pinned if side['commit'] == gate.PIN else candidate)
    output = tmp_path / 'prepared'
    with pytest.raises(ValueError, match='time/micro-demo.*pinned baseline'):
        build(output)
    assert not output.exists()


def replace_session(directory, seal, mutate, *, prelude_override=None, number=0):
    path = directory / f'input/session-{number}.tar.gz'
    with tarfile.open(path) as stream:
        modes = {item.name: item.mode for item in stream}
        members = {name: stream.extractfile(name).read() for name in modes}
    for key in ('plan.json', 'prelude.json', 'bundle-manifest.json'):
        members.pop(key)
    mutate(members)
    plan = seal['timePlans'][number]
    plan['inputSha256'] = {name: hashlib.sha256(data).hexdigest() for name, data in members.items()}
    schedule.prepare(plan)
    members['plan.json'] = bundle.gate_encoded(schedule.worker_plan(plan))
    if prelude_override is not False:
        members['prelude.json'] = bundle.gate_encoded(prelude_override or prelude.recipe(plan))
    path.unlink()
    import tempfile
    with tempfile.TemporaryDirectory(dir=directory.parent) as temp:
        root = Path(temp)
        for name, content in members.items():
            file = root / name
            file.parent.mkdir(parents=True, exist_ok=True)
            file.write_bytes(content)
            file.chmod(modes.get(name, 0o644))
        prepare.pack(root, path, sorted(members), {})


def test_container_pack_preserves_only_selected_native_assets(tmp_path, azure, monkeypatch):
    _, build = fake_container(tmp_path / 'project', monkeypatch)
    path = build(tmp_path / 'prepared')
    seal = prepare.json_file(path / 'plan.json')
    for number, plan in enumerate(seal['timePlans']):
        expanded = prepare.archive_members(path / f'input/session-{number}.tar.gz')
        arms = {schedule.build_id(spec) for row in plan['rows'] for spec in row['sides'].values()}
        natives = {f'clients/{build_id}/{name}': hashlib.sha256(name.encode()).hexdigest()
                   for build_id in arms for name in (CAPSTONE, NATIVE_FIXTURE)}
        assert {name: sha for name, sha in expanded.items() if '/runtimes/' in name} == natives
        assert all(plan['inputSha256'][name] == sha for name, sha in natives.items())


def test_container_pack_refuses_missing_native_asset(tmp_path, azure, monkeypatch):
    _, build = fake_container(tmp_path / 'project', monkeypatch, missing_native=True)
    path = tmp_path / 'prepared'
    with pytest.raises(ValueError, match='Missing staged native asset'):
        build(path)
    assert not (path / 'prepared.json').exists()


@pytest.mark.parametrize('fault', ['absent', 'wrong-hash'])
def test_container_import_requires_native_members_at_bound_hashes(tmp_path, azure, monkeypatch, fault):
    local, build = fake_container(tmp_path / 'project', monkeypatch)
    path = build(tmp_path / 'prepared')
    plan = prepare.json_file(path / 'plan.json')
    verified = copy.deepcopy(plan)
    _, payload = prepare.inputs(local)
    def mutate(members):
        name = next((name for name in members if name.endswith('/' + NATIVE_FIXTURE)), None)
        if name and fault == 'absent':
            members.pop(name)
        if name and fault == 'wrong-hash':
            members[name] = b'changed native bytes'
    replace_session(path, plan, mutate)
    # For absence even a self-consistently reattested archive/plan cannot pass.
    with pytest.raises(ValueError, match='Missing packed native asset' if fault == 'absent' else 'Native asset digest differs'):
        prepare.verify_timing(path, plan if fault == 'absent' else verified, payload, host_hashes=prepare.json_file(path / 'prepared.json')['files'])


@pytest.mark.parametrize('defect', ['missing-marker', 'different-marker', 'missing-deps', 'mac-deps', 'arm64-deps', 'no-capstone'])
def test_container_prepare_rejects_reattested_payload(tmp_path, azure, monkeypatch, defect):
    local, build = fake_container(tmp_path / 'project', monkeypatch)
    path = build(tmp_path / 'prepared')
    plan = prepare.json_file(path / 'plan.json')
    _, payload = prepare.inputs(local)
    def mutate(members):
        if defect == 'missing-marker':
            members.pop('container-build.json', None)
            return
        if defect == 'different-marker':
            members['container-build.json'] = bundle.gate_encoded(dict(MARKER, runnerSha256='e' * 64))
            return
        name = next(name for name in members if name.endswith('/ReplayClient.deps.json'))
        old = members.pop(name)
        if defect == 'no-capstone':
            altered = json.loads(old)
            package = 'Gee.External.Capstone/2.3.0'
            altered['targets'][altered['runtimeTarget']['name']].pop(package)
            altered['libraries'].pop(package)
            members[name] = bundle.gate_encoded(altered)
        if defect in ('mac-deps', 'arm64-deps'):
            members[name] = (old.replace(b'linux-x64', b'osx-arm64').replace(b'.so', b'.dylib') if defect == 'mac-deps'
                             else old.replace(b'linux-x64', b'linux-arm64'))
    replace_session(path, plan, mutate)
    with pytest.raises(ValueError, match='marker' if defect.endswith('-marker') else r'\.deps\.json'):
        prepare.verify_timing(path, plan, payload, host_hashes=prepare.json_file(path / 'prepared.json')['files'])


@pytest.mark.parametrize('extra', ['unselected.so', 'unexpected.json'])
def test_import_verifier_refuses_unselected_flat_files(tmp_path, azure, monkeypatch, extra):
    local, build = fake_container(tmp_path / 'project', monkeypatch)
    path = build(tmp_path / 'prepared')
    plan = prepare.json_file(path / 'plan.json')
    _, payload = prepare.inputs(local)
    def add(members):
        name = next(name for name in members if name.endswith('/ReplayClient.deps.json'))
        members[name.rsplit('/', 1)[0] + '/' + extra] = b'unselected'
    replace_session(path, plan, add)
    with pytest.raises(ValueError, match='Unrecognized packed input'):
        prepare.verify_timing(path, plan, payload, host_hashes=prepare.json_file(path / 'prepared.json')['files'])


@pytest.mark.parametrize('noise,only_bytes', [(False, False), (True, False), (False, True)])
def test_pc_handoff_never_measures_and_checks_live_budget(tmp_path, azure, monkeypatch, noise, only_bytes):
    def forbidden(*args, **kwargs):
        pytest.fail('Build/import entered the measuring boundary')
    for module, names in ((session, ('member', 'monitored_process')), (timing, ('run',)), (gate, ('execute_job',))):
        for name in names:
            monkeypatch.setattr(module, name, forbidden)
    fetched = tmp_path / 'mbp-results'
    # Two fake container runs transfer independently prepared folders to the PC.
    folders = [fetched_prepared(fetched, letter) for letter in 'ab']
    for folder in folders:
        _, build = fake_container(tmp_path / folder.parent.name, monkeypatch, noise=noise, only_bytes=only_bytes,
                                  kind='noise' if noise else 'controls')
        build(folder)
        completion_receipt(folder, request=build.request)
    assert (folders[0] / 'prepared.json').read_bytes() == (folders[1] / 'prepared.json').read_bytes()
    settings, local = completion_settings(tmp_path, monkeypatch)
    def check_local(seal):
        assert bundle.sha(settings) == seal['files']['input/azure-local.json'], 'Settings changed since seal'
    monkeypatch.setattr(bundle, 'checked_azure_local', check_local, raising=False)
    budget = {'room': False}
    def check_budget(actual, seal, go):
        assert actual == local and not (gate.REPO / 'benchmarks/out' / 'seal.json').exists()
        assert prepare.SHA.fullmatch(go) and seal['programStopUsd'] == 40
        if not budget['room']:
            raise ValueError('Moved ledger')
    def import_dir(name):
        if name in folders:
            completion_receipt(name, request=build.request)  # Reattest before testing the independent inner checks.
        return prepare.import_prepared(name, fetched=fetched, settings=settings, local=local,
                                       check_cli=lambda path: '2.3.4', check_budget=check_budget)
    folder = folders[0]
    with pytest.raises(ValueError, match='under work/mbp-results'):
        import_dir(tmp_path / 'elsewhere')
    if not only_bytes:
        with pytest.raises(ValueError, match='Moved ledger'):
            import_dir(folder)
        assert not list((gate.REPO / 'benchmarks/out').glob('gate-*'))
    extra = folder / 'extra.json'
    extra.write_text('{}')
    with pytest.raises(ValueError, match='missing, changed or extra'):
        import_dir(folder)
    extra.unlink()
    portable = folder / 'prepared.json'
    manifest = json.loads(portable.read_text())
    for bad in (None, {'mode': 'build'}, dict(MARKER, runnerSha256='f' * 64)):
        tampered = dict(manifest)
        if bad is None:
            tampered.pop('buildMarker')
        else:
            tampered['buildMarker'] = bad
        session.save(portable, tampered)
        with pytest.raises(ValueError, match='build marker'):
            import_dir(folder)
    session.save(portable, manifest)
    plan_path = folder / 'plan.json'
    original = prepare.json_file(plan_path)
    session.save(plan_path, dict(original, buildMarker=dict(MARKER, runnerSha256='e' * 64)))
    session.save(portable, dict(manifest, files=dict(manifest['files'], **{'plan.json': bundle.sha(plan_path)})))
    with pytest.raises(ValueError, match='marker differs'):
        import_dir(folder)
    session.save(plan_path, original)
    session.save(portable, manifest)
    suite = folder / 'input/suite.tar.gz'
    for items, error in (({}, 'archive build marker'), ({'container-build.json': bundle.gate_encoded(MARKER)}, 'AZ3 importer')):
        prepare.pack(folder, suite, [], items)
        session.save(portable, dict(manifest, files=dict(manifest['files'], **{'input/suite.tar.gz': bundle.sha(suite)})))
        with pytest.raises(ValueError, match=error):
            import_dir(folder)
        suite.unlink()
    session.save(portable, manifest)
    session.save(portable, dict(manifest, files=dict(manifest['files'], **{'/absolute': 'a' * 64})))
    with pytest.raises(ValueError, match='Noncanonical'):
        import_dir(folder)
    session.save(portable, manifest)
    plan = folder / 'plan.json'; original = plan.read_bytes()
    plan.write_text('{}')
    with pytest.raises(ValueError, match='missing, changed or extra'):
        import_dir(folder)
    plan.write_bytes(original)
    budget['room'] = True
    if not only_bytes:
        archive = folder / 'input/session-0.tar.gz'
        original_archive = archive.read_bytes()
        for name in ('container-build.json', 'dotnet/dotnet', 'scripts/gate.py', 'prelude.json'):
            sealed = prepare.json_file(plan)
            def change_archive(members):
                if name == 'container-build.json':
                    members.pop(name)
                elif name != 'prelude.json':
                    members[name] = b'changed with all enclosing hashes refreshed'
            replace_session(folder, sealed, change_archive, prelude_override={'changed': True} if name == 'prelude.json' else None)
            session.save(plan, sealed)
            session.save(portable, dict(manifest, files=dict(manifest['files'], **{
                'input/session-0.tar.gz': bundle.sha(archive), 'plan.json': bundle.sha(plan)})))
            with pytest.raises(ValueError):
                import_dir(folder)
            assert not list((gate.REPO / 'benchmarks/out').glob('gate-*'))
            archive.write_bytes(original_archive)
            plan.write_bytes(original)
            session.save(portable, manifest)
    output = import_dir(folder)
    seal = gate.read_seal(output)
    assert all(plan['design'] == 'noise-band' for plan in seal['timePlans']) if noise else not seal['noiseRecords']
    assert bool(seal['timePlans']) == (not only_bytes)
    assert seal['payloadManifests']['dotnet/dotnet'] == bundle.sha(Path(tmp_path / folders[0].parent.name / 'runtime' / 'dotnet'))
    if noise:
        assert {'rehearsal/acceptance.json', 'rehearsal/fail/diagnostic-only.json',
                *(f'rehearsal/{c}/{n}' for c in ('fail', 'pass') for n in ('results.tar.gz', 'results.sha256', 'verdict.json'))} <= set(manifest['files'])
        assert not any(n.startswith('rehearsal/') for n in seal['files']) and not (output / 'rehearsal').exists()
        for number, plan in enumerate(seal['timePlans']):
            rows = [dict(id=row['id'], band=.01, machine=azure['machine'], design='long', sourceSeal=bundle.sha(output / 'seal.json'),
                         baseline=row['sides']['baseline'], pairs=row['aPairs'], counts=plan['counts'], corpusId=row['corpusId']) for row in plan['rows']]
            session.save(output / f'time/{number}-noise-records.json', rows)
        assert set(bundle.finish_noise_records(output, seal)) == {'time/micro-demo', 'time/preprod-offline'}
        session.save(output / 'time/0-noise-records.json', [])
        with pytest.raises(ValueError, match='Missing'):
            bundle.finish_noise_records(output, seal)
    session.save(settings, dict(local, azureLock='changed'))
    with pytest.raises(AssertionError, match='Settings changed'):
        bundle.checked_azure_local(gate.read_seal(output))


@pytest.mark.parametrize('change', ['product', 'subset', 'row-policy', 'derived', 'new-row', 'retry', 'rc', 'caps',
                                    'different-approval', 'script', 'runtime', 'corpus', 'marker', 'unbound-plan', 'execute-bit',
                                    'canonical', 'native', 'local-settings', 'host-snapshot', 'batch-areas', 'empty-rows', 'stale-sides',
                                    'portable-different', 'extra-band'])
def test_seal_diff_accepts_only_known_per_batch_changes(tmp_path, azure, monkeypatch, change):
    def seal_of(name, commit):
        _, build = fake_container(tmp_path / name, monkeypatch, mode='change', kind='batch-leg-1', commit=commit)
        directory = build(tmp_path / (name + '-prepared'))
        portable = prepare.json_file(directory / 'prepared.json')
        seal = prepare.json_file(directory / 'plan.json')
        _, payload = prepare.inputs(fake_inputs(tmp_path / name))
        seal.update(files=portable['files'], payloadManifests=payload, platform=azure, programStopUsd=40)
        session.save(directory / 'input/azure-local.json', dict(azureToolingCommit=TOOLING['toolingCommit'],
                                                               azureToolingTree=TOOLING['toolingTree']))
        seal['files']['input/azure-local.json'] = bundle.sha(directory / 'input/azure-local.json')
        gate.write_seal(directory, seal)
        return directory, seal
    old, old_seal = seal_of('old', 'a')
    new, seal = seal_of('new', 'c')
    if change == 'product':
        # seal-diff must not fall back to the launcher's checkout for script bytes.
        monkeypatch.setattr(gate, 'REPO', tmp_path / 'unrelated-checkout')
    verdicts = [tmp_path / f'{seat}.json' for seat in ('astra', 'opus')]
    def rewrite(directory, value):
        session.save(directory / 'plan.json', {key: item for key, item in value.items() if key not in batch.PC_FIELDS})
        value['files']['plan.json'] = bundle.sha(directory / 'plan.json')
        gate.write_seal(directory, value)
    if change == 'subset':
        seal['rows'] = [r for r in seal['rows'] if r['replay'] != 'micro']
        (new / 'input/session-1.tar.gz').unlink()
        seal['files'].pop('input/session-1.tar.gz')
        seal['timePlans'].pop()
    elif change == 'row-policy':
        seal['rows'][0]['aPairs'] = 4
    elif change == 'derived':
        plan = seal['timePlans'][0]
        plan['rawSeconds'] += 1
        schedule.prepare(plan)
    elif change == 'new-row':
        seal['rows'][0]['id'] = 'time/micro-other'
    elif change == 'retry':
        seal['retryOf'] = {'kind': 'first'}
    elif change == 'rc':
        seal['kind'] = old_seal['kind'] = 'rc'
        rewrite(old, old_seal)
    elif change == 'marker':
        seal['buildMarker'] = dict(MARKER, runnerSha256='e' * 64)
    elif change == 'batch-areas':
        seal['batchAreas'] = ['unknown', 'unknown']
    elif change == 'empty-rows':
        seal.update(rows=[], timePlans=[], bands={})
        for name in list(seal['files']):
            if name.startswith('input/session-'):
                (new / name).unlink()
                del seal['files'][name]
    elif change == 'extra-band':
        seal['bands']['unused'] = old_seal['bands']['unused'] = None
        rewrite(old, old_seal)
    elif change == 'stale-sides':
        name = 'build/sides.json'
        (new / name).write_bytes((old / name).read_bytes())
        seal['files'][name] = bundle.sha(new / name)
    elif change == 'canonical':
        seal['canonical'] = not seal['canonical']
    elif change == 'execute-bit':
        import io
        name = 'input/session-0.tar.gz'
        path = new / name
        with tarfile.open(path) as stream:
            entries = [(member, stream.extractfile(member).read()) for member in stream]
        with tarfile.open(path, 'w:gz') as stream:
            for member, body in entries:
                if member.name == 'python/bin/python3.12':
                    assert member.mode == 0o755
                    member.mode = 0o644
                stream.addfile(member, io.BytesIO(body))
        seal['files'][name] = bundle.sha(path)
    elif change == 'native':
        def change_native(members):
            for name in members:
                if name.endswith('/' + CAPSTONE):
                    members[name] = b'rebuilt native bytes'
        replace_session(new, seal, change_native)
        name = 'input/session-0.tar.gz'
        seal['files'][name] = bundle.sha(new / name)
    elif change in ('local-settings', 'host-snapshot'):
        name = 'input/azure-local.json' if change == 'local-settings' else 'input/azure/gate.py'
        (new / name).write_text('changed')
        seal['files'][name] = bundle.sha(new / name)
    elif change == 'caps':
        seal['programStopUsd'] = 41
    elif change in ('script', 'runtime', 'corpus'):
        name = 'input/session-0.tar.gz'
        path = new / name
        with tarfile.open(path) as stream:
            members = {member.name: stream.extractfile(member).read() for member in stream}
        altered = {'script': 'scripts/gate.py', 'runtime': 'dotnet/dotnet', 'corpus': 'corpora/range.json'}[change]
        members[altered] = b'changed with a fresh tar hash'
        path.unlink()
        members.pop('bundle-manifest.json')
        prepare.pack(new, path, [], members)
        seal['files'][name] = bundle.sha(path)
    rewrite(new, seal)
    if change == 'portable-different':
        path = new / 'plan.json'
        portable = prepare.json_file(path)
        session.save(path, dict(portable, canonical=not portable['canonical']))
        seal['files']['plan.json'] = bundle.sha(path)
        gate.write_seal(new, seal)
    if change == 'unbound-plan':
        seal['files'].pop('plan.json')
        (new / 'plan.json').unlink()
        gate.write_seal(new, seal)
    for seat, path in zip(('astra', 'opus'), verdicts):
        ident = bundle.sha(old / 'seal.json') if change != 'different-approval' or seat == 'astra' else 'f' * 64
        session.save(path, dict(seat=seat, verdict='APPROVED', sealId=ident))
    if change in ('product', 'subset'):
        assert batch.seal_diff(old, new, verdicts)
    else:
        with pytest.raises(ValueError):
            batch.seal_diff(old, new, verdicts)


def test_carry_uses_each_row_limit_and_never_discards_unresolved():
    seal = dict(kind='batch-leg-1', mode='change', batchAreas=['network'],
                gated=dict(areas=dict(network=dict(time=['time/network-*']))),
                rows=[dict(id='covered', kind='time'), dict(id='time/network-a', kind='time'),
                      dict(id='time-out', kind='time'), dict(id='bytes-out', kind='replay', bandKey='band'),
                      dict(id='bytes-equal', kind='replay', bandKey='band'),
                      dict(id='invalid', kind='time'), dict(id='fail', kind='time')],
                bands=dict(band=dict(record=dict(absoluteNoiseBandBytes=16))))
    crossed = dict(status='INCONCLUSIVE', reason='Upper bound >1.05; interval crosses the rule', confidence95=[1.05, 1.08])
    bytes_crossed = dict(status='INCONCLUSIVE', reason='Interval crosses limit', confidence95DifferenceBytes=[16, 22])
    results = {'covered': dict(status='PASS'), 'time/network-a': crossed, 'time-out': crossed, 'bytes-out': bytes_crossed,
               'bytes-equal': dict(bytes_crossed, confidence95DifferenceBytes=[14, 16]),
               'invalid': dict(crossed, reason='invalid session'), 'fail': dict(status='FAIL', reason='lower bound above limit')}
    assert [(record['id'], record['classification'], record['destination'], record['reason']) for record in batch.carry_rows(seal, results)] == [
        ('time-out', 'moved', 'leg-2', crossed['reason']), ('bytes-out', 'moved', 'leg-2', bytes_crossed['reason']),
        ('bytes-equal', 'unresolved', 'leg-2', bytes_crossed['reason']), ('invalid', 'unresolved', 'leg-2', 'invalid session'),
        ('fail', 'moved', 'leg-2', 'lower bound above limit'),
    ]


def test_noise_reuses_existing_machine_record_and_proves_ordering_once(tmp_path, azure, monkeypatch):
    local, build = fake_container(tmp_path, monkeypatch, noise=True, kind='noise')
    all_plans = prepare.json_file(build(tmp_path / 'full') / 'plan.json')['timePlans']
    assert len(all_plans) == 2 and sum(plan['orderingProof'] is not None for plan in all_plans) == 1
    config_path = gate.GATE / 'gated.json'
    config = prepare.json_file(config_path)
    config['time']['noise'] = {azure['machine']: {'time/micro-demo': dict(design='long', machine=azure['machine'], band=.01)}}
    session.save(config_path, config)
    plan, = prepare.json_file(build(tmp_path / 'missing-only') / 'plan.json')['timePlans']
    assert [item['id'] for item in plan['rows']] == ['time/preprod-offline']
    assert not plan['repeatAllowed'] and plan['rows'][0]['bPairs'] == 0


def test_raw_prelude_rederivation_checks_counted_population(tmp_path):
    plan = timed(tmp_path, ordering=False)
    worker, recipe = schedule.worker_plan(plan), prelude.recipe(plan)
    def fake(build, name, destination, counts, **options):
        job = dict(worker['workloads'][name])
        job['microInvocations'] = options.get('invocations', job['microInvocations'])
        return observation(worker['builds'][build], job, counts)
    directory = tmp_path / 'prelude'
    applied = prelude.execute(recipe, worker, directory, fake)
    archive = tmp_path / 'results.tar.gz'
    def archive_results():
        with tarfile.open(archive, 'w:gz') as stream:
            stream.add(directory, arcname='prelude')
    archive_results()
    with tarfile.open(archive) as stream:
        assert prelude.read(stream, plan) == applied
    effective = prelude.apply(worker, applied)
    records = []
    for block in effective['blocks']:
        for name in block['members']:
            build = effective['members'][name]['build']
            records.append(dict(observation(effective['builds'][build], effective['workloads'][block['workload']], (180, 60)),
                                build=build, id=name))
    prelude.verify_population(plan, records, applied)
    records[0]['data']['invocationsPerPass'] += 1
    with pytest.raises(ValueError, match='invocation count'):
        prelude.verify_population(plan, records, applied)
    forged = copy.deepcopy(applied)
    forged[next(iter(forged))]['microInvocations'] += 1
    session.save(directory / 'applied.json', forged)
    archive_results()
    with tarfile.open(archive) as stream, pytest.raises(ValueError, match='differs from raw'):
        prelude.read(stream, plan)


TOOLING = dict(toolingCommit='2' * 40, toolingTree='3' * 40)


def fake_tooling(monkeypatch, repo, fault=None):
    def git(flag, *args, **kwargs):
        assert flag == '--no-replace-objects'
        if args[:2] == ('cat-file', 'commit'):
            if fault == 'unresolvable':
                raise subprocess.CalledProcessError(1, args)
            tree = ('e' * 40) if fault == 'tree' else TOOLING['toolingTree'] if args[2] == TOOLING['toolingCommit'] else args[2]
            headers = 0 if fault == 'unsigned' else 2 if fault == 'two-signatures' else 1
            return f'tree {tree}\n' + 'gpgsig fixture\n' * headers + '\nexample\n'
        if args == ('ls-tree', '-z', TOOLING['toolingTree'], '--', 'benchmarks/gate/bands/'):
            return ''.join(f'100644 blob {"0" * 40}\t{path.relative_to(repo).as_posix()}\0'
                           for path in sorted((repo / 'benchmarks/gate/bands').glob('*.json')))
        if args[:2] == ('merge-base', '--is-ancestor'):
            if fault == 'unreachable':
                raise subprocess.CalledProcessError(1, args)
            return ''
        raise AssertionError(args)
    monkeypatch.setattr(gate, 'git', git)
    monkeypatch.setattr(gate, 'previous_alpha', lambda candidate, **kwargs: None)
    monkeypatch.setattr(prepare, 'git_blob', lambda tree, name: (repo / name).read_bytes())



def test_git_tooling_reads_frozen_blobs_after_checkout_diverges(tmp_path, monkeypatch):
    repo = tmp_path / 'repo'
    repo.mkdir()
    monkeypatch.setattr(gate, 'REPO', repo)
    env = dict(session.environment({}), GIT_INDEX_FILE=str(tmp_path / 'index'))
    def git(*args):
        return subprocess.check_output(['git', '-C', str(repo), *args], env=env, text=True).strip()
    git('init', '-q')
    folder = repo / 'benchmarks/gate/bands'
    band = folder / 'kept.json'
    body = b'{"band": 123}\n'
    folder.mkdir(parents=True)
    band.write_bytes(body)
    git('add', '--', 'benchmarks')
    tree = git('write-tree')
    band.write_bytes(b'{"band": 999}\n')
    (folder / 'not-pinned.json').write_text('{}')
    assert prepare.tooling_bands(tree) == [('kept.json', body)]
    with pytest.raises(ValueError, match='Completion tooling file is unavailable'):
        prepare.git_blob(tree, 'benchmarks/gate/bands/not-pinned.json')


def fetched_prepared(root, token='1'):
    # R5-MAC-FETCH: when supplied, use the path independently emitted by the real transport.
    transport = os.environ.get('CHRYSALIS_TEST_MBP_FETCH')
    sample = Path(transport or f'mac-checkout/{"a" * 32}/mbp-container-{"1" * 32}/prepared')
    return root / sample.parent.with_name('mbp-container-' + token * 32) / sample.name


@pytest.mark.parametrize('fault', [None, 'shallow', 'deep', 'worktree', 'run-id', 'token',
                                    'root-link', 'worktree-link', 'run-link', 'container-link'])
def test_completion_transport_layout(tmp_path, azure, monkeypatch, fault):
    fetched = tmp_path / 'pc/mbp-results'
    folder = fetched_prepared(fetched)
    if fault == 'shallow': folder = fetched / folder.parent.name / folder.name
    if fault == 'deep': folder = folder.parent.parent / 'extra' / folder.parent.name / folder.name
    if fault == 'worktree': folder = fetched.joinpath('-dash', *folder.relative_to(fetched).parts[1:])
    if fault == 'run-id': folder = folder.parent.parent.parent / ('A' * 32) / folder.parent.name / folder.name
    if fault == 'token': folder = folder.parent.with_name('mbp-container-' + 'A' * 32) / folder.name
    _, build = fake_container(tmp_path / 'project', monkeypatch)
    build(folder)
    completion_receipt(folder, request=build.request)
    settings, _ = completion_settings(tmp_path, monkeypatch)
    monkeypatch.setattr(prepare, 'sys', SimpleNamespace(platform='linux'))
    monkeypatch.setenv('CHRYSALIS_GATE_LOCAL', str(settings))
    monkeypatch.setattr(bundle, 'checked_azure_local', lambda *_: None)
    import gate_azure
    def checked_cli(_):
        assert fault is None, 'Untrusted path reached CLI'
        return SimpleNamespace(version=lambda: '2.3.4')
    monkeypatch.setattr(gate_azure, 'Az', checked_cli)
    monkeypatch.setattr(gate_azure, 'check_seal_budget', lambda *_: None)
    if fault and fault.endswith('-link'):
        levels = {'root-link': 3, 'worktree-link': 2, 'run-link': 1, 'container-link': 0}
        path = folder.parents[levels[fault]]
        real = path.with_name('alias-target')
        path.rename(real)
        path.symlink_to(real, target_is_directory=True)
        # Even passing the already-resolved path must not permit a symlinked fetch root.
        if fault == 'root-link':
            folder = folder.resolve()
    args = SimpleNamespace(build_only=False, from_prepared=folder, mode=None, baseline=None, candidate=None,
                           plan=None, only=None, output=None, seal_kind=None, ordering_proof=False)
    if fault:
        with pytest.raises(ValueError, match='under work/mbp-results'):
            prepare.command(args)
    else:
        assert gate.read_seal(prepare.command(args))['provider'] == 'azure'


def completion_settings(tmp_path, monkeypatch):
    local = fake_inputs(tmp_path / 'pc')
    for root, pin in [('linuxDotnetRoot', 'linuxDotnetManifestSha256'), ('flyPythonRoot', 'flyPythonManifestSha256')]:
        local[pin] = bundle.sha(Path(local.pop(root)) / 'sha256.json')
    monkeypatch.setattr(gate, 'REPO', tmp_path / 'pc/repo')
    local.update({key: str(tmp_path / key) for key in ('azureCli', 'azureLock', 'azureBaseline', 'azureLedger')},
                 azureToolingCommit=TOOLING['toolingCommit'], azureToolingTree=TOOLING['toolingTree'])
    settings = tmp_path / 'settings.json'; session.save(settings, local)
    return settings, local


def completion_receipt(folder, *, request=None, fields=None):
    request = request or dict(kind='prepare', mode='release', baseline='b' * 40, candidate='a' * 40,
                              sealKind='controls', **TOOLING)
    control = folder.parent / 'build-files.json'
    session.save(control, prepare.files(folder))
    canonical = json.dumps(request, sort_keys=True, separators=(',', ':'), ensure_ascii=True, allow_nan=False).encode()
    data = dict(schemaVersion=1, token=folder.parent.name.removeprefix('mbp-container-'), buildMarker=MARKER,
                request=request, requestSha256=hashlib.sha256(canonical).hexdigest(), previousAlpha=None,
                preparedSha256=bundle.sha(folder / 'prepared.json'), filesManifestSha256=bundle.sha(control))
    data.update(fields or {})
    session.save(folder.parent / 'completion.json', data)
    return data


@pytest.mark.parametrize('fault', ['missing', 'extra', 'wrong-type', 'token', 'request-digest', 'prepared-digest',
                                    'files-digest', 'request-mode', 'request-side', 'request-tooling',
                                    'local-absent', 'local-shape', 'unresolvable', 'tree', 'unsigned',
                                    'two-signatures', 'unreachable'])
def test_import_refuses_untrusted_completion(tmp_path, azure, monkeypatch, fault):
    fetched = tmp_path / 'mbp-results'
    folder = fetched_prepared(fetched, '1')
    _, build = fake_container(tmp_path / 'project', monkeypatch)
    build(folder)
    request = dict(build.request)
    request.update({'request-mode': dict(mode='change'), 'request-side': dict(baseline='c' * 40),
                    'request-tooling': dict(toolingCommit='d' * 40)}.get(fault, {}))
    faults = {'extra': {'extra': True}, 'wrong-type': {'schemaVersion': True}, 'token': {'token': '0' * 32},
              'request-digest': {'requestSha256': '0' * 64}, 'prepared-digest': {'preparedSha256': '0' * 64},
              'files-digest': {'filesManifestSha256': '0' * 64}}
    if fault != 'missing':
        completion_receipt(folder, request=request, fields=faults.get(fault))
    fake_tooling(monkeypatch, gate.REPO, fault)
    settings, local = completion_settings(tmp_path, monkeypatch)
    if fault == 'local-absent':
        local.pop('azureToolingCommit')
    if fault == 'local-shape':
        local['azureToolingCommit'] += '0'
    session.save(settings, local)
    monkeypatch.setattr(bundle, 'checked_azure_local', lambda seal: None)
    with pytest.raises(ValueError, match='[Cc]ompletion|[Tt]ooling'):
        prepare.import_prepared(folder, fetched=fetched, settings=settings, local=local,
                                check_cli=lambda path: '2.3.4', check_budget=lambda *args: None)
    assert not list((gate.REPO / 'benchmarks/out').glob('gate-*'))


def test_carry_is_scope_specific_and_excludes_recorded_only():
    seal = dict(kind='batch-leg-1', mode='change', batchAreas=['area'],
                gated={'areas': {'area': {'bytes': ['time/*'], 'time': ['replay/*']}}},
                rows=[dict(id='time/real', kind='time'), dict(id='replay/real', kind='replay'),
                      dict(id='observation', kind='time', rowClass='recorded-only')], bands={})
    assert {row['id'] for row in batch.carry_rows(seal, {})} == {'time/real', 'replay/real'}


def test_verify_policy_accepts_pinned_runner_call():
    # mbp-container:1335 (pin 323f064b, gate_azure_payload.py:17) passes seal, builds, receipt, local.
    inspect.signature(prepare.verify_policy).bind(None, None, None, None)


@pytest.mark.parametrize('defect,error', [
    ('release-set', 'derived policy'), ('rule-version', 'derived policy'), ('gated', 'derived policy'),
    ('bands', 'derived policy'), ('corpus', 'derived policy'), ('cold-alias', 'derived policy'),
    ('row-build', 'derived policy'), ('plan-authority', 'carries PC authority'), ('kind', 'kind or mode'),
    ('host', 'host script changed'), ('manifests', 'manifests differ'), ('selection', 'plan digest differs'),
    ('previous', 'previous-alpha'), ('duplicate-receipt', 'Duplicate JSON'), ('empty-dir', 'Extra completion directory'),
])
def test_import_rejects_reattested_policy_and_transport(tmp_path, azure, monkeypatch, defect, error):
    fetched = tmp_path / 'mbp-results'
    folder = fetched_prepared(fetched, '9')
    _, build = fake_container(tmp_path / 'project', monkeypatch)
    build(folder)
    settings, local = completion_settings(tmp_path, monkeypatch)
    plan, portable = (prepare.json_file(folder / name) for name in ('plan.json', 'prepared.json'))
    fields = {}
    request = dict(build.request)
    if defect == 'release-set': plan['releaseSet'] = []
    if defect == 'rule-version': plan['ruleVersion'] += '-fixture'
    if defect == 'gated': plan['gated']['time']['option'] = 3
    if defect == 'bands': plan['bands']['bogus'] = None
    if defect == 'corpus': plan['rows'][0]['corpusId'] = '0' * 64
    if defect == 'cold-alias': plan['rows'][0]['sides']['baseline']['runtime'] = '10.0.9'
    if defect == 'row-build': plan['rows'][0]['sides']['candidate']['treeId'] = 'd' * 40
    if defect == 'plan-authority': plan['programStopUsd'] = 400
    if defect == 'kind': plan['kind'] = 'rc'
    if defect == 'host': (folder / 'input/azure/gate.py').write_text('reattested')
    if defect == 'manifests': portable['manifests'] = {}
    if defect == 'selection': request['planSha256'] = '0' * 64
    if defect == 'previous': fields['previousAlpha'] = dict(name='2.0.0-alpha', commit='b' * 40)
    session.save(folder / 'plan.json', plan)
    portable['files'] = {name: bundle.sha(folder / name) for name in portable['files']}
    session.save(folder / 'prepared.json', portable)
    completion_receipt(folder, request=request, fields=fields)
    if defect == 'duplicate-receipt':
        receipt = folder.parent / 'completion.json'
        receipt.write_text(receipt.read_text().replace('{\n', '{"schemaVersion":1,\n', 1))
    if defect == 'empty-dir': (folder / 'empty').mkdir()
    with pytest.raises(ValueError, match=error):
        prepare.import_prepared(folder, fetched=fetched, settings=settings, local=local,
                                check_cli=lambda *_: pytest.fail('Untrusted input reached CLI'),
                                check_budget=lambda *_: pytest.fail('Untrusted input reached ledger'))
    assert not list((gate.REPO / 'benchmarks/out').glob('gate-*'))



@pytest.mark.parametrize('defect', [None, 'host', 'guest', 'band', 'fixture'])
def test_import_uses_pinned_repository_not_checkout(tmp_path, azure, monkeypatch, defect):
    fetched = tmp_path / 'mbp-results'
    folder = fetched_prepared(fetched)
    _, build = fake_container(tmp_path / 'project', monkeypatch, only_bytes=defect == 'band')
    committed_repo = gate.REPO
    build(folder)
    settings, local = completion_settings(tmp_path, monkeypatch)
    monkeypatch.setattr(gate, 'GATE', gate.REPO / 'benchmarks/gate')
    monkeypatch.setattr(bundle, 'checked_azure_local', lambda *_: None)
    # A stale or dirty launcher can have unrelated versions of all policy inputs.
    shutil.copytree(committed_repo / 'benchmarks', gate.REPO / 'benchmarks', dirs_exist_ok=True)
    plan = prepare.json_file(folder / 'plan.json')
    if defect is None:
        for name in ('benchmarks/scripts/gate.py', 'benchmarks/gate/gated.json',
                     f'{prepare.FIXTURES}/audit-allocations.json', f'{prepare.FIXTURES}/sha256.json',
                     f'{prepare.FIXTURES}/fixtures/data.cbor'):
            (gate.REPO / name).write_text('wrong checkout bytes')
        session.save(gate.GATE / 'bands/extra.json', {})
    elif defect in ('host', 'guest'):
        body = b'exists only in mutable checkout'
        name = 'gate_batch.py' if defect == 'host' else 'gate.py'
        (gate.REPO / 'benchmarks/scripts' / name).write_bytes(body)
        if defect == 'host':
            (folder / 'input/azure' / name).write_bytes(body)
        else:
            replace_session(folder, plan, lambda members: members.update({f'scripts/{name}': body}))
    elif defect == 'band':
        path = gate.GATE / 'bands/frozen.json'
        band = prepare.json_file(path)
        band['absoluteNoiseBandBytes'] += 1000
        session.save(path, band)
        plan['bands'][band['key']] = dict(record=band, sha256=bundle.sha(path),
                                          contentSha256=hashlib.sha256(gate.encoded(band)).hexdigest())
    else:
        # Reattest both the exported fixture manifest and the portable row identities.
        body = b'fixture from mutable checkout'
        (gate.REPO / prepare.FIXTURES / 'fixtures/data.cbor').write_bytes(body)
        fixture = gate.REPO / prepare.FIXTURES / 'sha256.json'
        session.save(fixture, {'fixtures/data.cbor': hashlib.sha256(body).hexdigest()})
        for row in plan['rows']:
            row['corpusId'] = gate.corpus_identity(row, local)
        def replace_fixtures(members):
            members.update({name: (gate.REPO / name).read_bytes() for name in members if name.startswith(prepare.FIXTURES + '/')})
        for number, timing_plan in enumerate(plan['timePlans']):
            for row in timing_plan['rows']:
                row['corpusId'] = gate.corpus_identity(row, local)
            replace_session(folder, plan, replace_fixtures, number=number)
    session.save(folder / 'plan.json', plan)
    portable = prepare.json_file(folder / 'prepared.json')
    if defect == 'fixture':
        portable['manifests']['fixtures'] = bundle.sha(fixture)
    portable['files'] = {name: bundle.sha(folder / name) for name in portable['files']}
    session.save(folder / 'prepared.json', portable)
    completion_receipt(folder, request=build.request)

    def checked_cli(*_):
        assert defect is None, 'Untrusted input reached CLI'
        return '2.3.4'

    if defect is None:
        assert gate.read_seal(prepare.import_prepared(folder, fetched=fetched, settings=settings, local=local,
                                                       check_cli=checked_cli, check_budget=lambda *_: None))['timePlans']
    else:
        error = {'host': 'host script changed', 'guest': 'guest script changed', 'band': 'derived policy',
                 'fixture': 'manifests differ'}[defect]
        with pytest.raises(ValueError, match=error):
            prepare.import_prepared(folder, fetched=fetched, settings=settings, local=local,
                                     check_cli=checked_cli, check_budget=lambda *_: pytest.fail('Untrusted input reached ledger'))
        assert not list((gate.REPO / 'benchmarks/out').glob('gate-*'))

@pytest.mark.parametrize('defect', [None, 'applied', 'population', 'reject', 'repeat', 'noise', 'duplicate-raw'])
def test_verified_machine_prelude_reaches_real_time_report(tmp_path, monkeypatch, defect):
    import time
    work = tmp_path / 'vm'; work.mkdir()
    noise = defect == 'noise'
    plan = timed(work, a_pairs=5, b_pairs=0 if noise else 5, noise=noise)
    worker = schedule.worker_plan(plan)
    rule = plan['probe']
    reject = defect == 'reject'
    fingerprint = dict(processorCount=8, vendor_id='fixture', model='1', stepping='1', **{'cpu family': '1'})
    monkeypatch.setattr(session, 'host_fingerprint', lambda: fingerprint)
    monkeypatch.setenv('P2_MACHINE_CREATED_UNIX', str(int(time.time())))
    if noise:
        monkeypatch.setenv('P2_AZURE_REGION', plan['region'])
        monkeypatch.setattr(session, 'detect_platform', lambda region: 'azure')

    def member(spec, job, destination, **options):
        record = observation(spec, job, job['counts'], ordering=job.get('orderingProof', False))
        data = record['data']
        data.update(replay=job['replay'], processSettings=dict(gcConfiguration=dict(GCGen0MaxBudget=8388608 if reject else 16777216)))
        if destination.parent.name == 'probe':
            for i, item in enumerate(data['rows']):
                item['nsPerBlock'] += i % 2
        return dict(record, platform='azure' if noise else 'fly', timingRejectedReasons=[])
    monkeypatch.setattr(session, 'member', member)
    assert timing.run(work, worker, work / 'results', prelude=prelude.recipe(plan))
    if defect == 'applied':
        marker = work / 'prelude/applied.json'
        applied = prepare.json_file(marker)
        next(iter(applied.values()))['microInvocations'] += 1
        session.save(marker, applied)
    if defect == 'duplicate-raw':
        raw = next((work / 'prelude/raw').glob('*-calibration.json'))
        raw.write_text(raw.read_text().replace('{\n', '{"seconds":1,\n', 1))
    if defect == 'population':
        path = work / 'results/members.json'
        records = prepare.json_file(path)
        records[0]['data']['rows'][0]['wireBytes'] += 1
        session.save(path, records)
    if reject:
        session.save(work / 'prelude/applied.json', {})
    repeated = defect == 'repeat'
    repeat_values = None
    if repeated:
        repeat_values = prepare.json_file(work / 'prelude/applied.json')
        repeat_worker = prelude.apply(schedule.worker_plan(plan, repeat=True), repeat_values)
        (work / 'results').rename(work / 'first')
        assert timing.run(work, repeat_worker, work / 'results')
    note = tmp_path / 'note'
    session.save(note / 'duration-cost.json', dict(totalEstimateWithReserveUsd=.01, cleanupOutstanding=False, withinSealedGuard=True))
    session.save(note / 'cleanup-proof.json', {'ourAppAbsent': True})
    if noise:
        session.save(note / 'machine.json', dict(provider='azure', platform='azure', machineClass=timing.PROVIDERS['azure']['machine'], region=plan['region']))
    archive = note / 'results.tar.gz'
    with tarfile.open(archive, 'w:gz') as tar:
        for dirname in ('results', 'prelude'):
            tar.add(work / dirname, arcname=dirname)
    (note / 'results.sha256').write_text(bundle.sha(archive) + '\n')
    evidence = bundle.verified_machine(note, plan, 0, repeat=repeated, applied=repeat_values)
    if defect and not noise:
        assert {'applied': 'differs from raw', 'population': 'Fixed work differs', 'reject': 'Unexpected prelude',
                'repeat': 'Unexpected prelude', 'duplicate-raw': 'Duplicate JSON'}[defect] in evidence['invalid']
        return
    assert evidence['invalid'] is None
    payload = bundle.archive_payload(note, plan, machine=evidence)
    assert next(iter(payload['applied'].values()))['microInvocations'] == 20
    assert 'applied' not in bundle.draw_record(evidence, 0, 'first', 1, 'fixture', 'kept')
    path = tmp_path / 'time/0-first.json'
    session.save(path, payload)
    seal = dict(mode='release', timePlans=[plan])
    session.save(tmp_path / 'time/index.json', [dict(session=0, phase='first', ids=[plan['rows'][0]['id']],
                                                    path='time/0-first.json', sha256=bundle.sha(path))])
    if noise:
        name = plan['rows'][0]['id']
        seal.update(provider='azure', platform=dict(size=timing.PROVIDERS['azure']['machine']), noiseRecords=True)
        gate.write_seal(tmp_path, seal)
        with pytest.raises(ValueError, match='Noise band did not pass'):
            bundle.azure_noise_records(tmp_path, seal, dict(payload, pairs=payload['pairs'][:-1]), 0)
        bundle.azure_noise_records(tmp_path, seal, payload, 0)
        records = bundle.finish_noise_records(tmp_path, seal)
        assert records[name]['pairs'] == 5 and records[name]['sourceSeal'] == bundle.sha(tmp_path / 'seal.json')
        assert name not in timing.read_results(tmp_path, seal)[0]
        path = tmp_path / 'time/0-noise-records.json'
        session.save(path, [dict(records[name], sourceSeal='0' * 64)])
        with pytest.raises(ValueError, match='Noise provenance'):
            bundle.finish_noise_records(tmp_path, seal)
        return
    result = timing.read_results(tmp_path, seal)[0][plan['rows'][0]['id']]
    assert result['status'] == 'PASS', result


@pytest.mark.parametrize('defect', [None, 'extra', 'rename', 'guest-snapshot', 'first-no-prelude', 'repeat-mode', 'repeat-prelude', 'repeat-extra', 'repeat-missing'])
def test_az1_authorizes_az2_exact_first_and_repeat(tmp_path, azure, monkeypatch, defect):
    from gate_fly_guard import verified_launch_inputs
    assert prepare.host_files() == bundle.HOST_FILES['azure']
    assert prepare.guest_files() == bundle.AZURE_GUEST_FILES
    assert {'gate_prepare.py', 'gate_prelude.py', 'gate_batch.py'} <= set(prepare.host_files())
    assert 'gate_prelude.py' in prepare.guest_files()
    local, build = fake_container(tmp_path / 'repo', monkeypatch)
    directory = build(tmp_path / 'prepared')
    seal = prepare.json_file(directory / 'plan.json')
    seal.update(files=prepare.json_file(directory / 'prepared.json')['files'], payloadManifests=prepare.inputs(local)[1])
    plan = seal['timePlans'][0]
    worker = schedule.worker_plan(plan)
    first = 'input/session-0.tar.gz'
    ready = directory / 'seal.json'
    host = directory / 'input/azure'

    def verify(relative):
        monkeypatch.setenv('GATE_BUNDLE', relative)
        data = verified_launch_inputs(host, ready)
        return gate_azure_payload.verify_inputs(directory, seal, plan, data)
    if defect in ('extra', 'rename', 'first-no-prelude'):
        def modify(members):
            if defect == 'first-no-prelude':
                return
            source = next(name for name in members if name.endswith(NATIVE_FIXTURE))
            members[source + '.renamed.so'] = members[source]
            if defect == 'rename':
                del members[source]
        replace_session(directory, seal, modify, prelude_override=False if defect == 'first-no-prelude' else None)
        seal['files'][first] = bundle.sha(directory / first)
        gate.write_seal(directory, seal)
        expected = 'archive member/provenance' if defect == 'first-no-prelude' else 'paths or digests differ'
        with pytest.raises(ValueError, match=expected):
            verify(first)
        return
    gate.write_seal(directory, seal)
    if defect == 'guest-snapshot':
        (host / 'gate_prelude.py').write_text('changed')
        with pytest.raises(ValueError, match='input file changed|Unsealed'):
            verify(first)
        return
    assert verify(first) == {'payload': directory / first}

    def member(build, workload, destination, counts, **kwargs):
        job = dict(worker['workloads'][workload])
        if 'invocations' in kwargs:
            job['microInvocations'] = kwargs['invocations']
        return observation(worker['builds'][build], job, counts)
    prelude.execute(prelude.recipe(plan), worker, directory / 'prelude', member)
    note = directory / 'time/runs/fixture'; note.mkdir(parents=True)
    returned = note / 'results.tar.gz'
    with tarfile.open(returned, 'w:gz') as tar:
        tar.add(directory / 'prelude', arcname='prelude')
    session.save(directory / 'time/draws.json', [dict(session=0, phase='first', decision='kept', app='fixture', archiveSha256=bundle.sha(returned))])
    monkeypatch.setattr(timing, 'session_outcome', lambda *args, **kwargs: ('repeat', [row['id'] for row in plan['rows']]))
    repeat = 'input/repeat-0.tar.gz'
    bundle.make_repeat(directory, seal, 0, plan['rows'], repeat)
    if defect and defect.startswith('repeat-'):
        import io
        path = directory / repeat
        with tarfile.open(path) as tar:
            entries = [(item, tar.extractfile(item).read()) for item in tar]
        with tarfile.open(path, 'w:gz') as tar:
            for item, data in entries:
                if defect == 'repeat-mode' and item.name == 'python/bin/python3.12':
                    item.mode = 0o644
                if defect == 'repeat-missing' and item.name.endswith(NATIVE_FIXTURE):
                    continue
                tar.addfile(item, io.BytesIO(data))
            if defect in ('repeat-prelude', 'repeat-extra'):
                data = bundle.gate_encoded(prelude.recipe(plan))
                item = tarfile.TarInfo('prelude.json' if defect == 'repeat-prelude' else 'extra.json')
                item.size = len(data)
                tar.addfile(item, io.BytesIO(data))
        error = 'Repeat executable modes changed' if defect == 'repeat-mode' else 'Repeat archive members changed'
        with pytest.raises(ValueError, match=error):
            verify(repeat)
        return
    assert verify(repeat) == {'payload': directory / repeat}
    with pytest.raises(ValueError, match='Repeat must derive'):
        bundle.verified_bundle(directory, dict(seal, files=dict(seal['files'], **{repeat: bundle.sha(directory / repeat)})), repeat)
    for relative in (first, repeat):
        members = prepare.archive_members(directory / relative)
        assert any(name.endswith(CAPSTONE) for name in members)
        assert any(name.endswith(NATIVE_FIXTURE) for name in members)
    assert 'prelude.json' not in prepare.archive_members(directory / repeat)


@pytest.mark.parametrize('exit_code,expected', [(1, 2), (4, 4)])
def test_noise_refusal_preserves_reason_and_status(tmp_path, azure, monkeypatch, capsys, exit_code, expected):
    import gate_azure
    plan = dict(provider='azure', rows=[dict(id='time/fixture')], probe=dict(maxDraws=1))
    seal = dict(provider='azure', noiseRecords=True, timePlans=[plan], programStopUsd=40)
    monkeypatch.setattr(bundle, 'checked_azure_local', lambda *_: {})
    monkeypatch.setattr(gate_azure, 'reconcile_and_pre_go', lambda *_: None)
    monkeypatch.setattr(bundle, 'azure_notice', lambda *_: {})
    monkeypatch.setattr(gate_azure, 'Ledger', lambda _: SimpleNamespace(money=lambda *_: {}))
    def launch(*args, **_kw):
        session.save(tmp_path / 'time/launch-started.json', {})
        return exit_code, 'fixture', None
    monkeypatch.setattr(bundle, 'launch_azure', launch)
    monkeypatch.setattr(bundle, 'verified_machine', lambda *args, **kwargs: dict(invalid='fixture refusal detail'))
    with patch.object(bundle, 'finish_noise_records', side_effect=AssertionError('Invalid result must not generate output')):
        assert bundle.fly_sessions(tmp_path, seal, 'go', ('first',), []) == expected
    assert 'fixture refusal detail' in capsys.readouterr().err
    assert not (tmp_path / 'time/noise-records.json').exists()


def test_prelude_allowance_uses_whole_process_charge_and_limits_row_fit(tmp_path):
    plan = timed(tmp_path, a_pairs=5, b_pairs=5)
    row, = plan['rows']
    counted = 2 * row['chargeSeconds'] * (row['aPairs'] + row['bPairs'])
    assert row['chargeSeconds'] == 8
    assert plan['rawSeconds'] == counted + timing.probe_seconds(plan['probe']) + 180
    base = timing.size_sessions([row], 'release', budget=10, probe=probe_rule())[0]
    assert plan['rawSeconds'] > base['rawSeconds']
    # Fit counted work plus the probe by a small margin, but not the three dry processes.
    charge = int((timing.RAW_CAP - timing.probe_seconds(plan['probe'])) // 20)
    marginal = dict(row, chargeSeconds=charge)
    assert timing.size_sessions([marginal], 'release', budget=10, probe=probe_rule())
    with pytest.raises(ValueError, match='Micro set does not fit'):
        timing.size_sessions([marginal], 'release', budget=10, probe=probe_rule(), prelude=True)


@pytest.mark.parametrize('name,field', [('dotnet', 'linuxDotnetManifestSha256'), ('python', 'flyPythonManifestSha256')])
@pytest.mark.parametrize('fault', ['missing-pin', 'wrong-pin', 'changed-raw-manifest'])
def test_import_refuses_unbound_runtime_mirror_manifest(tmp_path, azure, monkeypatch, name, field, fault):
    fetched = tmp_path / 'mbp-results'
    folder = fetched_prepared(fetched, '1')
    build_local, build = fake_container(tmp_path / 'guest', monkeypatch)
    build(folder)
    settings, local = completion_settings(tmp_path, monkeypatch)
    for prefix, root_key, pin in [('dotnet', 'linuxDotnetRoot', 'linuxDotnetManifestSha256'), ('python', 'flyPythonRoot', 'flyPythonManifestSha256')]:
        manifest = Path(build_local[root_key]) / 'sha256.json'
        local[pin] = bundle.sha(manifest)
        local.pop(root_key, None)
    if fault == 'missing-pin':
        local.pop(field)
    elif fault == 'wrong-pin':
        local[field] = '0' * 64
    else:
        path = folder / 'input/mirrors' / f'{name}.json'
        path.parent.mkdir(parents=True, exist_ok=True)
        root_key = 'linuxDotnetRoot' if name == 'dotnet' else 'flyPythonRoot'
        path.write_bytes((Path(build_local[root_key]) / 'sha256.json').read_bytes() + b'\n')
        portable_path = folder / 'prepared.json'
        portable = prepare.json_file(portable_path)
        portable['files'][path.relative_to(folder).as_posix()] = bundle.sha(path)
        portable['manifests'][name] = bundle.sha(path)
        session.save(portable_path, portable)
    session.save(settings, local)
    completion_receipt(folder, request=build.request)
    with pytest.raises(ValueError, match=field):
        prepare.import_prepared(folder, fetched=fetched, settings=settings, local=local,
                                 check_cli=lambda *_: pytest.fail('Untrusted mirror reached CLI'),
                                 check_budget=lambda *_: pytest.fail('Untrusted mirror reached ledger'))
    assert not list((gate.REPO / 'benchmarks/out').glob('gate-*'))


def test_az2f4_prepare_refuses_oversize_results_plan_at_seal_time(tmp_path, azure, monkeypatch):
    fetched = tmp_path / 'mbp-results'
    folder = fetched_prepared(fetched, '1')
    build_local, build = fake_container(tmp_path, monkeypatch, noise=True, kind='noise')
    build(folder)
    seal = prepare.json_file(folder / 'plan.json')
    assert prepare.time_plans(seal)
    oversize = copy.deepcopy(seal)
    oversize.update(noiseRecords=False, mode='release')
    oversize['gated']['time']['noise'] = {}
    base_replay = next(r for r in oversize['rows'] if r['id'] == 'time/preprod-offline')
    oversize['rows'] = [dict(base_replay, aPairs=130, bPairs=16, chargeSeconds=13)]
    with pytest.raises(ValueError, match='results cap exceeds hard ceiling'):
        prepare.time_plans(oversize)
    # Oversize plan in a sealed directory is refused by checked_azure_go before Azure.
    settings, local2 = completion_settings(tmp_path / 'imp', monkeypatch)
    for rk, pin in (('linuxDotnetRoot', 'linuxDotnetManifestSha256'), ('flyPythonRoot', 'flyPythonManifestSha256')):
        local2[pin] = bundle.sha(Path(build_local[rk]) / 'sha256.json')
        local2.pop(rk, None)
    local2['azureRemainingProjectionUsd'] = 12.50
    session.save(settings, local2)
    monkeypatch.setenv('CHRYSALIS_GATE_LOCAL', str(settings))
    completion_receipt(folder, request=build.request)
    directory = prepare.import_prepared(folder, fetched=fetched, settings=settings, local=local2,
                                        check_cli=lambda *_: '2.3.4', check_budget=lambda *_: None)
    sealed = gate.read_seal(directory)
    sealed['timePlans'][0]['rows'][0]['aPairs'] = 130
    schedule.prepare(sealed['timePlans'][0])
    with pytest.raises(ValueError, match='results cap exceeds hard ceiling'):
        bundle.checked_azure_go(directory, gate.write_seal(directory, sealed))


def rehearsal_fixture(root):
    seed, base = root / 'seed', root / 'base'
    seed.mkdir(parents=True)
    plan = timed(seed, ordering=False, a_pairs=1, b_pairs=0, noise=True)
    for rel, body in (('python/bin/python3.12', '#!/bin/bash\necho "python3.12: /lib/x86_64-linux-gnu/libc.so.6: version \\`GLIBC_2.38\' not found" >&2\nexit 127\n'),
                      ('dotnet/dotnet', '#!/bin/bash\nexit 0\n')):
        (base / rel).parent.mkdir(parents=True, exist_ok=True)
        (base / rel).write_text(body)
        (base / rel).chmod(0o755)
    (base / 'scripts').mkdir()
    (base / 'scripts/gate_bundle.py').write_text(f"""import json, os, sys, time
from pathlib import Path
sys.path.insert(0, {str(Path(prepare.__file__).resolve().parent)!r})
import gate_time as timing
from test_gate_az2 import observation
cmd, root = sys.argv[1], Path(sys.argv[2])
if cmd == 'verify': sys.exit(0)
if os.environ.get('REHEARSAL_STUB_SLEEP'): time.sleep(5)
plan, rec = json.loads((root / 'plan.json').read_text()), json.loads((root / 'prelude.json').read_text())
mode, exp = os.environ.get('REHEARSAL_MODE', ''), plan['probe']['gen0BudgetBytes']
gen0 = 8388608 if mode in ('gen0', 'bad-cv', 'mismatch') and exp != 8388608 else ((4194304 if exp != 4194304 else 2097152) if mode == 'reject-twice' else exp)
def fake(spec, job, dest, **kw):
    r = observation(spec, job, job['counts'])
    if dest.parent.name == 'probe':
        r['data']['rows'][0]['nsPerBlock'] += 500_000 if mode == 'bad-cv' else 1
        r['data']['processSettings'] = {{'gcConfiguration': {{'GCGen0MaxBudget': gen0}}}}
    return r
timing.session.member, timing.session.host_fingerprint = fake, lambda: {{'processorCount': 3, 'model name': None}}
for spec in plan['builds'].values():
    (root / spec['client']).parent.mkdir(parents=True, exist_ok=True)
    (root / spec['client']).write_text('fixture bytes')
ok = timing.run(root, plan, root / 'results', prelude=rec)
if mode == 'mismatch' or mode == 'tamper-pass' and all(r['chargeSeconds'] == 300 for r in rec['rows'].values()):
    p = root / 'results/probe.json'
    p.write_text(json.dumps(dict(json.loads(p.read_text()), cv=0.99)))
sys.exit(0 if ok else 2)
""")
    members = ['python/bin/python3.12', 'dotnet/dotnet', 'scripts/gate_bundle.py']
    plan['inputSha256'] = {m: bundle.sha(base / m) for m in members}
    return base, members, schedule.prepare(plan)


def stub_rehearsal_case(case, base, members, plan, scratch):
    scratch.mkdir(parents=True, exist_ok=False)
    archive, diag = scratch / 'results.tar.gz', scratch / 'diagnostic-only.json'
    archive.write_bytes(b'stub-' + case.encode())
    if case == 'fail':
        session.save(diag, dict(diagnosticOnly=True, verdict='INCONCLUSIVE'))
    return dict(archive=archive, exitCode=0 if case == 'pass' else 2, partial=False, archiveSha256=bundle.sha(archive),
                importerCode=0 if case == 'pass' else None, importerError=None if case == 'pass' else 'DIAGNOSTIC ONLY / INCONCLUSIVE',
                diagnosticPath=diag if case == 'fail' else None, probeRejected=False)


def test_rehearsal_plans_strip_azure_relax_probe_and_keep_input_members(tmp_path, azure, monkeypatch):
    config = prepare.azure_config(json.loads((gate.GATE / 'gated.json').read_text()))
    config['time']['noise']['Standard_F8als_v7'] = {}
    audit = json.loads((gate.REPO / 'benchmarks/Chrysalis.Benchmarks/audit-allocations.json').read_text())
    selected = gate.select_rows(SimpleNamespace(mode='release', plan=None, only=None), config, audit,
                                plan_entries=json.loads((gate.GATE / 'plans/noise-records.json').read_text()))
    micro_plan = schedule.prepare(prepare.time_plans(dict(gated=config, mode='release', noiseRecords=True, sessionPerRow=False, orderingProof=False,
                                  rows=[dict(item, sides=dict(baseline=side(), candidate=side())) for item in selected]))[1])
    plans6 = prepare.rehearsal_plans(micro_plan, gen0=8_388_608)
    for variant in plans6.values():
        w = schedule.worker_plan(variant)
        assert 'provider' not in w and 'region' not in w and w['probe']['limit'] == 1.0 and w['probe']['gen0BudgetBytes'] == 8_388_608
        assert w['measurementCutoffSeconds'] == micro_plan['measurementCutoffSeconds'] == 6045 and len(w['members']) == 12
        assert all(r['aPairs'] == 1 and r['bPairs'] == 0 for r in variant['rows'])
    assert {r['id']: r['chargeSeconds'] for r in plans6['pass']['rows']} == {r['id']: 300 for r in micro_plan['rows']}
    assert {r['id']: r['chargeSeconds'] for r in plans6['fail']['rows']}['time/micro-hashing'] == 3
    _, build = fake_container(tmp_path / 'project', monkeypatch, noise=True, kind='noise')
    prepared = build(tmp_path / 'prepared')
    plan = prepare.json_file(prepared / 'plan.json')['timePlans'][1]
    meta = {'plan.json', 'prelude.json', 'bundle-manifest.json'}
    base_members = {k: v for k, v in prepare.archive_members(prepared / 'input/session-1.tar.gz').items() if k not in meta}
    with tarfile.open(prepared / 'input/session-1.tar.gz') as stream:
        stream.extractall(tmp_path / 'unpack', filter='data')
    for case, variant in prepare.rehearsal_plans(plan).items():
        prepare.pack_session(tmp_path / 'unpack', tmp_path / f'{case}.tar.gz', sorted(base_members), variant)
        assert {k: v for k, v in prepare.archive_members(tmp_path / f'{case}.tar.gz').items() if k not in meta} == base_members


def test_import_admits_rehearsal_and_excludes_from_seal(tmp_path, azure, monkeypatch):
    fetched, folder = tmp_path / 'mbp-results', fetched_prepared(tmp_path / 'mbp-results', 'a')
    _, build = fake_container(tmp_path / 'proj', monkeypatch, noise=False, kind='controls')
    build(folder)
    settings, local = completion_settings(tmp_path, monkeypatch)
    monkeypatch.setattr(bundle, 'checked_azure_local', lambda *_: None, raising=False)
    manifest = prepare.json_file(folder / 'prepared.json')
    for rel, allowed in (('rehearsal/acceptance.json', True), ('rehearsal/extra.json', False), ('rehearsal/pass/diagnostic-only.json', False)):
        path = folder / rel
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text('{"verdict":"PASS","counted":false}\n')
        session.save(folder / 'prepared.json', dict(manifest, files=dict(manifest['files'], **{rel: bundle.sha(path)})))
        completion_receipt(folder, request=build.request)
        if allowed:
            out = prepare.import_prepared(folder, fetched=fetched, settings=settings, local=local, check_cli=lambda *_: '2.3.4', check_budget=lambda *_: None)
            assert rel not in gate.read_seal(out)['files'] and not (out / 'rehearsal').exists()
        else:
            with pytest.raises(ValueError, match='Unrecognized or missing prepared file'):
                prepare.import_prepared(folder, fetched=fetched, settings=settings, local=local, check_cli=lambda *_: '2.3.4', check_budget=lambda *_: None)
        path.unlink()


def test_rehearse_case_glue_gen0_rerun_and_wall_limit(tmp_path, monkeypatch, capsys):
    import gate_azure_guest as guest
    base, members, plan = rehearsal_fixture(tmp_path / 'fix')
    old_work, old_temp, orig_run = guest.WORK, guest.TEMP, prepare.subprocess.run
    run_env = lambda extra: (lambda cmd, **kw: orig_run(cmd, **({**kw, 'env': {**kw['env'], **extra}} if 'env' in kw else kw)))
    dest = tmp_path / 'out/rehearsal'
    with patch.object(prepare.subprocess, 'run', side_effect=run_env({'REHEARSAL_MODE': 'gen0'})) as run:
        prepare.rehearse(base, members, plan, tmp_path / 'sc-ok', dest)
    assert [c.kwargs['env'].get('HOME') for c in run.call_args_list if 'env' in c.kwargs] == [str(tmp_path / 'sc-ok' / t / 'temp') for t in ('fail-1', 'fail-2', 'pass')]
    assert (guest.WORK, guest.TEMP) == (old_work, old_temp)
    script_text = (tmp_path / 'sc-ok/pass/temp/remote-session.sh').read_text()
    assert not any(k in script_text for k in ('PYTHONHOME', 'LD_LIBRARY_PATH', 'python3.12'))
    assert [l for l in script_text.splitlines() if l.startswith('cd ')] == [f"cd {prepare.shlex.quote(str(tmp_path / 'sc-ok/pass/work'))}"]
    acc = prepare.json_file(dest / 'acceptance.json')
    assert acc['verdict'] == 'PASS' and acc['counted'] is False and acc['platform'] == 'pc'
    assert (acc['gen0Sealed'], acc['gen0Used'], acc['gen0Overridden']) == (plan['probe']['gen0BudgetBytes'], 8388608, True)
    for case in ('fail', 'pass'):
        v = prepare.json_file(dest / case / 'verdict.json')
        assert v['verdict'] == 'PASS' and v['counted'] is False and v['gen0Used'] == 8388608 and v['gen0Overridden'] is True
        assert (dest / case / 'results.sha256').read_text().strip() == v['archiveSha256'] == bundle.sha(dest / case / 'results.tar.gz')
    assert prepare.json_file(dest / 'fail/diagnostic-only.json')['verdict'] == 'INCONCLUSIVE'
    out_lines = capsys.readouterr().out.splitlines()
    for c, w in (('fail', 'worker=exit:2,stage:prelude,marker:none,error:ValueError'),
                 ('pass', 'worker=exit:0,stage:block,marker:none,error:none')):
        assert any(f'rehearsal case={c} verdict=PASS' in line and w in line and 'counted=false' in line for line in out_lines), (c, out_lines)
    for mode, match, frag in (
        ('mismatch', 'rejected probe did not pass importer check', 'reason=probe-importer-mismatch artefacts=archive,'),
        ('bad-cv', 'Rehearsal failed \\(fail\\)', 'rehearsal case=fail verdict=FAIL reason=failed:'),
        ('reject-twice', 'Rehearsal failed \\(fail\\)', 'rehearsal case=fail verdict=FAIL reason=failed:'),
        ('tamper-pass', 'Rehearsal failed \\(pass\\).*importer_ok', 'rehearsal case=pass verdict=FAIL reason=failed:importer_ok'),
    ):
        monkeypatch.setattr(prepare.subprocess, 'run', run_env({'REHEARSAL_MODE': mode}))
        sc = tmp_path / f'sc-{mode}'
        with pytest.raises(ValueError, match=match):
            prepare.rehearse(base, members, plan, sc, tmp_path / f'out-{mode}/rehearsal')
        assert any(frag in line and 'counted=false' in line for line in capsys.readouterr().out.splitlines()), mode
        assert (sc / 'fail-2').exists() == (mode == 'reject-twice'), mode
    monkeypatch.setattr(prepare, 'REHEARSAL_WALL_SECONDS', 0.2)
    monkeypatch.setattr(prepare.subprocess, 'run', run_env({'REHEARSAL_STUB_SLEEP': '1'}))
    orig = guest.REMOTE_SESSION
    for tag, match, frag, script in (
        ('wall', 'rehearsal fail exceeded its wall limit', 'reason=wall-limit', orig),
        ('err', 'Unexpected remote session line', 'reason=error-ValueError', 'no cd line'),
        ('cd2', 'Unexpected remote session line', 'reason=error-ValueError', orig.replace('cd /opt/chrysalis\n', 'cd /opt/chrysalis\n' * 2, 1)),
        ('pyhome2', 'Unexpected remote session line', 'reason=error-ValueError', orig.replace('PYTHONHOME="$PWD/python" ', 'PYTHONHOME="$PWD/python" ' * 2, 1)),
        ('ld2', 'Unexpected remote session line', 'reason=error-ValueError', orig.replace('export LD_LIBRARY_PATH="$PWD/python/lib"\n', 'export LD_LIBRARY_PATH="$PWD/python/lib"\n' * 2, 1)),
        ('py1', 'Unexpected remote session line', 'reason=error-ValueError', orig.replace('"$PWD/python/bin/python3.12"', 'python3', 1)),
        ('py3', 'Unexpected remote session line', 'reason=error-ValueError', orig + '"$PWD/python/bin/python3.12" --version\n'),
    ):
        monkeypatch.setattr(guest, 'REMOTE_SESSION', script)
        with pytest.raises(ValueError, match=match):
            prepare.rehearse(base, members, plan, tmp_path / f'sc-{tag}', tmp_path / f'out-{tag}/rehearsal')
        assert any(f'rehearsal case=fail verdict=FAIL {frag}' in line and 'counted=false' in line for line in capsys.readouterr().out.splitlines()), tag


def test_rehearsal_hard_gate_and_trigger(tmp_path, azure, monkeypatch, capsys):
    for bad_case in ('fail', 'pass'):
        _, build = fake_container(tmp_path / f'fail-{bad_case}', monkeypatch, noise=True, kind='noise')
        monkeypatch.setattr(prepare, 'rehearse_case', lambda c, b, m, p, s, bc=bad_case: dict(
            stub_rehearsal_case(c, b, m, p, s), exitCode=1 if c == bc else (0 if c == 'pass' else 2)))
        out = tmp_path / f'prepared-{bad_case}'
        with pytest.raises(ValueError, match=f'Rehearsal failed \\({bad_case}\\)'):
            build(out)
        assert not (out / 'prepared.json').exists() and not (out / 'rehearsal').exists()
        assert any(f'rehearsal case={bad_case} verdict=FAIL reason=failed:' in line and 'counted=false' in line
                   for line in capsys.readouterr().out.splitlines())
    for mode, kind in (('release', 'controls'), ('change', 'batch-leg-1')):
        _, build_non = fake_container(tmp_path / kind, monkeypatch, mode=mode, kind=kind, noise=False)
        monkeypatch.setattr(prepare, 'rehearse', lambda *a, **kw: pytest.fail('non-noise prepare must skip rehearsal'))
        res = build_non(tmp_path / f'{kind}-prepared')
        assert (res / 'prepared.json').is_file() and not (res / 'rehearsal').exists()


def _run8_obs(spec, job, counts, *, ns_per_block=None, blocks=None, seconds=1.0):
    blocks = (1020 if job['replay'] != 'micro' else 16) if blocks is None else blocks
    def passes(count, ns):
        return [dict(blocks=blocks, wireBytes=9338100, nsPerBlock=ns, bytesPerBlock=0,
                     startTimestamp=400_000_100, elapsedSinceSeriesStartNs=100, **{'pass': i})
                for i in range(1, count + 1)]
    def groups(stage, length):
        return [dict(stage=stage, passIndex=i, elapsedNs=0, delta=dict.fromkeys(session.COUNTERS, 0),
                     cumulative=dict.fromkeys(session.COUNTERS, 0)) for i in range(length + 1)]
    a, b = counts
    ns = ns_per_block if ns_per_block is not None else 62_500 * job['microInvocations']
    data = dict(runtime=spec['runtime'], warmupPasses=a, passes=b, warmupRows=passes(a, ns), rows=passes(b, ns),
                groupBoundaries=groups('warmup', a) + groups('measured', b), stopwatchFrequency=1_000_000_000,
                invocationsPerPass=job['microInvocations'], filter=job['filter'])
    return dict(data=data, identity={k: spec[k] for k in prelude.IDENTITY}, seconds=seconds,
                marks=['MEASURED_END', 'MEASURED_START'])


def test_run8_d1_fast_warming_reaches_one_second_body(tmp_path):
    r = row(pairs=2)
    r.update(id='time/micro-transactions', replay='micro', microFilter='stub', aPairs=2, bPairs=0, chargeSeconds=18)
    d = tmp_path / 'clients'; d.mkdir()
    (d / 'ReplayClient.dll').write_text('fixture bytes')
    for spec in r['sides'].values():
        spec.update(client='clients/ReplayClient.dll', harness='clients/Chrysalis.Benchmarks.dll',
                    dllSha256s=gate.closure_hashes(d))
    r['job'] = prepare.replay_job('micro', 'stub')
    plan, = timing.size_sessions([r], 'release', budget=10, probe=probe_rule(), prelude=True)
    plan.update(probeJob=prepare.replay_job('offline', '*'), orderingProof=None)
    plan = schedule.prepare(plan)
    worker, recipe = schedule.worker_plan(plan), prelude.recipe(plan)
    name = next(iter(recipe['rows']))
    # Fast-warming shape (transactions): cold pass is 3x warm pass (warm 3.35 ms at inv0=22).
    warm_per_inv = 0.00335 / 22.0
    def fake(build, workload, _dest, counts, **opts):
        job = dict(worker['workloads'][workload])
        if 'invocations' in opts:
            job['microInvocations'] = opts['invocations']
        inv = job['microInvocations']
        pass_s = warm_per_inv * inv * (3.0 if tuple(counts) == (1, 1) else 1.0)
        return _run8_obs(worker['builds'][build], job, counts, ns_per_block=pass_s * 1e9 / 16, blocks=16, seconds=1.0)
    applied = prelude.execute(recipe, worker, tmp_path / 'prelude', fake)
    body_s = 60 * warm_per_inv * applied[name]['microInvocations']
    assert body_s >= 1.0 and applied[name]['microInvocations'] == 132


def test_run8_d1_warm_sizing_table_and_run7_estimate_bounds():
    charges = json.loads((gate.GATE / 'gated.json').read_text())['time']['chargeSeconds']
    cases = [
        ('hashing', 23, 0.00949, 49, 2.59),
        ('signing', 41, 0.00431, 191, 1.64),
        ('transactions', 22, 0.00335, 132, 1.26),
        ('plutus', 1, 0.03805, 1, 10.42),
        ('encoding', 1, 0.02255, 1, 6.54),
        ('n2c', 1020, 0.00350, 5829, 1.33),
    ]
    for key, inv0, warm, want_inv, slowest_real in cases:
        rows = [dict(nsPerBlock=warm * 1e9 / 16, blocks=16) for _ in range(60)]
        got_warm, got_inv = bundle.calibrate_micro_warm(rows, inv0)
        assert abs(got_warm - warm) < 1e-12 and got_inv == want_inv, key
        est = bundle.micro_warm_process_seconds(1.0, got_warm, inv0, got_inv)
        allowance = charges['time/micro-' + key]
        assert allowance >= 1.15 * est, (key, allowance, est)
        # D1-6: estimate at run 7's own size >= slowest real process in run 7.
        assert bundle.micro_warm_process_seconds(0.0, got_warm, inv0, inv0) >= slowest_real, key


def test_run8_d1_sizing_evidence_checks_and_single_log_line(tmp_path):
    plan = timed(tmp_path, ordering=False)
    worker, recipe = schedule.worker_plan(plan), prelude.recipe(plan)
    name = next(iter(recipe['rows']))
    def fake(build, workload, _dest, counts, **opts):
        job = dict(worker['workloads'][workload])
        if 'invocations' in opts:
            job['microInvocations'] = opts['invocations']
        return _run8_obs(worker['builds'][build], job, counts)
    logs = []
    directory = tmp_path / 'prelude'
    applied = prelude.execute(recipe, worker, directory, fake, log=logs.append)
    sizing_lines = [l for l in logs if f'prelude {name} sizing ' in l]
    assert len(sizing_lines) == 1 and 'warm ' in sizing_lines[0] and 'invocations 20' in sizing_lines[0]
    archive = tmp_path / 'res.tar.gz'
    with tarfile.open(archive, 'w:gz') as tar:
        tar.add(directory, arcname='prelude')
    with tarfile.open(archive) as tar:
        assert prelude.read(tar, plan) == applied
    raw = {p.name: json.loads(p.read_text()) for p in (directory / 'raw').glob('*.json')}
    # Missing -sizing record refused.
    no_sizing = {k: v for k, v in raw.items() if not k.endswith('-sizing.json')}
    with pytest.raises(ValueError, match='Missing or extra prelude evidence'):
        prelude.derive(recipe, worker, no_sizing)
    # Wrong counts on sizing refused.
    bad_counts = copy.deepcopy(raw)
    bad_counts[name + '-sizing.json']['data']['rows'] = bad_counts[name + '-sizing.json']['data']['rows'][:1]
    bad_counts[name + '-sizing.json']['data']['passes'] = 1
    with pytest.raises(ValueError, match='count mismatch'):
        prelude.derive(recipe, worker, bad_counts)
    # Wrong composition on sizing refused.
    bad_comp = copy.deepcopy(raw)
    bad_comp[name + '-sizing.json']['data']['invocationsPerPass'] += 1
    with pytest.raises(ValueError, match='composition changed'):
        prelude.derive(recipe, worker, bad_comp)
    # Sizing seconds > chargeSeconds refused with CHARGE_EXCEEDED.
    over_sizing = copy.deepcopy(raw)
    over_sizing[name + '-sizing.json']['seconds'] = 9.0
    with pytest.raises(ValueError, match=prelude.CHARGE_EXCEEDED):
        prelude.derive(recipe, worker, over_sizing)
    # Warm pass projecting past chargeSeconds refused with CHARGE_EXCEEDED.
    over_proj = copy.deepcopy(raw)
    for item in over_proj[name + '-sizing.json']['data']['rows']:
        item['nsPerBlock'] *= 10  # 100 ms/pass -> inv=1, projection=2+240*0.01=4.4? Wait: keep inv0=10 -> 0.1s*240/10=2.4; instead make charge=6!
    small_recipe = copy.deepcopy(recipe)
    small_recipe['rows'][name]['chargeSeconds'] = 6
    with pytest.raises(ValueError, match=prelude.CHARGE_EXCEEDED):
        prelude.derive(small_recipe, worker, raw)
    # Extra -sizing record on a non-micro row refused.
    non_micro_worker = copy.deepcopy(worker)
    non_micro_worker['workloads'][name]['replay'] = 'offline'
    with pytest.raises(ValueError, match='Missing or extra prelude evidence'):
        prelude.derive(recipe, non_micro_worker, raw)


def test_run8_d1_micro_charge_floor_eight_seconds(tmp_path):
    r = row(pairs=2)
    r.update(id='time/micro-floor', replay='micro', microFilter='stub', aPairs=2, bPairs=0)
    r.pop('chargeSeconds', None)
    assert timing.charges(r, prelude=True) == 8
    d = tmp_path / 'clients'; d.mkdir()
    (d / 'ReplayClient.dll').write_text('fixture bytes')
    for spec in r['sides'].values():
        spec.update(client='clients/ReplayClient.dll', harness='clients/Chrysalis.Benchmarks.dll',
                    dllSha256s=gate.closure_hashes(d))
    r['job'] = prepare.replay_job('micro', 'stub')
    plan, = timing.size_sessions([r], 'release', budget=10, probe=probe_rule(), prelude=True)
    assert plan['rows'][0]['chargeSeconds'] == 8
    plan.update(probeJob=prepare.replay_job('offline', '*'), orderingProof=None)
    plan = schedule.prepare(plan)
    worker, recipe = schedule.worker_plan(plan), prelude.recipe(plan)
    def fake(build, workload, _dest, counts, **opts):
        job = dict(worker['workloads'][workload])
        if 'invocations' in opts:
            job['microInvocations'] = opts['invocations']
        return _run8_obs(worker['builds'][build], job, counts)
    applied = prelude.execute(recipe, worker, tmp_path / 'prelude', fake)
    assert applied[next(iter(applied))]['microInvocations'] == 20
    # At 6 s, the same raw prelude cannot pass (estimate >= 6.8 s > 6 s).
    raw = {p.name: json.loads(p.read_text()) for p in (tmp_path / 'prelude/raw').glob('*.json')}
    recipe6 = copy.deepcopy(recipe)
    next(iter(recipe6['rows'].values()))['chargeSeconds'] = 6
    with pytest.raises(ValueError, match=prelude.CHARGE_EXCEEDED):
        prelude.derive(recipe6, worker, raw)


def test_run8_d1_rehearsal_sizing_stop_and_no_spare(tmp_path):
    import io
    config = prepare.azure_config(json.loads((gate.GATE / 'gated.json').read_text()))
    config['time']['noise']['Standard_F8als_v7'] = {}
    audit = json.loads((gate.REPO / 'benchmarks/Chrysalis.Benchmarks/audit-allocations.json').read_text())
    selected = gate.select_rows(SimpleNamespace(mode='release', plan=None, only=None), config, audit,
                                plan_entries=json.loads((gate.GATE / 'plans/noise-records.json').read_text()))
    micro_plan = schedule.prepare(prepare.time_plans(dict(gated=config, mode='release', noiseRecords=True, sessionPerRow=False, orderingProof=False,
                                  rows=[dict(item, sides=dict(baseline=side(), candidate=side())) for item in selected]))[1])
    assert all(r.get('reservePairs') == 1 for r in micro_plan['rows'])
    plans = prepare.rehearsal_plans(micro_plan)
    for variant in plans.values():
        assert all('reservePairs' not in r for r in variant['rows'])
        assert len(schedule.worker_plan(variant)['members']) == 12
    # Fail archive whose stop came at the sizing run (sizing line only, no baseline/candidate line) passes rehearsal_checks.
    fail_plan = plans['fail']
    fail_rec = prelude.recipe(fail_plan)
    fail_wl = next(n for n, r in fail_rec['rows'].items() if r['chargeSeconds'] <= 3)
    log_text = '\n'.join([
        f"gate: start provider fly region iad cutoff {fail_plan['measurementCutoffSeconds']}",
        'gate: host processors 8 model fixture',
        'gate: probe kept cv 0.0100 lag1 0.0200',
        f'gate: prelude {fail_wl} calibration seconds 0.5000 invocations 10 allowance 3',
        f'gate: prelude {fail_wl} sizing seconds 4.1000 warm 0.010000 invocations 20 allowance 3',
        'gate: stopped: ' + prelude.CHARGE_EXCEEDED,
        'gate: end exitCode 2 seconds 5.0',
    ]) + '\n'
    arc = tmp_path / 'sizing-fail.tar.gz'
    diag = tmp_path / 'diag.json'
    session.save(diag, dict(diagnosticOnly=True, verdict='INCONCLUSIVE'))
    status = {'completedAllDeclaredRounds': False, 'exitCode': 2, 'reason': prelude.CHARGE_EXCEEDED, 'probe': 'kept'}
    summary = {'logsIncluded': 1, 'logsTruncated': 0, 'logsSkipped': 0, 'linesRedacted': 0,
               'expandedBytes': 1000, 'maxCompressedBytes': 12_000_000, 'maxExpandedBytes': 38_000_000}
    with tarfile.open(arc, 'w:gz') as tar:
        for name, raw_b in (('results/session-status.json', json.dumps(status).encode()),
                            ('results/guest-summary.json', json.dumps(summary).encode()),
                            ('results/session.log', log_text.encode())):
            ti = tarfile.TarInfo(name); ti.size = len(raw_b)
            tar.addfile(ti, io.BytesIO(raw_b))
    out = dict(exitCode=2, partial=False, archiveSha256=bundle.sha(arc),
               importerCode=None, importerError='DIAGNOSTIC ONLY / INCONCLUSIVE', diagnosticPath=diag)
    checks = prepare.rehearsal_checks('fail', arc, fail_plan, out)['checks']
    assert all(checks.values()), {k: v for k, v in checks.items() if not v}


def test_run8_d3_spare_import_completeness_and_s2_cap(tmp_path, monkeypatch):
    import gate_azure_guest as guest
    work = tmp_path / 'vm'; work.mkdir()
    r = row(pairs=5)
    r.update(id='time/micro-demo', replay='micro', microFilter='stub', aPairs=5, bPairs=0, provider='azure', region='eastus2', corpusId='fixture')
    d = work / 'clients'; d.mkdir()
    (d / 'ReplayClient.dll').write_text('fixture bytes')
    for spec in r['sides'].values():
        spec.update(client='clients/ReplayClient.dll', harness='clients/Chrysalis.Benchmarks.dll',
                    dllSha256s=gate.closure_hashes(d))
    r['job'] = prepare.replay_job('micro', 'stub')
    plan, = timing.size_sessions([r], 'change', probe=probe_rule(), prelude=True, reserve=1)
    plan.update(design='noise-band', repeatAllowed=False, probeJob=prepare.replay_job('offline', '*'), orderingProof=None)
    plan = schedule.prepare(plan)
    worker = schedule.worker_plan(plan)
    assert len(worker['members']) == 12  # (5 + 1 spare) * 2
    fingerprint = dict(processorCount=8, vendor_id='fixture', model='1', stepping='1', **{'cpu family': '1'})
    monkeypatch.setattr(session, 'host_fingerprint', lambda: fingerprint)
    monkeypatch.setenv('P2_MACHINE_CREATED_UNIX', str(int(timing.time.time())))
    monkeypatch.setenv('P2_AZURE_REGION', plan['region'])
    monkeypatch.setattr(session, 'detect_platform', lambda region: 'azure')
    def fake_member(spec, job, dest, **opts):
        rec = _run8_obs(spec, job, job['counts'])
        rec['data'].update(replay=job['replay'], processSettings=dict(gcConfiguration=dict(GCGen0MaxBudget=16777216)))
        if dest.parent.name == 'probe':
            for i, it in enumerate(rec['data']['rows']):
                it['nsPerBlock'] += i % 2
        return dict(rec, platform='azure', timingRejectedReasons=[])
    monkeypatch.setattr(session, 'member', fake_member)
    assert timing.run(work, worker, work / 'results', prelude=prelude.recipe(plan))
    applied = prepare.json_file(work / 'prelude/applied.json')
    full_members = prepare.json_file(work / 'results/members.json')
    prelude.verify_population(plan, full_members, applied)
    # Drop one spare member -> verify_population refuses ('missing declared pairs') AND verified_machine refuses.
    spare_ids = {m for b in plan['schedule'] for p in b['pairs'] if p['pair'] == 6 for m in p['members'].values()}
    short_members = [m for m in full_members if m['id'] not in spare_ids]
    with pytest.raises(ValueError, match='missing declared pairs'):
        prelude.verify_population(plan, short_members, applied)
    session.save(work / 'results/members.json', short_members)
    note = tmp_path / 'note'
    session.save(note / 'duration-cost.json', dict(totalEstimateWithReserveUsd=.01, cleanupOutstanding=False, withinSealedGuard=True))
    session.save(note / 'cleanup-proof.json', {'ourAppAbsent': True})
    session.save(note / 'machine.json', dict(provider='azure', platform='azure', machineClass=timing.PROVIDERS['azure']['machine'], region=plan['region']))
    arc = note / 'results.tar.gz'
    with tarfile.open(arc, 'w:gz') as tar:
        for dn in ('results', 'prelude'):
            tar.add(work / dn, arcname=dn)
    (note / 'results.sha256').write_text(bundle.sha(arc) + '\n')
    ev = bundle.verified_machine(note, plan, 0)
    assert ev['invalid'] and 'members differ from the full launched schedule' in ev['invalid']


def test_run8_d4_noise_reporting_exits_and_rule_c_inputs(tmp_path, monkeypatch, capsys):
    import gate_azure
    from test_gate_time import _run8_row, _run8_pairs

    def make_plan(ids, seed=1):
        rows = [dict(_run8_row(rid, a_pairs=16, b_pairs=0, reserve=1), corpusId='c') for rid in ids]
        return dict(design='noise-band', provider='azure', region='eastus2', rows=rows, counts=[180, 60],
                    probe=probe_rule(maxDraws=1), scheduleSeed=seed, vmPrelude=True,
                    destroyGuardSeconds=2574, limitUsd=0.6306, limitWithRepeatUsd=0.6306, repeatAllowed=False)

    def make_payload(plan, specs_by_id=None, *, invalid=None):
        specs_by_id = specs_by_id or {}
        all_ps, applied = [], {}
        for r in plan['rows']:
            wl = schedule.opaque(plan['scheduleSeed'], ['workload', r['id']])
            applied[wl] = {'expectedWork': {'blocks': 1020, 'wireBytes': 0}}
            ps = _run8_pairs(r, a_specs=specs_by_id.get(r['id']))
            for p in ps:
                for s in ('baseline', 'candidate'):
                    for st_k in ('warmupRows', 'rows'):
                        for it in p[s]['data'][st_k]:
                            it['wireBytes'] = 0
            all_ps.extend(ps)
        return dict(pairs=all_ps, invalid=invalid, applied=applied, host={'processorCount': 8}, context={})

    def run_go(case_dir, plans, payloads):
        case_dir.mkdir(parents=True, exist_ok=True)
        seal = dict(mode='release', provider='azure', noiseRecords=True, programStopUsd=40,
                    platform={'size': 'Standard_F8als_v7'}, timePlans=plans)
        gate.write_seal(case_dir, seal)
        launched = []
        monkeypatch.setattr(bundle, 'checked_azure_local', lambda *_: {})
        monkeypatch.setattr(gate_azure, 'reconcile_and_pre_go', lambda *_: None)
        monkeypatch.setattr(bundle, 'azure_notice', lambda *_: {})
        monkeypatch.setattr(gate_azure, 'Ledger', lambda _: SimpleNamespace(money=lambda *_: {'goBookedUsd': 0.5, 'goAttempts': len(launched)}))
        def launch(host, directory, go, number, phase, draw, plan, *rest, **kw):
            launched.append(number)
            session.save(case_dir / 'time/launch-started.json', {})
            return 0, f'app-{number}', None
        monkeypatch.setattr(bundle, 'launch_azure', launch)
        idx = {'i': 0}
        def vm(*a, **kw):
            p = payloads[idx['i']]
            return dict(invalid=p['invalid'], probe={'decision': 'kept'})
        def ap(*a, **kw):
            p = payloads[idx['i']]
            idx['i'] += 1
            return p
        monkeypatch.setattr(bundle, 'verified_machine', vm)
        monkeypatch.setattr(bundle, 'archive_payload', ap)
        rc = bundle.fly_sessions(case_dir, seal, 'go', ('first',), [])
        return rc, launched, capsys.readouterr()

    # D4-1: three rows, row 2 fails band -> rows file has all 3, money written, no records file, exit 3, stats line (not 'Missing valid').
    p0 = make_plan(['time/micro-a', 'time/micro-b', 'time/micro-c'])
    fail_band_specs = {**{(i, 'candidate'): dict(factor=1.12 if i % 2 else 0.88) for i in range(1, 17)}}
    rc, launched, cap = run_go(tmp_path / 'd4_1', [p0], [make_payload(p0, {'time/micro-b': fail_band_specs})])
    assert rc == 3 and (tmp_path / 'd4_1/time/azure-money.json').is_file()
    assert not (tmp_path / 'd4_1/time/0-noise-records.json').exists()
    assert not (tmp_path / 'd4_1/time/noise-records.json').exists()
    assert 'noise band not established (local statistics, no provider error)' in cap.err
    assert 'Missing valid Azure noise results' not in cap.err
    rows_doc = json.loads((tmp_path / 'd4_1/time/0-noise-rows.json').read_text())
    assert rows_doc['finding'] is False and [r['id'] for r in rows_doc['rows']] == ['time/micro-a', 'time/micro-b', 'time/micro-c']
    assert [r['status'] for r in rows_doc['rows']] == ['PASS', 'INCONCLUSIVE', 'PASS']
    assert all(len(r['pairedRatios']) == 16 and r['minMeasuredBodyMs'] > 0 and r['outlier'] is not None for r in rows_doc['rows'])
    assert rows_doc['rows'][1]['band'] is not None and rows_doc['rows'][1]['band'] >= 0.05

    # D4-2: every row passes with finding open -> records + rows + merged written, session 2 launched, exit 3 + finding line.
    p2a = make_plan(['time/micro-a', 'time/micro-b'], seed=1)
    p2b = make_plan(['time/micro-c'], seed=2)
    finding_specs = {
        'time/micro-a': {(2, 'baseline'): dict(factor=1.25), (2, 'candidate'): dict(factor=1.25)},
        'time/micro-b': {(3, 'baseline'): dict(factor=1.25), (3, 'candidate'): dict(factor=1.25)},
    }
    rc, launched, cap = run_go(tmp_path / 'd4_2', [p2a, p2b], [make_payload(p2a, finding_specs), make_payload(p2b)])
    assert rc == 3 and launched == [0, 1]
    assert (tmp_path / 'd4_2/time/0-noise-records.json').is_file()
    assert (tmp_path / 'd4_2/time/1-noise-records.json').is_file()
    assert (tmp_path / 'd4_2/time/noise-records.json').is_file()
    assert (tmp_path / 'd4_2/time/azure-money.json').is_file()
    assert 'outlier finding open for main, nothing may be frozen' in cap.err
    assert json.loads((tmp_path / 'd4_2/time/0-noise-rows.json').read_text())['finding'] is True

    # D4-3: session 0 refused on stats -> session 1 STILL launched, exit 3, no merged file.
    rc, launched, cap = run_go(tmp_path / 'd4_3', [p2a, p2b], [make_payload(p2a, {'time/micro-a': fail_band_specs}), make_payload(p2b)])
    assert rc == 3 and launched == [0, 1]
    assert not (tmp_path / 'd4_3/time/0-noise-records.json').exists()
    assert (tmp_path / 'd4_3/time/1-noise-records.json').is_file()
    assert not (tmp_path / 'd4_3/time/noise-records.json').exists()

    # D4-4: session 0 refused on stats, session 1 invalid -> exit 2, no merged file.
    rc, launched, cap = run_go(tmp_path / 'd4_4', [p2a, p2b], [make_payload(p2a, {'time/micro-a': fail_band_specs}), make_payload(p2b, invalid='session invalid: fixture')])
    assert rc == 2 and launched == [0, 1] and not (tmp_path / 'd4_4/time/noise-records.json').exists()

    # D4-5: passing go with no finding -> writes rows + records per session + merged + money, exits 0.
    rc, launched, cap = run_go(tmp_path / 'd4_5', [p2a, p2b], [make_payload(p2a), make_payload(p2b)])
    assert rc == 0 and launched == [0, 1]
    assert all((tmp_path / 'd4_5/time' / f'{n}-noise-{k}.json').is_file() for n in (0, 1) for k in ('rows', 'records'))
    assert (tmp_path / 'd4_5/time/noise-records.json').is_file() and (tmp_path / 'd4_5/time/azure-money.json').is_file()

    # D4-6: Rule C inputs preserved on compile-share failure, stability failure, and 1-admitted-pair failure.
    p6 = make_plan(['time/micro-jit', 'time/micro-stab', 'time/micro-one'])
    jit_specs = {(1, 'baseline'): dict(jit_ticks=1_000_000_000)}
    stab_specs = {(i, 'baseline'): dict(meas_groups=[1.0, 1.0, 1.15]) for i in range(1, 17)}
    one_specs = {(i, 'baseline'): dict(rejected=['outside CPU']) for i in range(2, 17)}
    rc, _, _ = run_go(tmp_path / 'd4_6', [p6], [make_payload(p6, {'time/micro-jit': jit_specs, 'time/micro-stab': stab_specs, 'time/micro-one': one_specs})])
    assert rc == 3
    by_id = {entry['id']: entry for entry in json.loads((tmp_path / 'd4_6/time/0-noise-rows.json').read_text())['rows']}
    for bad_id in ('time/micro-jit', 'time/micro-stab'):
        entry = by_id[bad_id]
        assert entry['status'] == 'INCONCLUSIVE' and len(entry['pairedRatios']) == 16 and len(entry['checks']) == 2
        for chk in entry['checks']:
            assert 'summedJitMs' in chk['quiescence'] and 'summedMeasuredBodyMs' in chk['quiescence']
            assert len(chk['stability']) == 3 and all(len(c['pairedRatios']) == 16 for c in chk['stability'])
    assert by_id['time/micro-one']['pairedRatios'] == []


def test_run8_d9_one_session_noise_plans_match_full_plan():
    config = prepare.azure_config(json.loads((gate.GATE / 'gated.json').read_text()))
    config['time']['noise']['Standard_F8als_v7'] = {}
    audit = json.loads((gate.REPO / 'benchmarks/Chrysalis.Benchmarks/audit-allocations.json').read_text())
    def seal_plans(filename):
        entries = json.loads((gate.GATE / 'plans' / filename).read_text())
        selected = gate.select_rows(SimpleNamespace(mode='release', plan=None, only=None), config, audit, plan_entries=entries)
        seal = dict(gated=config, mode='release', noiseRecords=True, sessionPerRow=False, orderingProof=False,
                    rows=[dict(item, sides=dict(baseline=side(), candidate=side())) for item in selected])
        return prepare.time_plans(seal)
    full_s0, full_s1 = seal_plans('noise-records.json')
    replay_only, = seal_plans('noise-records-replay.json')
    micro_only, = seal_plans('noise-records-micro.json')
    for single, expected, nums in (
        (replay_only, full_s0, [1518, 2574, 2229, 0.6306]),
        (micro_only, full_s1, [4836, 6390, 6045, 1.2824]),
    ):
        assert [r['id'] for r in single['rows']] == [r['id'] for r in expected['rows']]
        assert [single[k] for k in ('rawSeconds', 'destroyGuardSeconds', 'measurementCutoffSeconds', 'limitUsd')] == nums
        assert [expected[k] for k in ('rawSeconds', 'destroyGuardSeconds', 'measurementCutoffSeconds', 'limitUsd')] == nums


def test_w_prepare_time_plans_refuses_missing_noise_on_change_evaluated_rows():
    config = prepare.azure_config(json.loads((gate.GATE / 'gated.json').read_text()))
    audit = json.loads((gate.REPO / 'benchmarks/Chrysalis.Benchmarks/audit-allocations.json').read_text())

    def build_seal(mode, entries, *, noise_records=False, azure_noise=None):
        cfg = copy.deepcopy(config)
        if azure_noise is not None:
            cfg['time']['noise']['Standard_F8als_v7'] = azure_noise
        selected = gate.select_rows(SimpleNamespace(mode=mode, plan=None, only=None), cfg, audit,
                                    plan_entries=dict(entries=entries, noiseRecords=noise_records))
        return dict(gated=cfg, mode=mode, noiseRecords=noise_records, sessionPerRow=False, orderingProof=False,
                    rows=[dict(item, sides=dict(baseline=side(), candidate=side())) for item in selected])

    # 1. Controls release seal with missing Azure noise refuses at seal time ($0), including C5' alone.
    c5_only = [{'id': 'time/preprod-c5-prime-offline', 'kind': 'time', 'replay': 'offline',
                'aPairs': 16, 'pairs': 24, 'chargeSeconds': 13, 'expected': {'release': 'FAIL'}}]
    with pytest.raises(ValueError, match='Missing frozen Azure noise record'):
        prepare.time_plans(build_seal('release', c5_only, azure_noise={}))

    # 2. Batch Leg 1 / bisect / change-mode RC seals with missing Azure noise refuse at seal time.
    change_entries = [{'id': 'time/preprod-offline'}, {'id': 'time/micro-hashing'}]
    with pytest.raises(ValueError, match='Missing frozen Azure noise record'):
        prepare.time_plans(build_seal('change', change_entries, azure_noise={}))

    # 3. Partial missing noise (one micro missing in change mode) refuses at seal time.
    partial_noise = {'time/preprod-offline': config['time']['noise']['Standard_F8als_v7']['time/preprod-offline']}
    with pytest.raises(ValueError, match='Missing frozen Azure noise record'):
        prepare.time_plans(build_seal('change', change_entries, azure_noise=partial_noise))

    # 4. recorded-only and smoke rows without noise do not fail when gated rows have noise.
    rec_entries = [
        {'id': 'time/preprod-offline'},
        {'id': 'time/preprod-custom-offline', 'kind': 'time', 'replay': 'offline', 'rowClass': 'recorded-only',
         'explanation': 'note', 'pairs': 16},
    ]
    assert prepare.time_plans(build_seal('change', rec_entries, azure_noise=partial_noise))
    smoke_entries = [{'id': 'time/preprod-c4-tcp', 'kind': 'time', 'replay': 'tcp', 'aPairs': 5, 'pairs': 2,
                      'chargeSeconds': 22, 'expected': 'smoke'}]
    assert prepare.time_plans(build_seal('release', smoke_entries, azure_noise={}))

    # 5. noiseRecords=True with empty Azure noise still succeeds.
    assert prepare.time_plans(build_seal('release', change_entries, noise_records=True, azure_noise={}))


def test_w_controls_timing_plan_seals_a16_with_frozen_noise():
    import gate_azure_guest as guest
    config = prepare.azure_config(json.loads((gate.GATE / 'gated.json').read_text()))
    audit = json.loads((gate.REPO / 'benchmarks/Chrysalis.Benchmarks/audit-allocations.json').read_text())
    entries = json.loads((gate.GATE / 'plans/controls-timing.json').read_text())
    selected = gate.select_rows(SimpleNamespace(mode='release', plan=None, only=None), config, audit, plan_entries=entries)
    seal = dict(gated=config, mode='release', noiseRecords=False, sessionPerRow=False, orderingProof=True,
                rows=[dict(item, sides=dict(baseline=side(), candidate=side())) for item in selected])
    plans = prepare.time_plans(seal)
    assert len(plans) == 1
    plan = plans[0]
    assert [plan[k] for k in ('rawSeconds', 'measurementCutoffSeconds', 'destroyGuardSeconds', 'limitUsd')] == [3700, 4738, 5083, 1.0765]
    guest.results_limits(plan, strict=True)
    assert [r['id'] for r in plan['rows']] == [
        'time/preprod-c2-offline', 'time/preprod-c3-offline',
        'time/preprod-c5-prime-offline', 'time/preprod-c4-tcp',
    ]
    for r in plan['rows']:
        assert r['noise'] is not None and timing.noise_band(r['noise'], 'azure') is not None


MICROS = [f'time/micro-{name}' for name in ('hashing', 'signing', 'transactions', 'plutus', 'encoding', 'n2c')]
UNIONS = [f'time/micro-{name}' for name in ('unions-read', 'unions-switch', 'unions-construct', 'unions-nested', 'field-read')]
SECOND, THIRD, FOURTH, FIFTH = ([rid.replace('unions-', f'unions-{family}-') for rid in UNIONS] for family in ('second', 'third', 'fourth', 'fifth'))
# SB-568 plan section 3 and SB568-READ32 (hand arithmetic, proved here), per session: (raw, cutoff, guard) seconds and each row's (aPairs, bPairs).
LEG_FIGURES = {
    'sb4-leg1': [((2908, 3828, 4173), [(0, 16), (0, 16), (0, 32), (0, 32), (0, 16)])],
    # SB568-READ32: the third, fourth and fifth read rows run at their 32 calibration pairs: SB-6 splits into two sessions, SB-8's second grows.
    # SB568-SB5-CONSTRUCT: SB-5 drops the third construct and keeps one session.
    'sb5-leg1': [((2576, 3446, 3791), [(0, 32), (0, 16), (0, 32), (0, 16)])],
    'sb6-leg1': [((1656, 2388, 2733), [(0, 16), (0, 32)]), ((1836, 2595, 2940), [(0, 32), (0, 32), (0, 16)])],
    'sb8-leg1': [((2934, 3858, 4203), [(0, 40), (0, 34)]),
                 ((2746, 3641, 3986), [(0, 16), (0, 16), (0, 32), (0, 32)]),
                 ((2660, 3542, 3887), [(0, 16), (0, 16), (0, 32), (0, 16)])],
}


@pytest.mark.parametrize('name, mode, sessions', [
    ('b1-leg1', 'change', [(['time/preprod-tcp', 'time/preprod-offline'], 168, 0.961), (MICROS, 220, 1.2824)]),
    ('b1-leg1', 'release', [(['time/preprod-tcp', 'time/preprod-offline'], 184, 1.0105),
                            (['time/micro-plutus', 'time/micro-signing'], 176, 1.3401),
                            (['time/micro-encoding', 'time/micro-hashing'], 184, 1.0847),
                            (['time/micro-transactions', 'time/micro-n2c'], 184, 0.9362)]),
    ('head-vs-1714', 'release', [(['time/preprod-tcp', 'time/preprod-offline'], 184, 1.0105),
                                 (['time/micro-encoding', 'time/micro-signing'], 184, 1.0682),
                                 (['time/micro-n2c', 'time/micro-hashing'], 184, 0.7375)]),
    ('sb3-leg1', 'change', [(UNIONS, 218, 0.9115)]),
    ('sb4-leg1', 'change', [(SECOND, 250, 0.9527)]),
    ('sb5-leg1', 'change', [([THIRD[0], THIRD[1], THIRD[3], THIRD[4]], 216, 0.9032)]),
    ('sb6-leg1', 'change', [([FOURTH[4], FOURTH[0]], 116, 0.6797), ([FOURTH[2], FOURTH[3], FOURTH[1]], 182, 0.7045)]),
    ('sb8-leg1', 'change', [(['time/preprod-offline', 'time/preprod-tcp'], 168, 0.961),
                            (['time/micro-encoding', 'time/micro-n2c', FIFTH[2], FIFTH[0]], 216, 0.928),
                            ([FIFTH[4], 'time/micro-transactions', FIFTH[3], FIFTH[1]], 184, 0.9115)]),
])
def test_batch_live_plan_files_seal_their_sessions(name, mode, sessions):
    import fnmatch
    import gate_azure_guest as guest
    config = prepare.azure_config(json.loads((gate.GATE / 'gated.json').read_text()))
    audit = json.loads((gate.REPO / 'benchmarks/Chrysalis.Benchmarks/audit-allocations.json').read_text())
    entries = json.loads((gate.GATE / f'plans/{name}.json').read_text())
    selected = gate.select_rows(SimpleNamespace(mode=mode, plan=None, only=None), config, audit, plan_entries=entries)
    areas = config['_batchAreas']
    named = [rid for rid in config['time']['required']
             if any(fnmatch.fnmatchcase(rid, pattern) for area in areas for pattern in config['areas'][area]['time'])]
    # A plan's entries are the rows it selects whatever its areas name (gate.py:727); sb3-leg1 times its 5 listed rows by Main's
    # ruling 4 (build/DECISIONS.md:1713-1716), and the other plans' areas name exactly HEAD's (B1 leg 2's) rows.
    assert not config['_noiseRecords'] and [r['id'] for r in selected] == [e['id'] for e in entries['entries']]
    if name in ('sb3-leg1', 'sb4-leg1', 'sb5-leg1', 'sb6-leg1'):
        cal = lambda n: json.loads((gate.GATE / f'plans/noise-records-{n}.json').read_text())['entries']
        assert areas == ['CBOR decode']
        # Every leg times each row at its calibration pairs, x14 to x16 read at 32 (SB568-READ32, as NESTED-B32-L1 for nested);
        # sb5-leg1 drops the third construct, which has no frozen record (SB568-SB5-CONSTRUCT).
        leg_cal = [e for e in cal({'sb3-leg1': 'x11', 'sb4-leg1': 'x13', 'sb5-leg1': 'x14', 'sb6-leg1': 'x15'}[name])
                   if (name, e['id']) != ('sb5-leg1', 'time/micro-unions-third-construct')]
        assert [(r['id'], r['pairs'], r['chargeSeconds']) for r in selected] == [
            (e['id'], e['aPairs'], e['chargeSeconds']) for e in leg_cal + ([] if name == 'sb3-leg1' else cal('x11')[-1:])]
    elif name == 'sb8-leg1':
        assert areas == ['CBOR decode', 'CBOR encode and re-serialisation', 'Network receive', 'Transaction building and fees']
        assert [(r['id'], r['pairs']) for r in selected] == [(FIFTH[0], 32), (FIFTH[1], 16), (FIFTH[2], 32), (FIFTH[3], 32), (FIFTH[4], 16),
                                                              ('time/micro-encoding', 16), ('time/micro-n2c', 16), ('time/micro-transactions', 16),
                                                              ('time/preprod-offline', 40), ('time/preprod-tcp', 34)]
    else:
        assert [r['id'] for r in selected] == (config['time']['required'] if name == 'b1-leg1' else named)
        assert named == [e['id'] for e in json.loads((gate.GATE / 'plans/head-vs-1714.json').read_text())['entries']]
    seal = dict(gated=config, mode=mode, noiseRecords=False, sessionPerRow=False, orderingProof=False,
                rows=[dict(item, sides=dict(baseline=side(), candidate=side())) for item in selected])
    plans = prepare.time_plans(seal)
    assert [([r['id'] for r in plan['rows']], (guest.results_limits(plan, strict=True)[1] - guest.MAX_RESULTS)
             // guest.PER_PROCESS_EXPANDED, plan['limitUsd']) for plan in plans] == sessions
    assert all(r['noise'] is not None and timing.noise_band(r['noise'], 'azure') is not None for plan in plans for r in plan['rows'])
    if name in LEG_FIGURES:
        assert [((plan['rawSeconds'], plan['measurementCutoffSeconds'], plan['destroyGuardSeconds']), [(r['aPairs'], r['bPairs']) for r in plan['rows']])
                for plan in plans] == LEG_FIGURES[name]
        assert not any(plan['repeatAllowed'] or plan['limitWithRepeatUsd'] != plan['limitUsd'] for plan in plans)
    if name == 'sb5-leg1':
        # CAL-X14-CONSTRUCT and SB568-SB5-CONSTRUCT: the third construct has no frozen record, so sb5-leg1 leaves it out (it prepares above)
        # and a change seal that gates it fails closed.
        construct = dict(id='time/micro-unions-third-construct', kind='time', pairs=32, chargeSeconds=8)
        assert construct['id'] not in [r['id'] for plan in plans for r in plan['rows']]
        gated = gate.select_rows(SimpleNamespace(mode=mode, plan=None, only=None), config, audit, plan_entries=dict(entries, entries=entries['entries'] + [construct]))
        with pytest.raises(ValueError, match='Missing frozen Azure noise record for change-evaluated row'):
            prepare.time_plans(dict(seal, rows=[dict(item, sides=dict(baseline=side(), candidate=side())) for item in gated]))


ENC_SIDES = dict(baseline=side('10.0.9', 'pin'), candidate=side('11.0.0', 'head'))


def enc_plans(name, mode, *, keep_target=True, no_noise=False, edit=None, entry=None):
    """Seal a tracked plan file through select_rows and time_plans, with distinct baseline and candidate builds."""
    config = prepare.azure_config(json.loads((gate.GATE / 'gated.json').read_text()))
    if not keep_target:
        config['time'].pop('releaseWarmPass', None)
    if no_noise:
        config['time']['noise']['Standard_F8als_v7'] = {}
    if edit:
        edit(config)
    audit = json.loads((gate.REPO / 'benchmarks/Chrysalis.Benchmarks/audit-allocations.json').read_text())
    entries = json.loads((gate.GATE / f'plans/{name}.json').read_text())
    if entry:
        next(item for item in entries['entries'] if item['id'] == 'time/micro-encoding').update(entry)
    selected = gate.select_rows(SimpleNamespace(mode=mode, plan=None, only=None), config, audit, plan_entries=entries)
    seal = dict(gated=config, mode=mode, noiseRecords=config['_noiseRecords'], sessionPerRow=False, orderingProof=False,
                rows=[dict(item, sides=copy.deepcopy(ENC_SIDES)) for item in selected])
    return prepare.time_plans(seal)


def enc_prelude(tmp_path, plans, warm, *, row_id='time/micro-encoding'):
    """VM prelude of one micro row on fakes whose passes take `warm` seconds per invocation."""
    plan, = [plan for plan in plans if row_id in [r['id'] for r in plan['rows']]]
    schedule.prepare(plan)
    worker, recipe = schedule.worker_plan(plan), prelude.recipe(plan)
    name = schedule.opaque(plan['scheduleSeed'], ['workload', row_id])
    recipe = dict(recipe, rows={name: recipe['rows'][name]})
    calls = []

    def fake(build, workload, dest, counts, *, invocations=None):
        job = dict(worker['workloads'][workload])
        if invocations is not None:
            job['microInvocations'] = invocations
        calls.append((dest.name.removeprefix(name + '-'), build, job['microInvocations']))
        record = observation(worker['builds'][build], job, counts)
        for item in record['data']['warmupRows'] + record['data']['rows']:
            item['nsPerBlock'] = warm * job['microInvocations'] * 1e9 / item['blocks']
        return record
    directory = tmp_path / f'prelude-{warm}'
    applied = prelude.execute(recipe, worker, directory, fake)
    raw = {path.name: json.loads(path.read_text()) for path in (directory / 'raw').glob('*.json')}
    return plan, worker, recipe, name, calls, applied, raw


@pytest.mark.parametrize('warm, invocations', [(.02442, 3), (.02255, 4), (.0349, 3), (.0233, 4)])
def test_enc_size_release_encoding_sizes_to_row_target_with_one_count_on_both_sides(tmp_path, warm, invocations):
    # 1.7.14 on Azure: 24.42 ms per pass at inv0 1 (HEAD1), run 7 22.55 ms; the last two sit at the 3 and 4 edges.
    plan, worker, recipe, name, calls, applied, raw = enc_prelude(tmp_path, enc_plans('head-vs-1714', 'release'), warm)
    row, = [r for r in plan['rows'] if r['id'] == 'time/micro-encoding']
    assert (row['chargeSeconds'], row['job'].get('microWarmPassSeconds'), recipe['rows'][name]['chargeSeconds']) == (30, .07, 30)
    assert all('microWarmPassSeconds' not in r['job'] and r['chargeSeconds'] == 8 for r in plan['rows'] if r is not row)
    builds = recipe['rows'][name]['builds']
    assert builds['baseline'] != builds['candidate']
    # Calibration and sizing run on the baseline build only; both sides then run the one sized count.
    assert calls == [('calibration', builds['baseline'], 16), ('sizing', builds['baseline'], 1),
                     ('baseline', builds['baseline'], invocations), ('candidate', builds['candidate'], invocations)]
    assert applied[name]['microInvocations'] == invocations
    effective = prelude.apply(dict(worker, blocks=[block for block in worker['blocks'] if block['workload'] == name]), applied)
    assert effective['workloads'][name]['microInvocations'] == invocations
    members = {effective['members'][m]['build'] for block in effective['blocks'] for m in block['members']}
    assert members == {builds['baseline'], builds['candidate']}
    assert {r['data']['invocationsPerPass'] for key, r in raw.items() if key.endswith(('-baseline.json', '-candidate.json'))} == {invocations}
    # 30 s holds the projection max(2, dry) + 240 x warm x inv / inv0 at 3 and 4 invocations; 23 s refuses those above it.
    projection = 2 + 240 * warm * invocations
    assert projection <= 30
    if projection > 23:
        with pytest.raises(ValueError, match=prelude.CHARGE_EXCEEDED):
            prelude.derive(dict(recipe, rows={name: dict(recipe['rows'][name], chargeSeconds=23)}), worker, raw)


def test_enc_size_change_mode_keeps_the_frozen_pass_size(tmp_path):
    _, worker, recipe, name, calls, applied, _ = enc_prelude(tmp_path, enc_plans('head-vs-1714', 'change'), .02442)
    assert recipe['rows'][name]['chargeSeconds'] == 23 and 'microWarmPassSeconds' not in worker['workloads'][name]
    assert applied[name]['microInvocations'] == 1 and [count for *_, count in calls] == [16, 1, 1, 1]


@pytest.mark.parametrize('name, mode, no_noise', [
    ('b1-leg1', 'change', False), ('head-vs-1714', 'change', False), ('controls-timing', 'release', False),
    ('noise-records', 'release', True), ('noise-records-micro', 'release', True),
])
def test_enc_size_change_noise_and_controls_plans_are_byte_identical(name, mode, no_noise):
    plans = enc_plans(name, mode, no_noise=no_noise)
    assert plans and gate.encoded(plans) == gate.encoded(enc_plans(name, mode, keep_target=False, no_noise=no_noise))
    charges = json.loads((gate.GATE / 'gated.json').read_text())['time']['chargeSeconds']
    for plan in plans:
        for r in plan['rows']:
            assert 'microWarmPassSeconds' not in r['job']
            if r['replay'] == 'micro':
                assert r['chargeSeconds'] == max(charges[r['id']], 8), r['id']


@pytest.mark.parametrize('target', [
    [], {'time/micro-unknown': dict(seconds=.07, chargeSeconds=30)},
    {'time/preprod-offline': dict(seconds=.07, chargeSeconds=30)},
    {'time/micro-encoding': dict(seconds=.07, chargeSeconds=22)},
    {'time/micro-encoding': dict(seconds=0.0, chargeSeconds=30)},
    {'time/micro-encoding': dict(seconds=.07)},
    {'time/micro-encoding': dict(seconds=.07, chargeSeconds=30.0)},
    {'time/micro-encoding': dict(seconds=.07, chargeSeconds=30, extra=1)},
    *[{'time/micro-encoding': dict(seconds=bad, chargeSeconds=30)} for bad in (1.01, True, float('nan'), float('inf'))],
])
def test_enc_size_invalid_release_target_is_refused(target):
    def edit(config):
        config['time']['releaseWarmPass'] = target
    for mode in ('release', 'change'):
        with pytest.raises(ValueError, match='Invalid release warm-pass target'):
            enc_plans('head-vs-1714', mode, edit=edit)


@pytest.mark.parametrize('seconds', [1, 1.0])
def test_enc_size_release_target_of_one_second_is_valid_as_int_or_float(seconds):
    def edit(config):
        config['time']['releaseWarmPass']['time/micro-encoding']['seconds'] = seconds
    rows = [r for plan in enc_plans('head-vs-1714', 'release', edit=edit) for r in plan['rows']]
    assert [r['job'].get('microWarmPassSeconds') for r in rows if r['id'] == 'time/micro-encoding'] == [seconds]


@pytest.mark.parametrize('mode', ['change', 'release'])
@pytest.mark.parametrize('charge', [22.5, 24.0, False, '31', None])
def test_enc_size_invalid_plan_entry_charge_is_refused_before_the_release_floor(mode, charge):
    with pytest.raises(ValueError, match='Invalid declared process charge'):
        enc_plans('head-vs-1714', mode, entry=dict(chargeSeconds=charge))


@pytest.mark.parametrize('mode', ['change', 'release'])
def test_enc_size_plan_entry_charge_above_the_release_floor_survives(mode):
    rows = [r for plan in enc_plans('head-vs-1714', mode, entry=dict(chargeSeconds=31)) for r in plan['rows']]
    assert [r['chargeSeconds'] for r in rows if r['id'] == 'time/micro-encoding'] == [31]


def test_w_seal_diff_round_trip_two_micro_sessions_leg2(tmp_path, azure, monkeypatch):
    def make_leg2(name, commit):
        root = tmp_path / name
        _, build = fake_container(root, monkeypatch, mode='release', kind='batch-leg-2', commit=commit)
        az_machine = timing.PROVIDERS['azure']['machine']
        micros = {'hashing': 9, 'signing': 8, 'encoding': 23, 'n2c': 10}
        required = ['time/preprod-offline', *(f'time/micro-{k}' for k in micros)]
        cfg = prepare.json_file(gate.GATE / 'gated.json')
        cfg['areas']['fixture']['time'] = ['time/preprod-*', 'time/micro-*']
        cfg['time']['required'] = required
        cfg['time']['chargeSeconds'] = {f'time/micro-{k}': v for k, v in micros.items()}
        cfg['time']['micro'] = {k: 'demo-filter' for k in micros}
        cfg['time']['noise'][az_machine] = {
            rid: dict(band=0.01, design='long', machine=az_machine, sourceSeal='a' * 64) for rid in required}
        session.save(gate.GATE / 'gated.json', cfg)
        session.save(gate.REPO / 'selection.json', dict(entries=[{'id': rid} for rid in required], noiseRecords=False, areas=['fixture']))
        directory = build(tmp_path / (name + '-prepared'))
        portable = prepare.json_file(directory / 'prepared.json')
        seal = prepare.json_file(directory / 'plan.json')
        assert len(seal['timePlans']) == 3
        assert [[r['id'] for r in tp['rows']] for tp in seal['timePlans'][1:]] == [
            ['time/micro-encoding', 'time/micro-signing'], ['time/micro-n2c', 'time/micro-hashing']]
        _, payload = prepare.inputs(fake_inputs(root))
        seal.update(files=portable['files'], payloadManifests=payload, platform=azure, programStopUsd=40)
        session.save(directory / 'input/azure-local.json', dict(azureToolingCommit=TOOLING['toolingCommit'],
                                                               azureToolingTree=TOOLING['toolingTree']))
        seal['files']['input/azure-local.json'] = bundle.sha(directory / 'input/azure-local.json')
        gate.write_seal(directory, seal)
        return directory, seal
    old, _ = make_leg2('old', 'a')
    new, _ = make_leg2('new', 'c')
    verdicts = [tmp_path / f'{seat}.json' for seat in ('astra', 'opus')]
    for seat, path in zip(('astra', 'opus'), verdicts):
        session.save(path, dict(seat=seat, verdict='APPROVED', sealId=gate.digest(old / 'seal.json')))
    assert batch.seal_diff(old, new, approvals=verdicts)
