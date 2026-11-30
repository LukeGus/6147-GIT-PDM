#!/usr/bin/env bash
# Checks the PDM server from your PC. Prints OK or FAIL for each check. Run: bash scripts/test-server.sh
# Grows with later prompts. Uses the test repos (LOCK_TEST_REPO, SEED_TEST_REPO) and only reads the vault.
set -uo pipefail
source "$(dirname "$0")/lib.sh"
source "$PDM_ROOT/scripts/gitea-api.sh"
pdm_with_test_accounts "$@"
pdm_load_config
pdm_require CT_IP CT_ADMIN_USER GITEA_URL GITEA_VERSION CADDY_VERSION GITEA_INTERNAL_PORT POSTGRES_PORT \
    PUBLIC_IP DATA_MOUNT GITEA_ORG GITEA_TEAM_ALL GITEA_TEAM_ADMINS VAULT_REPO VAULT_BRANCH GITEA_DATA_DIR \
    GITEA_DB_NAME GITEA_DB_USER PORTAL_DB_NAME PORTAL_DB_USER GITEA_TEST_USER_A LOCK_TEST_REPO LFS_TEST_SIZE_MB \
    PORTAL_URL PORTAL_INTERNAL_PORT PORTAL_TEST_REPO GITEA_CONFIG_DIR GITEA_ADMIN_USER GITEA_BOT_USER ADDIN_VERSION \
    ADMIN_INTERFACE CADDY_ADMIN_PORT ADDIN_UPDATE_URL TEAM_NUMBER SEASON SW_YEAR

fails=0
ok() { printf 'OK    %s\n' "$*"; }
fail() { printf 'FAIL  %s\n' "$*"; fails=$((fails + 1)); }
check() { local label="$1"; shift; if "$@"; then ok "$label"; else fail "$label"; fi; }
ct() { PDM_CT_USER="$CT_ADMIN_USER" pdm_ssh_ct "$@"; }
work="$(mktemp -d)"
trap 'gitea_auth_clear; rm -rf "$work"' EXIT

echo "== Services on the server"
for s in postgresql gitea caddy pdm-portal; do
    check "$s is running" ct "systemctl is-active --quiet $s"
done
check "health check timer is on" ct "systemctl is-active --quiet pdm-health.timer"
check "health check passes" ct "sudo pdm-health show >/dev/null"
((fails == 0)) || exit "$fails"
listen="$(ct "sudo ss -ltnH")"
only_local() {
    awk -v port="$1" '$4 ~ (":" port "$") {
        found = 1
        if ($4 !~ /^(127\.0\.0\.1|\[::1\]):/) external = 1
    } END { exit !(found && !external) }' <<< "$listen"
}
check "Gitea listens on localhost only (port $GITEA_INTERNAL_PORT)" only_local "$GITEA_INTERNAL_PORT"
check "PostgreSQL listens on localhost only (port $POSTGRES_PORT)" only_local "$POSTGRES_PORT"
check "Portal API listens on localhost only (port $PORTAL_INTERNAL_PORT)" only_local "$PORTAL_INTERNAL_PORT"
check "Caddy admin listens on localhost only (port $CADDY_ADMIN_PORT)" only_local "$CADDY_ADMIN_PORT"
v="$(ct "/usr/local/bin/gitea --version" | awk '{print $3}')"
if [[ "$v" == "$GITEA_VERSION" ]]; then ok "gitea binary is $v"; else fail "gitea binary is '$v', config says $GITEA_VERSION"; fi
v="$(ct "dpkg-query -W -f='\${Version}' caddy")"
if [[ "$v" == "$CADDY_VERSION" ]]; then ok "caddy is $v (held)"; else fail "caddy is '$v', config says $CADDY_VERSION"; fi
dbs="$(ct "sudo -u postgres psql -p $POSTGRES_PORT -tAc \"SELECT datname || ' ' || pg_get_userbyid(datdba) FROM pg_database\"" 2>/dev/null)"
check "database $GITEA_DB_NAME owned by $GITEA_DB_USER" grep -qx "$GITEA_DB_NAME $GITEA_DB_USER" <<< "$dbs"
check "database $PORTAL_DB_NAME owned by $PORTAL_DB_USER" grep -qx "$PORTAL_DB_NAME $PORTAL_DB_USER" <<< "$dbs"
hook="$GITEA_DATA_DIR/data/gitea-repositories/${GITEA_ORG,,}/${VAULT_REPO,,}.git/hooks/pre-receive.d/pdm"
check "PDM hook is installed in $GITEA_ORG/$VAULT_REPO" ct "sudo test -x $(pdm_quote "$hook")"
rules="$(ct "sudo nft list chain inet pdm input")"
check "firewall drops inbound by default" grep -q 'policy drop' <<< "$rules"
check "firewall opens only 80 and 443 to the internet" grep -qF 'tcp dport { 80, 443 }' <<< "$rules"
check "firewall lets admin traffic in on $ADMIN_INTERFACE" grep -qF "iifname \"$ADMIN_INTERFACE\" accept" <<< "$rules"
check "data disk is mounted on $DATA_MOUNT" ct "mountpoint -q $(pdm_quote "$DATA_MOUNT") && mountpoint -q $(pdm_quote "$GITEA_DATA_DIR")"
check "OpenSSH is off" ct "! systemctl is-active --quiet ssh"

