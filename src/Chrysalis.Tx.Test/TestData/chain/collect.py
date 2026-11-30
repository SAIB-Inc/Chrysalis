#!/usr/bin/env python3
"""Collect the IN5 chain corpus: 30 public Cardano mainnet script transactions with the outputs they spend and reference.

Run once, on the build box, never in CI and never from a test. It verifies the held corpus, takes 10 Plutus transactions
per language, and resolves each spent or referenced output from the held range or from the producer's block, fetched by
point from IOG's public relay and checked by header hash, body hash and transaction id. Koios's keyless API only names
each producer's block hash and slot; its replies go to the run's evidence folder, never into the corpus."""
import argparse
import collections
import datetime as dt
import itertools
import json
import socket
import struct
import sys
import time
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parents[4]
sys.dont_write_bytecode = True
sys.path.insert(0, str(ROOT / 'benchmarks' / 'scripts'))
import corpus_verify as cv  # noqa: E402
from n2n_replay_server import receive_exact  # noqa: E402

CORPUS, CORPUS_ID = 'mainnet-203130896', '2fb51c748a69407a4bc277122d8ca8606db0f3d8f689d6b342ff29e7f8856967'
INDEX = '804b92ee53555eb1c98e82199418250b52f6879c2bfd09a89bb3feb0cec19d9c'
MAGIC, PROTOCOL_MAJOR, RELAY = 764824073, 11, ('backbone.cardano.iog.io', 3001)
KOIOS, KOIOS_API = 'https://api.koios.rest/api/v1/tx_cbor?select=tx_hash,block_hash,absolute_slot', 'v1.4.2'
BATCH, QUOTA, PER_CONNECTION, PER_LANGUAGE, TAGS = 12, 10, 20, 10, (0, 1, 2, 3)
G1 = 'src/Chrysalis.Network.Tests/Fixtures/Preprod/current-protocol-parameters.json'
SETS = [frozenset(c) for n in (1, 2, 3) for c in itertools.combinations((1, 2, 3), n)]
LICENCE = ['Cardano mainnet blockchain data, public. No licence is granted or asserted by the capturer.',
           'Transactions hold content written by third parties: compiled Plutus scripts, datums, inline datums, redeemers, '
           'asset names and addresses, which may include personal data or copyrighted text. Auxiliary data (metadata) is left out.',
           'Source: public bootstrap relays run by IOG and the Cardano Foundation. Koios was used only to look up block points; '
           'no Koios reply is stored.']


class Fail(Exception):
    """A failure in one stage: koios, relay, hash or selection."""


def head(major, value):
    if value < 24:
        return bytes([major << 5 | value])
    size = 1 if value < 256 else 2 if value < 65536 else 4 if value < 2 ** 32 else 8
    return bytes([major << 5 | 23 + size.bit_length()]) + value.to_bytes(size, 'big')


def enc(value):
    """Minimal CBOR writer: booleans, integers of both signs, byte strings, lists and maps."""
    if isinstance(value, bool):
        return b'\xf5' if value else b'\xf4'
    if isinstance(value, int):
        return head(0, value) if value >= 0 else head(1, -1 - value)
    if isinstance(value, bytes):
        return head(2, len(value)) + value
    if isinstance(value, list):
        return head(4, len(value)) + b''.join(map(enc, value))
    return head(5, len(value)) + b''.join(enc(key) + enc(item) for key, item in value.items())


def language_views(models):
    """The ledger's language views for each language set: V2 and V3 under keys 1 and 2, V1 under h'00' in its legacy form."""
    legacy = b'\x9f' + b''.join(map(enc, models[1])) + b'\xff'
    entries = {2: (1, models[2]), 3: (2, models[3]), 1: (b'\x00', legacy)}
    return {s: enc({key: value for language, (key, value) in entries.items() if language in s}) for s in SETS}


def outrefs(body):
    """The outputs a transaction spends and references, each once, in body order."""
    fields, refs = cv.fields(body), []
    for key in (0, 18):
        for item in cv.array(cv.untag(fields[key])) if key in fields else []:
            pair = cv.array(item, 2)
            ref = (cv.byte_string(pair[0]), cv.uint(pair[1]))
            refs += [ref] * (ref not in refs)
    return refs


def output(body_raw, valid, index):
    """The output a transaction created: a valid one its outputs, an invalid one only its collateral return."""
    fields = cv.fields(cv.decode(body_raw))
    outputs = cv.array(fields[1])
    if valid and index < len(outputs):
        return outputs[index].raw
    cv.require(not valid and index == len(outputs) and 16 in fields, 'Spent output does not exist')
    return fields[16].raw


