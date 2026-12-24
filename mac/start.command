#!/bin/bash
# 双击启动。关闭窗口或按 Control-C 停止。
# bash 3.2 comes with macOS: write ${name} in braces next to Chinese text.
port=8766
model="Qwen/Qwen3-ASR-1.7B"

cd "$(dirname "${BASH_SOURCE[0]}")" || exit 1
server=""
awake=""

finish() {
    trap - EXIT HUP INT TERM
    [ -n "${awake}" ] && kill "${awake}" 2>/dev/null
    if [ -n "${server}" ]; then
        kill "${server}" 2>/dev/null
        # A second signal ends it at once, even in the middle of a phrase.
        for _ in 1 2 3 4 5 6 7 8 9 10; do
            kill -0 "${server}" 2>/dev/null || break
            sleep 0.2
        done
        kill -9 "${server}" 2>/dev/null
    fi
    exit "${1:-0}"
}
trap 'finish 0' HUP INT TERM
trap 'finish $?' EXIT

fail() {
    printf '\n%s\n' "$1"
    # Keep the reason on screen when Terminal closes finished windows.
    [ -t 0 ] && read -r -p "按回车键关闭。" _
    exit 1
}

# The key goes through stdin, so it never shows up in the process list.
ask() {
    printf 'header = "Authorization: Bearer %s"\n' "${key}" |
        curl -fsS -m 3 --noproxy '*' -K - "http://127.0.0.1:${port}$1" 2>/dev/null
}

details() {
    printf '\n在 Windows 的 ACEDive 打开“语音设置”，语音模型选“Qwen3-ASR · HTTP 服务”，填入：\n\n'
    local found="" name address
    for name in $(ifconfig -l); do
        case "${name}" in en*) ;; *) continue ;; esac
        address=$(ipconfig getifaddr "${name}" 2>/dev/null) || continue
        printf '  语音模型地址   http://%s:%s\n' "${address}" "${port}"
        found=1
    done
    [ -n "${found}" ] || printf '  语音模型地址   没有连接局域网，联网后重新启动即可看到\n'
    printf '  模型 ID        %s\n' "${model}"
    printf '  语音 API Key   %s\n\n' "${key}"
}

printf 'ACEDive Qwen 语音服务\n'

[ "$(sysctl -n hw.optional.arm64 2>/dev/null)" = 1 ] || fail "这个包只支持 Apple 芯片（M 系列）的 Mac。"
IFS=. read -r major minor _ <<<"$(sw_vers -productVersion)"
if [ "${major}" -lt 13 ] || { [ "${major}" -eq 13 ] && [ "${minor:-0}" -lt 3 ]; }; then
    fail "需要 macOS 13.3 或更高版本。"
fi

# Downloaded files carry a mark that keeps macOS from starting unsigned programs.
xattr -dr com.apple.quarantine . 2>/dev/null

if [ ! -s api-key.txt ]; then
    (umask 077 && head -c 16 /dev/urandom | od -An -tx1 | tr -d ' \n' >api-key.txt) 2>/dev/null
fi
key=$(tr -d ' \r\n' <api-key.txt 2>/dev/null)
[ -n "${key}" ] || fail "无法在当前文件夹写入文件。请把整个文件夹移到“文稿”等可写的位置再启动。"

if nc -z 127.0.0.1 "${port}" 2>/dev/null; then
    if ask /v1/models | grep -q "${model}"; then
        printf '\n服务已经在运行。\n'
        details
        [ -t 0 ] && read -r -p "按回车键关闭。" _
        exit 0
    fi
    fail "端口 ${port} 已被占用。如果服务正在另一个窗口加载，请等它就绪；否则先退出占用端口的程序。"
fi

printf '正在加载模型…\n'
# One phrase at a time, greedy, at most 512 tokens: the same limits as on Windows.
./runtime/llama-server \
    -m model/Qwen3-ASR-1.7B-Q8_0.gguf --mmproj model/mmproj-Qwen3-ASR-1.7B-Q8_0.gguf \
    --host 0.0.0.0 --port "${port}" --api-key-file api-key.txt --alias "${model}" \
    -np 1 -c 4096 -n 512 --temp 0 --cache-ram 0 --no-slots --no-ui --offline \
    >service.log 2>&1 </dev/null &
server=$!

until ask /health >/dev/null; do
    if ! kill -0 "${server}" 2>/dev/null; then
        server=""
        tail -n 8 service.log
        fail "启动失败。完整记录在 service.log。"
    fi
    sleep 0.5
done

# The Mac may turn off its screen but stays reachable while the service runs.
caffeinate -i -w "${server}" &
awake=$!

printf '服务就绪。\n'
details
if /usr/libexec/ApplicationFirewall/socketfilterfw --getglobalstate 2>/dev/null | grep -q enabled; then
    printf '系统询问是否允许 llama-server 接受传入连接时，选“允许”。\n'
fi
printf '保持这个窗口打开。关闭窗口或按 Control-C 停止服务。\n'
wait "${server}"
server=""
fail "服务已退出。完整记录在 service.log。"