echo "== From this PC"
code() { curl -s -o /dev/null --connect-timeout 5 --max-time 15 -w '%{http_code}' "$@"; }
check "Gitea answers at $GITEA_URL" test "$(code "${GITEA_URL}api/healthz")" = 200
check "portal web app answers at $PORTAL_URL" test "$(code "$PORTAL_URL")" = 200
check "add-in feed answers at $ADDIN_UPDATE_URL" test "$(code "${ADDIN_UPDATE_URL}latest.json")" = 200
check "http goes to https" test "$(code "http://${PORTAL_URL#https://}")" = 308
check "HSTS header is sent" bash -c "curl -sI $(pdm_quote "$PORTAL_URL") | grep -qi '^strict-transport-security'"
for port in 22 3000 "$GITEA_INTERNAL_PORT" "$PORTAL_INTERNAL_PORT" "$POSTGRES_PORT" "$CADDY_ADMIN_PORT" 8443; do
    check "port $port is closed on the public IP" test "$(code "telnet://$PUBLIC_IP:$port" </dev/null)" = 000
done
check "pages need a login (explore redirects)" test "$(code "${GITEA_URL}explore/repos")" = 303
check "API needs a login" test "$(code "${GITEA_URL}api/v1/repos/search")" = 403
check "sign up is turned off" bash -c "curl -s $(pdm_quote "${GITEA_URL}user/sign_up") | grep -q 'Registration is disabled'"

gitea_auth_token "$(pdm_secret GITEA_ADMIN_TOKEN)"
gitea_api GET /version
v="$(jq -r .version <<< "$API_BODY" 2>/dev/null)"
if [[ "$API_CODE" == 200 && "$v" == "$GITEA_VERSION" ]]; then ok "Gitea API answers with the admin token, version $v"; else fail "Gitea API: $API_CODE '$v'"; fi
gitea_api GET "/orgs/$GITEA_ORG"
check "org $GITEA_ORG is private" test "$(jq -r .visibility <<< "$API_BODY" 2>/dev/null)" = private
gitea_api GET "/orgs/$GITEA_ORG/teams?limit=50"
for t in "$GITEA_TEAM_ALL" "$GITEA_TEAM_ADMINS"; do
    check "team $t exists" bash -c "jq -e --arg n $(pdm_quote "$t") 'any(.[]; .name == \$n)' >/dev/null" <<< "$API_BODY"
