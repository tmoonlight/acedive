#!/bin/bash
# Acceptance run for the finished package on an Apple silicon Mac.
#   bash mac/check.sh <package.zip> <empty folder>
# Speech comes from the voices built into macOS. Nothing is recorded.
set -u
zip=$1
work=$2
url=http://127.0.0.1:8766
failed=0
ok() { printf 'ok    %s\n' "$1"; }
bad() { printf 'FAIL  %s\n' "$1"; failed=1; }
expect() { if eval "$2"; then ok "$1"; else bad "$1"; fi; }
up() { curl -fsS -m 2 "${url}/health" >/dev/null 2>&1; }
wait_up() { for _ in $(seq 360); do up && return 0; sleep 0.5; done; return 1; }
wait_down() { for _ in $(seq 40); do pgrep -x llama-server >/dev/null || return 0; sleep 0.5; done; return 1; }
say_wav() { say -v "$1" -o "${work}/raw.aiff" "$3" && afconvert -f WAVE -d LEI16@16000 -c 1 "${work}/raw.aiff" "${work}/$2"; }
transcribe() { # file, language, base address
    curl -sS -m 120 -H "Authorization: Bearer ${key}" -F "file=@${work}/$1;type=audio/wav" \
        -F model=Qwen/Qwen3-ASR-1.7B ${2:+-F language=$2} -F response_format=json -w '\n%{http_code} %{time_total}s' \
        "${3:-${url}}/v1/audio/transcriptions"
}

sw_vers; sysctl -n machdep.cpu.brand_string hw.memsize
# Unpacked by the program a double click in Finder uses.
mkdir -p "${work}/包 裹" && cp "${zip}" "${work}/包 裹/package.zip" && rm "${zip}" || exit 1
app="${work}/包 裹/ACEDive Qwen ASR"
open -a "Archive Utility" "${work}/包 裹/package.zip"
for _ in $(seq 180); do
    [ -d "${app}" ] && ! pgrep -x "Archive Utility" >/dev/null && break
    size=$(du -sk "${app}" 2>/dev/null | cut -f1)
    [ -n "${size}" ] && [ "${size}" = "${before:-}" ] && [ "${size}" -gt 2400000 ] && break
    before=${size}; sleep 2
done
expect "double click unpacks it" '[ -d "${app}" ]'
if [ ! -d "${app}" ]; then ls -la "${work}/包 裹"; ditto -x -k "${work}/包 裹/package.zip" "${work}/包 裹" || exit 1; fi
(cd "${app}/model" && shasum -a 256 *.gguf)
rm "${work}/包 裹/package.zip"
find "${app}" -type f | while read -r f; do stat -f '%Sp %z %N' "$f"; done
expect "start script and server are executable" '[ -x "${app}/启动语音服务.command" ] && [ -x "${app}/runtime/llama-server" ]'

# As if a browser had downloaded it.
find "${app}" -exec xattr -w com.apple.quarantine "0083;676a0000;Safari;" {} \;
spctl --assess --type execute -v "${app}/runtime/llama-server" 2>&1 | sed 's/^/      spctl: /'
codesign -dv "${app}/runtime/llama-server" 2>&1 | grep -E 'Signature|flags' | sed 's/^/      /'

echo "== first start, the way the guide describes it, without Homebrew on the path"
began=$(date +%s)
env -i HOME="${HOME}" USER="${USER}" LANG=zh_CN.UTF-8 TERM=xterm PATH=/usr/bin:/bin:/usr/sbin:/sbin \
    script -q -t 0 "${work}/screen.txt" /bin/bash "${app}/启动语音服务.command" >/dev/null 2>&1 </dev/null &
wait_up || { bad "service came up"; cat "${work}/screen.txt" "${app}/service.log"; exit 1; }
ok "service came up after $(($(date +%s) - began)) s"
sleep 2
sed "s/$(cat "${app}/api-key.txt")/<key>/" "${work}/screen.txt"
key=$(cat "${app}/api-key.txt")
expect "download mark removed" '! xattr -r "${app}" | grep -q quarantine'
expect "key is private to the user" '[ "$(stat -f %Lp "${app}/api-key.txt")" = 600 ] && [ ${#key} = 32 ]'
expect "key, model and address are shown" 'grep -q "${key}" "${work}/screen.txt" && grep -q "Qwen/Qwen3-ASR-1.7B" "${work}/screen.txt" && grep -q "http://$(ipconfig getifaddr en0):8766" "${work}/screen.txt"'
ps axww -o command >"${work}/processes.txt"
expect "key is not in the process list" '! grep -q "${key}" "${work}/processes.txt"'
expect "Mac kept awake" 'pgrep -x caffeinate >/dev/null'
foreign=$(lsof -p "$(pgrep -x llama-server)" | awk '{print $NF}' | grep -E 'dylib|homebrew|/usr/local|/opt/' | grep -v "ACEDive")
expect "loads nothing outside the package and macOS" '! printf "%s" "${foreign}" | grep -qE "homebrew|/usr/local|/opt/"'
grep -iE 'metal|device|offload|MTL|CPU' "${app}/service.log" | head -30 | sed 's/^/      /'

