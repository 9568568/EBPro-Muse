"""C# 引擎子进程客户端：MCP stdio JSON-RPC，超时与崩溃重启，错误透传。

引擎（WeintekMcp.exe，现有 weintek-mcp-new 底子）本身是 MCP 服务：
initialize 握手后 tools/call 调用 eb_* 工具。引擎只做在线操作
（剪贴板/切窗/读回/编译/模拟/截图/界面兜底），不做离线生成。
引擎缺失时结构化报错，不假装成功。
"""
import json
import subprocess
import threading
from pathlib import Path

from .errors import EngineUnavailable


class EngineClient:
    def __init__(self, engine_path=None, timeout=60):
        self.engine_path = engine_path
        self.timeout = timeout
        self._proc = None
        self._lock = threading.Lock()
        self._seq = 0
        self._initialized = False

    def available(self):
        return bool(self.engine_path) and Path(self.engine_path).exists()

    def _ensure_proc(self):
        if self._proc is not None and self._proc.poll() is None:
            return self._proc
        if not self.available():
            raise EngineUnavailable(
                "C# 引擎不可用：在线操作（粘贴/切窗/编译/模拟/截图）需要引擎",
                {"engine_path": self.engine_path,
                 "hint": "把 WeintekMcp.exe 放到 engine/ 目录，或在配置里指定 engine_path（获取/构建见 engine/README.md）；"
                         "离线工具（点表/规格/预览/lint/生成）不受影响"})
        self._proc = subprocess.Popen(
            [str(self.engine_path)], stdin=subprocess.PIPE,
            stdout=subprocess.PIPE, stderr=subprocess.PIPE,
            text=True, encoding="utf-8", bufsize=1)
        self._stderr_tail = []
        threading.Thread(target=self._drain_stderr, args=(self._proc,),
                         daemon=True).start()
        return self._proc

    def _drain_stderr(self, proc):
        # stderr 必须持续排空，否则引擎日志写满管道会死锁；只留尾部供诊断
        try:
            for line in proc.stderr:
                self._stderr_tail.append(line.rstrip())
                del self._stderr_tail[:-50]
        except Exception:
            pass

    def _kill_proc(self):
        proc, self._proc = self._proc, None
        self._initialized = False
        if proc is not None and proc.poll() is None:
            try:
                proc.kill()
                proc.wait(timeout=5)
            except Exception:
                pass

    # 本项目工具名 -> 引擎工具名（界面兜底四件套在引擎里是 eb_ui_action）
    _TOOL_MAP = {
        "eb_ui_screenshot": ("eb_screenshot", {}),
        "eb_ui_click": ("eb_ui_action", {"action": "click"}),
        "eb_ui_type": ("eb_ui_action", {"action": "send_keys"}),
        "eb_ui_hotkey": ("eb_ui_action", {"action": "send_keys"}),
        "eb_calibrate_geometry": ("eb_read_window", {}),
    }

    def _rpc(self, proc, method, params, timeout):
        self._seq += 1
        req = {"jsonrpc": "2.0", "id": self._seq,
               "method": method, "params": params or {}}
        try:
            proc.stdin.write(json.dumps(req, ensure_ascii=False) + "\n")
            proc.stdin.flush()
        except (BrokenPipeError, OSError) as e:
            self._kill_proc()
            raise EngineUnavailable(f"引擎进程写入失败（已重启）: {e}")
        # 跳过引擎主动发的通知（无 id）与不匹配的响应，直到拿到本请求 id
        deadline_line = None
        while True:
            line = self._readline(proc, timeout)
            if line is None:
                self._kill_proc()
                raise EngineUnavailable(
                    f"引擎响应超时（{timeout}s），进程已终止待重启",
                    {"method": method,
                     "stderr_tail": getattr(self, "_stderr_tail", [])[-5:]})
            try:
                resp = json.loads(line)
            except ValueError:
                raise EngineUnavailable(f"引擎响应不是 JSON: {line[:200]!r}")
            if isinstance(resp, dict) and resp.get("id") == self._seq:
                break
            deadline_line = line  # 通知/杂讯，继续等本请求响应
        if resp.get("error"):
            err = resp["error"]
            raise EngineUnavailable(
                err.get("message", str(err)) if isinstance(err, dict) else str(err),
                {"method": method, "engine_error": err})
        return resp.get("result", {})

    def call(self, method, params=None, timeout=None):
        """经 MCP tools/call 调用引擎 eb_* 工具，返回解析后的结果。"""
        timeout = timeout or self.timeout
        with self._lock:
            proc = self._ensure_proc()
            if not self._initialized:
                self._rpc(proc, "initialize",
                          {"protocolVersion": "2024-11-05",
                           "capabilities": {},
                           "clientInfo": {"name": "EBPro-Muse", "version": "0.1.0"}},
                          timeout)
                try:
                    proc.stdin.write(json.dumps(
                        {"jsonrpc": "2.0", "method": "notifications/initialized"}) + "\n")
                    proc.stdin.flush()
                except (BrokenPipeError, OSError):
                    pass
                self._initialized = True
            tool, extra = self._TOOL_MAP.get(method, (method, {}))
            arguments = {**extra, **(params or {})}
            result = self._rpc(proc, "tools/call",
                               {"name": tool, "arguments": arguments}, timeout)
            if isinstance(result, dict) and result.get("isError"):
                text = ""
                for item in result.get("content", []):
                    text += item.get("text", "")
                raise EngineUnavailable(text or f"引擎工具 {tool} 返回错误",
                                        {"method": method, "engine_tool": tool})
            # MCP content 文本通常是 JSON，解析后返回结构化结果
            if isinstance(result, dict) and result.get("content"):
                text = "".join(i.get("text", "") for i in result["content"]
                               if isinstance(i, dict))
                try:
                    return json.loads(text)
                except ValueError:
                    return {"text": text}
            return result

    def _readline(self, proc, timeout):
        result = {}

        def reader():
            try:
                result["line"] = proc.stdout.readline()
            except Exception:
                result["line"] = ""

        t = threading.Thread(target=reader, daemon=True)
        t.start()
        t.join(timeout)
        line = result.get("line")
        return line.strip() if line else None

    def close(self):
        if self._proc is not None:
            try:
                self._proc.terminate()
                self._proc.wait(timeout=5)
            except Exception:
                self._kill_proc()
                return
            self._proc = None
            self._initialized = False