done
gitea_api GET "/repos/$GITEA_ORG/$VAULT_REPO"
check "repo $GITEA_ORG/$VAULT_REPO is private" test "$(jq -r .private <<< "$API_BODY" 2>/dev/null)" = true
gitea_api GET "/repos/$GITEA_ORG/$VAULT_REPO/branch_protections/$VAULT_BRANCH"
check "$VAULT_BRANCH is protected, push on, force push off" test "$API_CODE $(jq -r '"\(.enable_push) \(.enable_force_push)"' <<< "$API_BODY" 2>/dev/null)" = "200 true false"

echo "== Portal API"
P="${PORTAL_URL}api"
check "portal health answers through Caddy" test "$(code "$P/health")" = 200
check "OpenAPI needs a sign in" test "$(code "$P/openapi.json")" = 401
check "API needs a sign in (/api/me is 401)" test "$(code "$P/me")" = 401
hook_url="http://127.0.0.1:$PORTAL_INTERNAL_PORT/api/hooks"
hook_config="$(pdm_quote "$GITEA_CONFIG_DIR/pdm-hook.env")"
check "hook settings point at the local portal" ct "sudo grep -qxF $(pdm_quote "PORTAL_HOOK_URL=$hook_url/check") $hook_config"
check "hook secret is set" ct "sudo grep -q '^HOOK_SECRET=.' $hook_config"
check "unsigned callbacks are refused on loopback" test "$(ct "curl -s -o /dev/null -w '%{http_code}' -d '{}' $(pdm_quote "$hook_url/gitea")")" = 401
check "release check requires the hook secret on loopback" test "$(ct "curl -s -o /dev/null -w '%{http_code}' $(pdm_quote "$hook_url/check?repo=$VAULT_REPO&pusher=$GITEA_ADMIN_USER")")" = 401
check "Caddy keeps callbacks off the portal port" test "$(code -d '{}' "$P/hooks/gitea")" = 404
check "Caddy keeps the release check off the portal port" test "$(code "$P/hooks/check")" = 404
gitea_api GET "/repos/$GITEA_ORG/$VAULT_REPO/hooks"
check "vault has the push webhook to the portal" bash -c "jq -e 'any(.[]; .config.url | endswith(\"/api/hooks/gitea\"))' >/dev/null" <<< "$API_BODY"
ahdr="$work/admin.hdr"
printf 'Authorization: Bearer %s\n' "$(pdm_secret GITEA_ADMIN_TOKEN)" > "$ahdr"
papi() { local m="$1" u="$2"; shift 2; curl -s -X "$m" -H "@$ahdr" "$@" "$P$u"; }
check "signed-in users can read the OpenAPI spec" bash -c "jq -e '.paths[\"/api/numbers\"]' >/dev/null" <<< "$(papi GET /openapi.json)"
check "vault is indexed with no error" bash -c "jq -e 'any(.[]; .repo == \"$VAULT_REPO\" and .lastError == null and .lastSeq > 0)' >/dev/null" <<< "$(papi GET /index/status)"

# Web sign in, like a browser: Gitea login, portal login, Gitea OAuth (PKCE), cookie, /api/me.
jar="$work/cookies"
G="${GITEA_URL%/}"
pdm_secret GITEA_ADMIN_PASSWORD | curl -s -o /dev/null -c "$jar" -b "$jar" -H "Origin: $G" \
    --data-urlencode "user_name=$GITEA_ADMIN_USER" --data-urlencode "password@-" "$G/user/login"