def held_corpus(corpus):
    """Verify the held corpus; return its headers, block parts and the verification result."""
    cv.require(corpus.name == CORPUS and cv.digest((corpus / 'sha256.json').read_bytes()) == INDEX, 'Wrong held corpus')
    files = {str(p.relative_to(corpus)): cv.digest(p.read_bytes()) for p in sorted(corpus.rglob('*')) if p.is_file()}
    files.pop('sha256.json')
    cv.require(files == json.loads((corpus / 'sha256.json').read_bytes()), 'Held corpus files differ from their index')
    result = cv.verify(corpus, None, corpus / 'relay-b')
    payload = result['payload']
    headers, _, _, frames = cv.conversation(payload['server-to-client.bin'], payload['client-to-server.bin'],
                                            result['range'], network_magic=MAGIC)
    blocks = [cv.array(cv.array(cv.embedded(cv.array(item, 2)[1]), 2)[1], 5) for item in cv.messages(frames)[1:-1]]
    return headers, blocks, result


def walk(headers, blocks, models):
    """Every transaction of the range by id, and the ones with redeemers, each with its language set."""
    views, candidates, everything, sets = language_views(models), [], {}, collections.Counter()
    for header, parts in zip(headers, blocks):
        invalid = {cv.uint(i) for i in cv.array(parts[4])}
        for i, (body, wit) in enumerate(zip(cv.array(parts[1]), cv.array(parts[2]))):
            tx = {'id': cv.blake(body.raw), 'body': body.raw, 'wit': wit.raw, 'valid': i not in invalid, 'index': i,
                  'block': header['Hash'], 'slot': header['Slot'], 'height': header['blockNumber']}
            everything[tx['id']] = (tx['body'], tx['valid'])
            fields = cv.fields(wit)
            redeemers = cv.untag(fields[5]) if 5 in fields else None
            if redeemers is None or not redeemers.children:
                continue
            keys = redeemers.children if redeemers.major == 4 else redeemers.children[::2]
            if not all(cv.uint(cv.array(key)[0]) in TAGS for key in keys):
                continue
            data = fields[5].raw + (fields[4].raw if 4 in fields else b'')
            integrity = cv.byte_string(cv.fields(body)[11])
            match = [s for s in SETS if cv.blake(data + views[s]) == integrity]
            cv.require(len(match) == 1, 'No single language set reproduces the integrity hash')
            sets[match[0]] += 1
            candidates.append(dict(tx, languages=match[0]))
    return candidates, everything, sets


