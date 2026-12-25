"""C# 引擎子进程客户端：stdin/stdout JSONL，超时与崩溃重启，错误透传。

引擎只做在线操作（剪贴板/切窗/读回/编译/模拟/截图/界面兜底），
不做离线生成，避免双份逻辑。引擎缺失时结构化报错，不假装成功。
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

    def available(self):
        return bool(self.engine_path) and Path(self.engine_path).exists()

    def _ensure_proc(self):
        if self._proc is not None and self._proc.poll() is None:
            return self._proc
        if not self.available():
            raise EngineUnavailable(
                "C# 引擎不可用：在线操作（粘贴/切窗/编译/模拟/截图）需要引擎",
                {"engine_path": self.engine_path,
                 "hint": "把 WeintekMcp.exe 放到 engine/ 目录，或在配置里指定 engine_path；"
                         "离线工具（点表/规格/预览/lint/生成）不受影响"})
        self._proc = subprocess.Popen(
            [str(self.engine_path)], stdin=subprocess.PIPE,
            stdout=subprocess.PIPE, stderr=subprocess.PIPE,
            text=True, encoding="utf-8", bufsize=1)
        return self._proc

    def call(self, method, params=None, timeout=None):
        """JSONL 请求/响应：{"id":n,"method":...,"params":{...}} -> {"id":n,"result":...}"""
        with self._lock:
            proc = self._ensure_proc()
            self._seq += 1
            req = {"id": self._seq, "method": method, "params": params or {}}
            try:
                proc.stdin.write(json.dumps(req, ensure_ascii=False) + "\n")
                proc.stdin.flush()
            except (BrokenPipeError, OSError) as e:
                self._proc = None
                raise EngineUnavailable(f"引擎进程写入失败（已标记重启）: {e}")
            line = self._readline(proc, timeout or self.timeout)
            if line is None:
                self._proc = None
                raise EngineUnavailable(
                    f"引擎响应超时（{timeout or self.timeout}s），进程已标记重启",
                    {"method": method})
            try:
                resp = json.loads(line)
            except ValueError:
                raise EngineUnavailable(f"引擎响应不是 JSON: {line[:200]!r}")
            if "error" in resp and resp["error"]:
                err = resp["error"]
                raise EngineUnavailable(
                    err.get("message", str(err)) if isinstance(err, dict) else str(err),
                    {"method": method, "engine_error": err})
            return resp.get("result", resp)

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
            except OSError:
                pass
            self._proc = None