# Follows Gitea's authorize step and clicks "Allow" if Gitea asks (only the first time). Prints the redirect.
authorize() {
    local url="$1" out loc n v
    local form=()
    out="$(curl -s -c "$jar" -b "$jar" -o "$work/auth.html" -w '%{http_code} %{redirect_url}' "$url")"
    loc="${out#* }"
    if [[ "${out%% *}" == 200 ]]; then
        while IFS=$'\t' read -r n v; do form+=(--data-urlencode "$n=$v"); done < <(
            grep -oE '<input type="hidden" name="[^"]+" value="[^"]*"' "$work/auth.html" |
                sed -E 's/.*name="([^"]+)" value="([^"]*)"/\1\t\2/')
        loc="$(curl -s -o /dev/null -c "$jar" -b "$jar" -H "Origin: $G" -w '%{redirect_url}' "${form[@]}" \
            --data-urlencode "granted=true" "$G/login/oauth/grant")"
    fi
    printf '%s' "$loc"
}
start="$(curl -s -o /dev/null -c "$jar" -b "$jar" -w '%{redirect_url}' "$P/auth/login?returnUrl=/api/me")"
cb="$(authorize "$start")"
[[ -n "$cb" ]] && curl -s -o /dev/null -c "$jar" -b "$jar" "$cb"
me="$(curl -s -b "$jar" "$P/me")"
check "web sign in through Gitea works (cookie, admin)" test "$(jq -r '"\(.login) \(.admin)"' <<< "$me" 2>/dev/null)" = "$GITEA_ADMIN_USER true"
check "cookie changes need the X-Pdm-Csrf header" test "$(curl -s -o /dev/null -w '%{http_code}' -b "$jar" -X POST "$P/locks/refresh")" = 403

# Add-in sign in: public client, loopback redirect on any port, PKCE, no secret.
cfg="$(curl -s "$P/auth/config")"
verifier="$(openssl rand -base64 48 | tr -d '\n=+/' | cut -c1-64)"
challenge="$(printf '%s' "$verifier" | openssl dgst -sha256 -binary | base64 | tr '+/' '-_' | tr -d '=\n')"
port=$((49152 + RANDOM % 16384))
redirect="$(jq -r .addinRedirect <<< "$cfg" | sed -E "s#^([^:]+://[^/:]+)(:[0-9]+)?/#\1:$port/#")"
client="$(jq -r .addinClientId <<< "$cfg")"
url="$(jq -r .authorizeUrl <<< "$cfg")?client_id=$client&redirect_uri=$(jq -rn --arg r "$redirect" '$r|@uri')"
url+="&response_type=code&state=s1&code_challenge=$challenge&code_challenge_method=S256&scope=$(jq -r '.scopes|@uri' <<< "$cfg")"
loc="$(authorize "$url")"
acode="$(sed -nE 's/.*[?&]code=([^&]+).*/\1/p' <<< "$loc")"
tok="$(curl -s -H "Accept: application/json" --data-urlencode "grant_type=authorization_code" --data-urlencode "code=$acode" \
    --data-urlencode "client_id=$client" --data-urlencode "code_verifier=$verifier" \
    --data-urlencode "redirect_uri=$redirect" "$(jq -r .tokenUrl <<< "$cfg")" | jq -r '.access_token // empty')"
check "add-in sign in (loopback, PKCE) gets a token" test -n "$tok"
check "add-in token works on the portal API" test "$(curl -s -K - "$P/me" <<< "header = \"Authorization: Bearer $tok\"" | jq -r .login 2>/dev/null)" = "$GITEA_ADMIN_USER"

echo "== Portal web app"
web_hdr="$(curl -s -D - -o "$work/index.html" "$PORTAL_URL")"
check "web app answers on $PORTAL_URL" grep -q '<div id="root">' "$work/index.html"
check "index.html is not cached" grep -qi '^Cache-Control: no-cache' <<< "$web_hdr"
check "a deep link gets the app" test "$(curl -s "${PORTAL_URL}browse/$SEASON" | grep -c '<div id="root">')" = 1
asset="$(grep -oE '/assets/index-[^"]+\.js' "$work/index.html" | head -1)"
check "built files are kept for a year" grep -qi 'max-age=31536000' <<< "$(curl -s -D - -o /dev/null "${PORTAL_URL%/}$asset")"
check "/api still goes to the API" test "$(curl -s "${PORTAL_URL}api/health" | jq -r .status 2>/dev/null)" = ok