def select(candidates):
    """10 evenly spaced candidates per language, in range order; a language with none stops the run."""
    chosen = set()
    for language in (1, 2, 3):
        pool = [t['id'] for t in candidates if language in t['languages']]
        if not pool:
            raise Fail('selection')
        chosen.update(pool if len(pool) <= PER_LANGUAGE else [pool[i * len(pool) // PER_LANGUAGE] for i in range(PER_LANGUAGE)])
    return [t for t in candidates if t['id'] in chosen]


def koios(ids, evidence):
    """The slot and block hash of each producer, from Koios's keyless tx_cbor; the replies are kept as evidence only."""
    batches = [ids[i:i + BATCH] for i in range(0, len(ids), BATCH)]
    if len(batches) > QUOTA:
        raise Fail('selection')
    points, opener = {}, urllib.request.build_opener(urllib.request.ProxyHandler({}))
    for number, batch in enumerate(batches, 1):
        if number > 1:
            time.sleep(1)
        body = json.dumps({'_tx_hashes': [i.hex() for i in batch]}).encode()
        request = urllib.request.Request(KOIOS, body, {'Content-Type': 'application/json', 'Accept': 'application/json', 'User-Agent': 'chrysalis-in5-collect'})
        try:
            with opener.open(request, timeout=30) as reply:
                raw, status = reply.read(), reply.status
            (evidence / f'koios-{number}.json').write_bytes(raw)
            cv.require(status == 200, 'Koios did not answer 200')
            for row in json.loads(raw):
                if bytes.fromhex(row['tx_hash']) in batch:
                    points[bytes.fromhex(row['tx_hash'])] = (int(row['absolute_slot']), bytes.fromhex(row['block_hash']))
        except (OSError, ValueError, KeyError, TypeError):
            raise Fail('koios') from None
    return points


class Relay:
    """One node-to-node connection to the relay: handshake, then block-fetch of single points (depth one)."""

    def __init__(self):
        self.sock, self.buffer = socket.create_connection(RELAY, timeout=30), b''
        self.send(0, enc([0, {14: [MAGIC, True, 0, False]}]))
        accepted = cv.array(self.message(0), 3)
        cv.require(cv.uint(accepted[0]) == 1 and cv.uint(accepted[1]) == 14
                   and cv.uint(cv.array(accepted[2], 4)[0]) == MAGIC, 'Handshake refused')

    def send(self, protocol, payload):
        self.sock.sendall(struct.pack('>IHH', int(time.monotonic() * 1e6) & 0xffffffff, protocol, len(payload)) + payload)

    def message(self, protocol):
        while True:
            try:
                item = cv.read(self.buffer)
            except ValueError as error:
                if not str(error).startswith(('Truncated', 'Unclosed')):
                    raise
                _, number, length = struct.unpack('>IHH', receive_exact(self.sock, 8))
                cv.require(number == protocol | 0x8000, 'Unexpected mux frame')
                self.buffer += receive_exact(self.sock, length)
            else:
                self.buffer = self.buffer[item.end:]
                return item

    def block(self, slot, block_hash):
        self.send(3, enc([0, [slot, block_hash], [slot, block_hash]]))
        cv.require(cv.uint(cv.array(self.message(3), 1)[0]) == 2, 'Block-fetch did not start a batch')
        reply = cv.array(self.message(3), 2)
        cv.require(cv.uint(reply[0]) == 4, 'Block-fetch sent no block')
        cv.require(cv.uint(cv.array(self.message(3), 1)[0]) == 5, 'Block-fetch batch did not end')
        return reply[1]


def fetch(points):
    """Each point's block, on a fresh connection for every PER_CONNECTION blocks; the script never retries."""
    blocks = {}
    for start in range(0, len(points), PER_CONNECTION):
        try:
            relay = Relay()
            with relay.sock:
                for point in points[start:start + PER_CONNECTION]:
                    blocks[point] = relay.block(*point)
                relay.send(3, enc([1]))
        except (OSError, ValueError, KeyError, TypeError, struct.error):
            raise Fail('relay') from None
    return blocks


def producer_block(block, point, wanted):
    """Check a fetched block against its point and return {id: (body, valid)} for the wanted ids; None for a Byron block."""
    era, content = cv.array(block, 2)
    tag = cv.uint(era)
    cv.require(tag <= 7, 'Unknown era')
    if tag < 2:
        return None
    parts = cv.array(content, 4 if tag < 5 else 5)
    if tag > 5:
        header = cv.header(parts[0])
        claimed, body_hash = (header['Slot'], bytes.fromhex(header['Hash'])), header['bodyHash']
    else:
        values = cv.array(cv.array(parts[0], 2)[0], 15)
        claimed, body_hash = (cv.uint(values[1]), cv.blake(parts[0].raw)), cv.byte_string(values[8])
    cv.require(claimed == point, 'Block header differs from its point')
    cv.require(cv.blake(b''.join(cv.blake(part.raw) for part in parts[1:])) == body_hash, 'Block body hash differs from header')
    invalid = {cv.uint(i) for i in cv.array(parts[4])} if tag > 4 else set()
    found = {cv.blake(body.raw): (body.raw, i not in invalid) for i, body in enumerate(cv.array(parts[1]))}
    cv.require(wanted <= found.keys(), 'Producer transaction is not in its block')
    return {i: found[i] for i in wanted}


def dump(value, indent=0):
    """JSON with one line per list item, and one line per dictionary of plain values below the top level."""
    pad, end = '  ' * (indent + 1), '  ' * indent
    if isinstance(value, dict) and (indent == 0 or any(isinstance(item, (dict, list)) for item in value.values())):
        return '{\n' + ',\n'.join(f'{pad}{json.dumps(key)}: {dump(item, indent + 1)}' for key, item in value.items()) + f'\n{end}}}'
    if isinstance(value, list) and value:
        return '[\n' + ',\n'.join(pad + dump(item, indent + 1) for item in value) + f'\n{end}]'
    return json.dumps(value)


def collect(corpus, out):
    out.mkdir(parents=True)
    (out / 'evidence').mkdir()
    headers, blocks, result = held_corpus(corpus)
    g1 = (ROOT / G1).read_bytes()
    candidates, everything, sets = walk(headers, blocks, {n: json.loads(g1)['costModels'][f'PlutusV{n}'] for n in (1, 2, 3)})
    chosen = select(candidates)
    for tx in chosen:
        tx['refs'] = outrefs(cv.decode(tx['body']))
    outside = list(dict.fromkeys(i for tx in chosen for i, _ in tx['refs'] if i not in everything))
    lookup = dt.datetime.now(dt.timezone.utc).strftime('%Y-%m-%dT%H:%M:%SZ')
    points = koios(outside, out / 'evidence') if outside else {}
    skipped = {tx['id']: 'A producer transaction is not known to Koios' for tx in chosen
               if any(i in outside and i not in points for i, _ in tx['refs'])}
    wanted = {}
    for tx in chosen:
        for i, _ in tx['refs']:
            if i in points and tx['id'] not in skipped:
                wanted.setdefault(points[i], set()).add(i)
    fetched, remote, byron = fetch(list(wanted)), {}, set()
    for point, ids in wanted.items():
        found = producer_block(cv.embedded(fetched[point]), point, ids)
        byron |= ids if found is None else set()
        remote.update(found or {})
    for tx in chosen:
        if tx['id'] not in skipped and any(i in byron for i, _ in tx['refs']):
            skipped[tx['id']] = 'A producer block is a Byron block'
    cases = [tx for tx in chosen if tx['id'] not in skipped]
    if not all(any(language in tx['languages'] for tx in cases) for language in (1, 2, 3)):
        raise Fail('selection')

    def utxo(ref):
        body, valid = everything[ref[0]] if ref[0] in everything else remote[ref[0]]
        return (b'\x82' + enc([ref[0], ref[1]]) + output(body, valid, ref[1])).hex()
    records = [{'id': tx['id'].hex(), 'tx': (b'\x84' + tx['body'] + tx['wit'] + (b'\xf5' if tx['valid'] else b'\xf4') + b'\xf6').hex(),
                'utxos': [utxo(ref) for ref in tx['refs']]} for tx in cases]
    (out / 'corpus.json').write_bytes(('{"transactions": [\n' + ',\n'.join('  ' + json.dumps(r) for r in records) + '\n]}\n').encode())
    files = [{'path': name, 'bytes': len(data), 'sha256': cv.digest(data)}
             for name, data in (('corpus.json', (out / 'corpus.json').read_bytes()), ('collect.py', Path(__file__).read_bytes()))]
    summary, source = result['summary'], result['source']
    refs = [i for tx in cases for i, _ in tx['refs']]
    label = lambda s: '+'.join(f'V{language}' for language in sorted(s))
    manifest = {
        'source': {'corpus': CORPUS, 'corpusId': CORPUS_ID, 'indexSha256': INDEX, 'network': 'mainnet', 'networkMagic': MAGIC,
                   'relayA': source['relayA'], 'relayB': source['relayB'], 'harnessSha256': result['captureTools']['harnessSha256'],
                   'tips': summary['tips'], 'relayBTips': summary['relayBTips'], 'depth': summary['depth'],
                   'first': {'slot': headers[0]['Slot'], 'hash': headers[0]['Hash']},
                   'last': {'slot': headers[-1]['Slot'], 'hash': headers[-1]['Hash']}, 'protocolMajor': PROTOCOL_MAJOR,
                   'verifierSha256': cv.digest(Path(cv.__file__).read_bytes())},
        'producers': {'fromRange': len({i for i in refs if i in everything}), 'fromRelay': len({i for i in refs if i in remote}),
                      'relay': f'{RELAY[0]}:{RELAY[1]}', 'handshakeVersion': 14,
                      'blocks': [{'slot': slot, 'hash': h.hex()} for (slot, h), ids in wanted.items() if not ids <= byron],
                      'koios': {'api': KOIOS_API, 'lookupUtc': lookup}},
        'costModels': {'file': G1, 'sha256': cv.digest(g1), 'languageSets': {label(s): n for s, n in sorted(sets.items(), key=lambda p: sorted(p[0]))},
                       'integrityHash': 'Every transaction of the range with redeemers reproduces its integrity hash from exactly one language set.'},
        'selection': {'perLanguage': PER_LANGUAGE, 'tags': list(TAGS), 'cases': len(cases),
                      'candidates': {f'V{n}': sum(n in tx['languages'] for tx in candidates) for n in (1, 2, 3)},
                      'skipped': [{'id': i.hex(), 'reason': reason} for i, reason in skipped.items()]},
        'licence': LICENCE, 'files': files,
        'transactions': [{'id': tx['id'].hex(), 'block': tx['block'], 'slot': tx['slot'], 'height': tx['height'], 'index': tx['index']}
                         for tx in cases]}
    (out / 'manifest.json').write_bytes((dump(manifest) + '\n').encode())
    return {'cases': len(cases), 'skipped': len(skipped), 'koiosRequests': -(-len(outside) // BATCH), 'producersFromRange': manifest['producers']['fromRange'],
            'producersFromRelay': manifest['producers']['fromRelay'], 'blocks': len(wanted), 'byronBlocks': sum(ids <= byron for ids in wanted.values())}


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--corpus', type=Path, required=True)
    parser.add_argument('--out', type=Path, required=True)
    args = parser.parse_args(argv)
    if args.out.exists():
        parser.exit(2, 'Output folder exists; use a new one.\n')
    try:
        print(json.dumps(collect(args.corpus.resolve(), args.out)))
    except Fail as failure:
        stage = failure.args[0]
    except (ValueError, KeyError, TypeError, OSError, RecursionError, struct.error):
        # Paths, replies and CBOR error text can hold third-party or local data: print the stage only.
        stage = 'hash'
    else:
        return
    parser.exit(1, f'Chain corpus collection failed ({stage}); nothing written to TestData.\n')


if __name__ == '__main__':
    main()