echo "== requests"
say -v '?' | grep -E 'zh_|en_US' | head -12
chinese=$(say -v '?' | grep 'zh_CN' | head -1 | sed -E 's/ +zh_CN.*//')
say_wav "${chinese}" zh.wav "请打开计算器"
say_wav "${chinese}" zh2.wav "在搜索框里输入今天的天气"
say_wav Samantha en.wav "Open the calculator"
long=""; for _ in $(seq 12); do long="${long}打开设置窗口，找到显示选项，把缩放比例改成百分之一百二十五。"; done
say_wav "${chinese}" long.wav "${long}"
python3 - "${work}" <<'PY'
import sys, wave
d = sys.argv[1]
with wave.open(d + "/long.wav") as w: data, rate = w.readframes(59 * 16000), w.getframerate()
for name, audio in (("long.wav", data), ("silence.wav", bytes(48000))):
    with wave.open(d + "/" + name, "wb") as w:
        w.setparams((1, 2, 16000, 0, "NONE", "")); w.writeframes(audio)
print("      long clip", len(data) / 32000, "s at", rate)
PY
for try in "zh.wav zh" "zh.wav zh" "zh2.wav zh" "en.wav en" "zh.wav" "silence.wav zh" "long.wav zh"; do
    printf '%s -> ' "${try}"; transcribe ${try} | tee "${work}/last.txt"; echo
    case "${try}" in
        zh.wav*) expect "calculator" 'grep -q "打开计算器" "${work}/last.txt"' ;;
        zh2*) expect "search box" 'grep -q "搜索框.*天气" "${work}/last.txt"' ;;
        en*) expect "English" 'grep -qi "open the calculator" "${work}/last.txt"' ;;
        long*) expect "long clip" 'grep -q " *200" "${work}/last.txt" && grep -q "缩放比例" "${work}/last.txt"' ;;
    esac
    expect "no template text" '! grep -q "asr_text\|language " "${work}/last.txt"'
done
address=$(ipconfig getifaddr en0)
expect "reachable at the address on screen" 'grep -q "http://${address}:8766" "${work}/screen.txt" && transcribe zh.wav zh "http://${address}:8766" | grep -q 计算器'
expect "refused without the key" '[ "$(curl -s -o /dev/null -w "%{http_code}" -F "file=@${work}/zh.wav" ${url}/v1/audio/transcriptions)" = 401 ]'
expect "log holds no spoken text and no key" '! grep -q "计算器\|calculator\|${key}" "${app}/service.log"'

echo "== second start while running"
/bin/bash "${app}/启动语音服务.command" </dev/null >"${work}/second.txt" 2>&1; code=$?
expect "says it is running, leaves it alone" '[ ${code} = 0 ] && grep -q "已经在运行" "${work}/second.txt" && up'

echo "== stop"
pkill -HUP -f "bash.*启动语音服务.command"
expect "server ends with its window" wait_down
expect "nothing left behind" '! pgrep -x caffeinate >/dev/null'

echo "== double click"
open "${app}/启动语音服务.command"
if wait_up; then
    ok "double click starts it"
    expect "same key as before" '[ "$(cat "${app}/api-key.txt")" = "${key}" ]'
    transcribe zh.wav zh; echo
    pkill -x Terminal
    expect "server ends when Terminal closes" wait_down
else
    bad "double click starts it"; ps ax | grep -i terminal | head
fi

echo "== port taken"
python3 -m http.server 8766 --bind 127.0.0.1 >/dev/null 2>&1 & other=$!
sleep 1
/bin/bash "${app}/启动语音服务.command" </dev/null >"${work}/taken.txt" 2>&1; code=$?
expect "says the port is taken" '[ ${code} = 1 ] && grep -q "已被占用" "${work}/taken.txt" && ! pgrep -x llama-server >/dev/null'
kill ${other}
tail -n 15 "${app}/service.log" | sed 's/^/      /'
exit ${failed}