echo "== Live check-in indexed by the portal ($GITEA_ORG/$PORTAL_TEST_REPO)"
TR="$PORTAL_TEST_REPO"
gitea_api DELETE "/repos/$GITEA_ORG/$TR"
gitea_api_ok POST "/orgs/$GITEA_ORG/repos" "$(jq -n --arg r "$TR" --arg b "$VAULT_BRANCH" \
    '{name: $r, description: "Portal live check, made by scripts/test-server.sh", private: true, auto_init: false, default_branch: $b}')"
gitea_api_ok PUT "/repos/$GITEA_ORG/$TR/collaborators/$GITEA_TEST_USER_A" '{"permission": "write"}'
gitea_api_ok PUT "/repos/$GITEA_ORG/$TR/collaborators/$GITEA_BOT_USER" '{"permission": "read"}'
gitea_api_ok POST "/repos/$GITEA_ORG/$TR/hooks" "$(SECRET="$(pdm_secret WEBHOOK_SECRET)" jq -n \
    --arg u "http://127.0.0.1:$PORTAL_INTERNAL_PORT/api/hooks/gitea" --arg b "$VAULT_BRANCH" \
    '{type: "gitea", active: true, events: ["push"], branch_filter: $b, config: {url: $u, content_type: "json", secret: env.SECRET}}')"
bash "$PDM_ROOT/server/hooks/install-hook.sh" "$TR" >/dev/null
bash "$PDM_ROOT/vault-seed/render.sh" "$work/live" >/dev/null || exit 1
subsystem="$(jq -r '.subsystems[1].code' "$work/live/.pdm/settings.json")"
folder="$(jq -r '.subsystems[1].folder' "$work/live/.pdm/settings.json")"
num="$TEAM_NUMBER-${SEASON: -2}-$subsystem-$(printf '%04d' $(( $(date +%s) % 8900 + 1001 )))"
part="$folder/$num Live Check.SLDPRT"
apw="$(pdm_secret GITEA_TEST_A_PASSWORD)"
(
    cd "$work/live" || exit 1
    git init -q -b "$VAULT_BRANCH"
    git lfs install --local >/dev/null
    admin_token="$(pdm_secret GITEA_ADMIN_TOKEN)"
    git add .pdm/materials.json &&
        gitea_git "$GITEA_ADMIN_USER" "$admin_token" commit -qm "Seed the shared material catalog" &&
        gitea_git "$GITEA_ADMIN_USER" "$admin_token" push -q -o pdm-maintenance "${GITEA_URL}$GITEA_ORG/$TR.git" "HEAD:$VAULT_BRANCH" ||
        exit 1
    head -c 8192 /dev/urandom > "$part"
    mkdir -p ".pdm/meta/$folder"
    jq -n --arg p "$part" --arg n "$num" --arg s "$subsystem" --argjson sw "$SW_YEAR" '{schemaVersion: 1, path: $p, number: $n, kind: "part", swVersion: $sw,
        properties: {Number: $n, Name: "Live Check", Designer: "test", Subsystem: $s, Revision: "A"},
        configurations: [{name: "Default", properties: {Material: "6061-T6", Process: "Mill"}}],
        references: []}' > ".pdm/meta/$part.json"
    git add -A 2>/dev/null && gitea_git "$GITEA_TEST_USER_A" "$apw" commit -qm "Live check-in from test-server.sh" &&
        gitea_git "$GITEA_TEST_USER_A" "$apw" push -q -o "pdm-client=$ADDIN_VERSION" "${GITEA_URL}$GITEA_ORG/$TR.git" "HEAD:$VAULT_BRANCH"
) || fail "push the live check-in"
t0="$(date +%s)"
fid=""
for _ in $(seq 1 60); do
    fid="$(papi GET "/search?repo=$TR&q=$num" | jq -r '.[0].file.id // empty' 2>/dev/null)"
    [[ -n "$fid" ]] && break
    sleep 1
