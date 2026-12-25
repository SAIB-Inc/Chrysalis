#!/usr/bin/env bash
# The README test's run, as test/devnet/devnet.sh's command: it runs the program with KUPO_URL, OGMIOS_URL,
# NETWORK_MAGIC and RECIPIENT set, plays a faucet that pays the first address the program prints, and when the
# program has ended asks the node whether RECIPIENT holds exactly 5 ada. The node's answer decides.
# Usage: run-reader.sh <tools-dir> <ram-dir> <a|b|c|frame> <project file>
set -uo pipefail
[ "$#" -eq 4 ] || { printf '%s\n' 'Usage: run-reader.sh <tools-dir> <ram-dir> <a|b|c|frame> <project file>' >&2; exit 2; }
here=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)
cli=$1/cardano-node/cardano-cli
d=$2
who=$3
proj=$4
sock=$CHRYSALIS_NODE_SOCKET
magic=$CHRYSALIS_NETWORK_MAGIC
kupo=$CHRYSALIS_KUPO_URL
ogmios=$CHRYSALIS_OGMIOS_URL
funded=$CHRYSALIS_WALLET_ADDRESS
funds_in=${CHRYSALIS_IT_COLLATERAL_TXIN%#*}#2
faucet_lovelace=1000000000
want_lovelace=5000000
address_wait=300
after_faucet=600
after_refusal=60
landing_wait=60
log=$d/frame.log
out=$d/program.out

say() { printf '%5ds  %s\n' "$SECONDS" "$*" | tee -a "$log"; }

"$cli" latest address key-gen --verification-key-file "$d/recipient.vkey" --signing-key-file "$d/recipient.skey" >/dev/null
recipient=$("$cli" latest address build --payment-verification-key-file "$d/recipient.vkey" --testnet-magic "$magic")
say "KUPO_URL=$kupo OGMIOS_URL=$ogmios NETWORK_MAGIC=$magic"
say "RECIPIENT=$recipient"

# The program runs in its own session, so that the whole of it can be stopped; it sees none of the devnet's own variables.
if [ "$who" = frame ]; then
  set -- bash "$here/control.sh"
  say "the program: the frame's own payer (cardano-cli), in place of a reader's program"
else
  set -- dotnet run --no-build --project "$proj"
  say "the program: dotnet run --no-build --project $proj"
fi
(
  for v in $(compgen -e); do
    case $v in CHRYSALIS_*) unset "$v" ;; esac
  done
  export KUPO_URL=$kupo OGMIOS_URL=$ogmios NETWORK_MAGIC=$magic RECIPIENT=$recipient
  [ "$who" = frame ] && export CLI=$cli SOCKET=$sock CONTROL_DIR=$d
  cd "$(dirname -- "$proj")" && exec setsid "$@"
) </dev/null >"$out" 2>&1 &
pid=$!

stop_program() {
  kill -TERM -- "-$pid" 2>/dev/null
  local end=$((SECONDS + 10))
  while kill -0 "$pid" 2>/dev/null && [ "$SECONDS" -lt "$end" ]; do sleep 0.5; done
  kill -KILL -- "-$pid" 2>/dev/null
}

paid=""
deadline=$((SECONDS + address_wait))
reason="the faucet found no address in the program's output after ${address_wait} s"
while kill -0 "$pid" 2>/dev/null; do
  if [ -z "$paid" ]; then
    addr=$(grep -oE 'addr(_test)?1[qpzry9x8gf2tvdw0s3jn54khce6mua7l]{50,}' "$out" | grep -vxF "$recipient" | head -1)
    if [ -n "$addr" ]; then
      say "the program printed the address $addr"
      if "$cli" latest transaction build --tx-in "$funds_in" --tx-out "$addr+$faucet_lovelace" --change-address "$funded" \
           --testnet-magic "$magic" --socket-path "$sock" --out-file "$d/faucet.raw" >"$d/faucet.err" 2>&1 &&
         "$cli" latest transaction sign --tx-body-file "$d/faucet.raw" --signing-key-file "$d/wallet.skey" \
           --testnet-magic "$magic" --out-file "$d/faucet.signed" >>"$d/faucet.err" 2>&1 &&
         "$cli" latest transaction submit --tx-file "$d/faucet.signed" --testnet-magic "$magic" --socket-path "$sock" >>"$d/faucet.err" 2>&1; then
        paid=yes
        say "the faucet sent $faucet_lovelace lovelace to it in transaction $("$cli" latest transaction txid --tx-file "$d/faucet.signed" --output-text)"
        deadline=$((SECONDS + after_faucet))
        reason="the program had not ended ${after_faucet} s after the faucet paid"
      else
        paid=no
        say "the faucet could not pay that address; cardano-cli said:"
        sed 's/^/        /' "$d/faucet.err" | tee -a "$log"
        deadline=$((SECONDS + after_refusal))
        reason="the faucet could not pay"
      fi
    fi
  fi
  if [ "$SECONDS" -ge "$deadline" ]; then
    say "$reason: the program is stopped"
    stop_program
    break
  fi
  sleep 1
done
wait "$pid"
rc=$?
say "the program ended with exit code $rc"

# The node's answer: what RECIPIENT holds, once the payment has had time to land.
held=0
others=0
end=$((SECONDS + landing_wait))
while :; do
  if utxo=$("$cli" latest query utxo --address "$recipient" --testnet-magic "$magic" --socket-path "$sock" --output-json 2>/dev/null); then
    held=$(jq '[.[] | .value.lovelace // 0] | add // 0' <<<"$utxo")
    others=$(jq '[.[] | .value | keys[] | select(. != "lovelace")] | length' <<<"$utxo")
  fi
  { [ "$held" -eq "$want_lovelace" ] && [ "$others" -eq 0 ]; } || [ "$paid" != yes ] || [ "$SECONDS" -ge "$end" ] && break
  sleep 2
done

printf '\n%s\n' "---- the program's whole output (stdout and stderr) ----"
cat "$out"
printf '%s\n\n' "---- end of the program's output ----"
if [ "$held" -eq "$want_lovelace" ] && [ "$others" -eq 0 ]; then
  say "RESULT PASS: the node says RECIPIENT holds exactly $want_lovelace lovelace (5 ada)"
  exit 0
fi
say "RESULT FAIL: the node says RECIPIENT holds $held lovelace and $others other assets; the test wants exactly $want_lovelace lovelace"
exit 1
