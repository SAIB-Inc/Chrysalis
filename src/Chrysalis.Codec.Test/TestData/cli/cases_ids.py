"""The typed id vectors' cardano-cli cases: cardano-cli's own text for a key hash, a policy id (a script hash), a datum hash and a transaction id,
with the bytes each is the hash of. The key is a throwaway one made in tmp/; only the verification key's 32 bytes are stored."""
import json
from hashlib import blake2b

from capture import cbor, require

SINCE = "ids"
CASE_IDS = ["ID1", "ID2", "ID3", "ID4"]
OUTREF = "11" * 32 + "#0"


def source(ctx, path, data):
    return ctx.input(ctx.write(path, data), "id-source", since=SINCE)


def row(kind, text, path, locator, command):
    return dict(kind="id", type=kind, text=text, source=path, locator=locator, command=command)


def capture(ctx, selected):
    ctx.run("address", "key-gen", "--verification-key-file", "tmp/k.vkey", "--signing-key-file", "tmp/k.skey")
    vkey = bytes.fromhex(json.loads(ctx.read("tmp/k.vkey"))["cborHex"])
    require(vkey[:2] == b"\x58\x20" and len(vkey) == 34, "unexpected verification key")
    key_hash = ctx.run("address", "key-hash", "--payment-verification-key-file", "tmp/k.vkey")
    require(blake2b(vkey[2:], digest_size=28).hexdigest() == key_hash, "key hash is not the blake2b-224 of the key")
    key_path = source(ctx, "ids/payment-vkey.raw", vkey[2:])
    ctx.case("ID1", "Key hash of a verification key", [row("KeyHash", key_hash, key_path, "blake2b224:Raw:", "address key-hash")], since=SINCE)

    ctx.write("tmp/policy.json", {"type": "sig", "keyHash": key_hash})
    policy = ctx.run("transaction", "policyid", "--script-file", "tmp/policy.json")
    script = bytes([0x82, 0x00, 0x58, 0x1C]) + bytes.fromhex(key_hash)
    require(blake2b(b"\x00" + script, digest_size=28).hexdigest() == policy, "policy id is not the blake2b-224 of 00 and the script")
    script_path = source(ctx, "ids/native-script.cbor", script)
    ctx.case("ID2", "Policy id of a native script", [row("ScriptHash", policy, script_path, "blake2b224+00:Raw:", "transaction policyid"),
                                                     row("PolicyId", policy, script_path, "blake2b224+00:Raw:", "transaction policyid")], since=SINCE)

    ctx.write("tmp/datum.json", {"int": 42})
    datum_hash = ctx.run("transaction", "hash-script-data", "--script-data-file", "tmp/datum.json")
    datum = bytes.fromhex("182a")
    require(blake2b(datum, digest_size=32).hexdigest() == datum_hash, "datum hash is not the blake2b-256 of the datum")
    datum_path = source(ctx, "ids/datum.cbor", datum)
    ctx.case("ID3", "Datum hash of an integer datum", [row("DatumHash", datum_hash, datum_path, "blake2b256:Raw:", "transaction hash-script-data")], since=SINCE)

    address = ctx.run("address", "build", "--payment-verification-key-file", "tmp/k.vkey", "--testnet-magic", 1)
    ctx.run("transaction", "build-raw", "--tx-in", OUTREF, "--tx-out", f"{address}+2000000", "--fee", 200000, "--out-file", "tmp/tx.body")
    tx = bytes.fromhex(json.loads(ctx.read("tmp/tx.body"))["cborHex"])
    tx_id = json.loads(ctx.run("transaction", "txid", "--tx-body-file", "tmp/tx.body"))["txhash"]
    digest = blake2b(cbor(tx).children[0].raw, digest_size=32).hexdigest()
    require(digest == tx_id, "transaction id is not the blake2b-256 of the body")
    tx_path = source(ctx, "ids/transaction.cbor", tx)
    ctx.case("ID4", "Transaction id of a one-input transaction", [row("TxId", tx_id, tx_path, "blake2b256:PostMaryTransaction:Body.Raw", "transaction txid")], since=SINCE)