done
if [[ -n "$fid" ]]; then ok "check-in of $num indexed through the webhook in $(( $(date +%s) - t0 )) s"; else fail "check-in of $num was not indexed within 60 s"; fi
if [[ -n "$fid" ]]; then
    f="$(papi GET "/files/$fid")"
    check "indexed author, comment and LFS oid" test "$(jq -r '"\(.latest.author)|\(.latest.comment)|\(.latest.lfsOid|length)"' <<< "$f")" = \
        "$GITEA_TEST_USER_A|Live check-in from test-server.sh|64"
    rel="$(papi POST "/files/$fid/release" -H "Content-Type: application/json" -d '{"comment": "Live check release"}')"
    check "release gives revision A and a Gitea tag" test "$(jq -r '"\(.revision) \(.tag)"' <<< "$rel")" = "A release/$num/A"
    if (
        cd "$work/live" || exit 1
        chmod u+w "$part"; head -c 64 /dev/urandom >> "$part"
        # The add-in stamps the next revision on the card before it releases.
        jq '.properties.Revision = "B"' ".pdm/meta/$part.json" > "$work/meta.json" && mv "$work/meta.json" ".pdm/meta/$part.json"
        git add -A 2>/dev/null && gitea_git "$GITEA_TEST_USER_A" "$apw" commit -qm "Keep working on a released part" &&
            gitea_git "$GITEA_TEST_USER_A" "$apw" push -o "pdm-client=$ADDIN_VERSION" "${GITEA_URL}$GITEA_ORG/$TR.git" "HEAD:$VAULT_BRANCH" > "$work/push.txt" 2>&1
    ); then
        ok "hook lets work continue on a released part"
        relb=""
        for _ in $(seq 1 30); do
            relb="$(papi POST "/files/$fid/release" -H "Content-Type: application/json" -d '{"comment": "Live check second release"}' 2>/dev/null)" &&
                [[ "$(jq -r '.revision // empty' <<< "$relb" 2>/dev/null)" == B ]] && break
            sleep 1
        done
        check "next release gives revision B and a Gitea tag" test "$(jq -r '"\(.revision) \(.tag)"' <<< "$relb")" = "B release/$num/B"
        check "revision B replaces revision A" test "$(papi GET "/files/$fid/releases" | jq -r '.[1].revisedReason')" = "Replaced by rev B"
    else
        fail "the hook refused a change to a released part: $(grep '^remote:' "$work/push.txt" | head -3)"
    fi
fi

if [[ -n "$fid" ]]; then
    echo "== Website check in ($GITEA_ORG/$TR, through the server hook)"
    lock="$(papi POST "/files/$fid/checkout" -H "Content-Type: application/json" -d '{"note": "Live check"}' | jq -r '.lockId // empty')"
    check "website check out makes a lock" test -n "$lock"
    head -c 9000 /dev/urandom > "$work/web.bin"
    want="$(sha256sum "$work/web.bin" | cut -d' ' -f1)"
    # curl on Windows needs a Windows path inside -F.
    webfile="$work/web.bin"
    command -v cygpath >/dev/null 2>&1 && webfile="$(cygpath -w "$webfile")"
    up="$(curl -s -H "@$ahdr" -H "X-Pdm-Csrf: 1" -F "files=@$webfile;filename=$(basename "$part")" "$P/checkin/upload?repo=$TR")"
    check "upload is matched to the check out" test "$(jq -r '.files[0].role' <<< "$up")" = update
    body="$(jq -n --arg u "$(jq -r .uploadId <<< "$up")" --arg n "$(basename "$part")" --argjson id "$fid"         '{uploadId: $u, comment: "Website live check", keepCheckedOut: false, items: [{name: $n, fileId: $id}]}')"
    web="$(papi POST "/checkin?repo=$TR" -H "Content-Type: application/json" -d "$body")"
    check "website check in passes the server hook" test "$(jq -r '.commit | length' <<< "$web" 2>/dev/null)" = 40
    check "the server has the uploaded bytes" test "$(curl -s -H "@$ahdr" "$P/files/$fid/download" | sha256sum | cut -d' ' -f1)" = "$want"
    check "the check out is gone after the check in" test "$(papi POST "/locks/refresh?repo=$TR" | jq --arg p "$part" '[.[] | select(.path == $p)] | length')" = 0
