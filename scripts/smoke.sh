#!/usr/bin/env bash
# 실행 중인 API에 요청을 보내 상태 코드와 핵심 응답을 확인하는 스모크 테스트.
# 데이터가 적재된 DB가 필요합니다 (생성기를 --detect 로 먼저 실행).
#
# 사용: ADMIN_KEY=... ./scripts/smoke.sh [http://localhost:5080/api/v1]
set -uo pipefail

BASE="${1:-http://localhost:5080/api/v1}"
: "${ADMIN_KEY:?ADMIN_KEY 환경 변수를 지정하세요 (API의 Admin__ApiKey 와 같은 값)}"

pass=0; fail=0
BODY="$(mktemp)"; trap 'rm -f "$BODY"' EXIT

# req METHOD PATH EXPECTED_STATUS [curl 추가 인자...]
req() {
  local method=$1 path=$2 expected=$3; shift 3
  local code
  code=$(curl -s -o "$BODY" -w '%{http_code}' -X "$method" "$BASE$path" "$@")
  if [[ "$code" == "$expected" ]]; then
    pass=$((pass + 1)); echo "  ok   $method $path → $code"
  else
    fail=$((fail + 1)); echo "  FAIL $method $path → $code (기대 $expected)"; head -c 300 "$BODY"; echo
  fi
}

# check "설명" 'python 표현식 (d = 응답 JSON)'
check() {
  if python3 -c "import json,sys; d=json.load(open(sys.argv[1])); sys.exit(0 if ($2) else 1)" "$BODY" 2>/dev/null; then
    pass=$((pass + 1)); echo "  ok   $1"
  else
    fail=$((fail + 1)); echo "  FAIL $1"; head -c 300 "$BODY"; echo
  fi
}

ADMIN=(-H "X-Admin-Key: $ADMIN_KEY")
JSON=(-H "Content-Type: application/json")

echo "▶ 공개 API"
req GET "/players?nickname=player_0" 200
check "닉네임 검색 결과가 있다" 'len(d) > 0'
req GET "/players?nickname=p" 400
req GET "/players?nickname=a%25" 200
check "LIKE 특수문자는 그대로 검색된다" 'd == []'

req GET "/seasons/1/ranking?page=1&size=5" 200
check "랭킹에 플레이어가 있다" 'd["totalCount"] > 0 and len(d["items"]) == 5'
check "랭킹이 포인트 내림차순이다" 'all(a["rankPoint"] >= b["rankPoint"] for a, b in zip(d["items"], d["items"][1:]))'
TOP=$(python3 -c "import json; print(json.load(open('$BODY'))['items'][0]['playerId'])")

req GET "/players/$TOP/summary?season=1&recent=5" 200
check "1위 요약의 순위가 1이다" 'd["summary"]["rankNo"] == 1 and len(d["recentMatches"]) == 5'
req GET "/players/99999999/summary?season=1" 404
req GET "/players/$TOP/matches?size=3" 200
check "커서 페이징이 다음 커서를 준다" 'len(d["items"]) == 3 and d["nextCursor"] == d["items"][-1]["matchId"]'
req GET "/players/$TOP/weapons?season=1" 200
check "무기별 통계가 있다" 'len(d) > 0'
req GET "/matches/1" 200
check "매치 참가자는 10명이다" 'len(d["participants"]) == 10'
req GET "/matches/99999999" 404

echo "▶ 관리자 API"
req GET "/admin/rules" 401
req GET "/admin/rules" 401 -H "X-Admin-Key: wrong-key"
req GET "/admin/rules" 200 "${ADMIN[@]}"
check "탐지 규칙 5개" 'len(d) == 5'
req PUT "/admin/rules/99" 404 "${ADMIN[@]}" "${JSON[@]}" -d '{"threshold":3,"minSample":10,"isEnabled":true}'
req PUT "/admin/rules/1" 400 "${ADMIN[@]}" "${JSON[@]}" -d '{"threshold":0,"minSample":10,"isEnabled":true}'

req GET "/admin/suspicions?status=Open" 200 "${ADMIN[@]}"
check "열린 탐지 건이 있다" 'len(d) >= 2'
read -r ID1 RV1 ID2 < <(python3 -c "import json; d=json.load(open('$BODY')); print(d[0]['suspicionId'], d[0]['rowVersion'], d[1]['suspicionId'])")

req PATCH "/admin/suspicions/$ID1" 204 "${ADMIN[@]}" "${JSON[@]}" -d "{\"status\":\"Dismissed\",\"note\":\"smoke\",\"rowVersion\":\"$RV1\"}"
req PATCH "/admin/suspicions/$ID1" 409 "${ADMIN[@]}" "${JSON[@]}" -d "{\"status\":\"Confirmed\",\"rowVersion\":\"$RV1\"}"
req PATCH "/admin/suspicions/$ID2" 412 "${ADMIN[@]}" "${JSON[@]}" -d '{"status":"Confirmed","rowVersion":"AAAAAAAAAAE="}'
req PATCH "/admin/suspicions/$ID2" 400 "${ADMIN[@]}" "${JSON[@]}" -d '{"status":"Open","rowVersion":"AAAAAAAAAAE="}'
req PATCH "/admin/suspicions/99999999" 404 "${ADMIN[@]}" "${JSON[@]}" -d '{"status":"Confirmed","rowVersion":"AAAAAAAAAAE="}'

req POST "/admin/detections/run?seasonId=1" 200 "${ADMIN[@]}"
check "탐지를 다시 돌려도 중복이 쌓이지 않는다" 'd["inserted"] == 0'

echo "결과: 통과 $pass / 실패 $fail"
[[ $fail -eq 0 ]]
