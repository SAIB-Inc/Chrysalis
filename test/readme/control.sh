#!/usr/bin/env bash
# The frame's own payer, in place of a reader's program: a new key, its address printed, the faucet's ada awaited,
# 5 ada paid to RECIPIENT with cardano-cli and awaited on the chain. It proves the faucet, the URLs and the check.
set -euo pipefail
d=$CONTROL_DIR/control
mkdir -p "$d"
for url in "$KUPO_URL/health" "$OGMIOS_URL/health"; do
  printf 'control: %s answers %s\n' "$url" "$(curl -sS -o /dev/null -w '%{http_code}' --max-time 5 "$url")"
done
"$CLI" latest address key-gen --verification-key-file "$d/payer.vkey" --signing-key-file "$d/payer.skey" >/dev/null
me=$("$CLI" latest address build --payment-verification-key-file "$d/payer.vkey" --testnet-magic "$NETWORK_MAGIC")
printf 'control: my address %s\n' "$me"
until utxo=$("$CLI" latest query utxo --address "$me" --testnet-magic "$NETWORK_MAGIC" --socket-path "$SOCKET" --output-json) &&
  [ "$(jq length <<<"$utxo")" -gt 0 ]; do
  sleep 2
done
txin=$(jq -r 'keys[0]' <<<"$utxo")
printf 'control: the faucet paid %s lovelace in %s\n' "$(jq -r '.[].value.lovelace' <<<"$utxo")" "$txin"
"$CLI" latest transaction build --tx-in "$txin" --tx-out "$RECIPIENT+5000000" --change-address "$me" \
  --testnet-magic "$NETWORK_MAGIC" --socket-path "$SOCKET" --out-file "$d/pay.raw" >/dev/null
"$CLI" latest transaction sign --tx-body-file "$d/pay.raw" --signing-key-file "$d/payer.skey" \
  --testnet-magic "$NETWORK_MAGIC" --out-file "$d/pay.signed" >/dev/null
"$CLI" latest transaction submit --tx-file "$d/pay.signed" --testnet-magic "$NETWORK_MAGIC" --socket-path "$SOCKET" >/dev/null
id=$("$CLI" latest transaction txid --tx-file "$d/pay.signed" --output-text)
until "$CLI" latest query utxo --address "$RECIPIENT" --testnet-magic "$NETWORK_MAGIC" --socket-path "$SOCKET" --output-json | grep -Fq "$id"; do
  sleep 2
done
printf 'control: transaction id %s\n' "$id"