fi

echo "== Lock enforcement (server/hooks/test-locks.sh --hook)"
lock_out="$(bash "$PDM_ROOT/server/hooks/test-locks.sh" --hook 2>&1)"
grep -E '^(OK|FAIL) ' <<< "$lock_out"
n="$(grep -c '^FAIL ' <<< "$lock_out")"
fails=$((fails + n))
grep -qE '^(All lock checks passed|[0-9]+ lock check)' <<< "$lock_out" || { fail "lock test did not finish"; tail -5 <<< "$lock_out"; }

echo "== Vault seed and CAD file rules (vault-seed/test-vault.sh)"
seed_out="$(bash "$PDM_ROOT/vault-seed/test-vault.sh" 2>&1)"
grep -E '^(OK|FAIL) ' <<< "$seed_out"
fails=$((fails + $(grep -c '^FAIL ' <<< "$seed_out")))
grep -qE '^(All checks passed|[0-9]+ check\(s\) failed)' <<< "$seed_out" || { fail "vault test did not finish"; tail -5 <<< "$seed_out"; }

echo "== LFS upload and download of a $LFS_TEST_SIZE_MB MB file"
A="$GITEA_TEST_USER_A"
pw="$(pdm_secret GITEA_TEST_A_PASSWORD)"
remote="${GITEA_URL}$GITEA_ORG/$LOCK_TEST_REPO.git"
now() { date +%s%N; }
secs() { awk -v a="$1" -v b="$2" 'BEGIN {printf "%.1f", (b - a) / 1e9}'; }
rate() { awk -v a="$1" -v b="$2" -v mb="$LFS_TEST_SIZE_MB" 'BEGIN {printf "%.1f", mb / ((b - a) / 1e9)}'; }
(
    cd "$work" || exit 1
    gitea_git "$A" "$pw" clone -q "$remote" up 2>/dev/null && gitea_git "$A" "$pw" -C up lfs install --local >/dev/null || exit 1
    head -c $((LFS_TEST_SIZE_MB * 1024 * 1024)) /dev/urandom > up/big.bin
    sha256sum up/big.bin | cut -d' ' -f1 > sum.txt
    gitea_git "$A" "$pw" -C up add big.bin && gitea_git "$A" "$pw" -C up commit -qm "LFS speed test" || exit 1
    t0="$(now)"
    gitea_git "$A" "$pw" -C up push -q origin "HEAD:$VAULT_BRANCH" 2>/dev/null || exit 2
    t1="$(now)"
    echo "up $(secs "$t0" "$t1") $(rate "$t0" "$t1")" > times.txt
    GIT_LFS_SKIP_SMUDGE=1 gitea_git "$A" "$pw" clone -q "$remote" down 2>/dev/null || exit 3
    t0="$(now)"
    gitea_git "$A" "$pw" -C down lfs pull --include big.bin 2>/dev/null || exit 4
    t1="$(now)"
    echo "down $(secs "$t0" "$t1") $(rate "$t0" "$t1")" >> times.txt
    [[ "$(sha256sum down/big.bin | cut -d' ' -f1)" == "$(cat sum.txt)" ]] || exit 5
)
rc=$?
if ((rc == 0)); then
    read -r _ s r < <(grep '^up' "$work/times.txt")
    ok "LFS upload: $LFS_TEST_SIZE_MB MB in $s s ($r MB/s)"
    read -r _ s r < <(grep '^down' "$work/times.txt")
    ok "LFS download: $LFS_TEST_SIZE_MB MB in $s s ($r MB/s), SHA256 matches"
else
    fail "LFS round trip failed at step $rc (1 clone, 2 upload, 3 clone, 4 download, 5 checksum)"
fi

echo
if ((fails == 0)); then echo "All checks passed"; else echo "$fails check(s) failed"; fi
exit "$fails"
