"""MCP 协议层：stdio JSON-RPC（initialize / tools/list / tools/call / ping）。

自实现，不依赖 MCP SDK 版本变动。工具错误以 isError 内容回读，不崩进程。
"""
import json
import sys

from . import __version__
from .errors import EBProError
from .tools import build_registry

PROTOCOL_VERSION = "2024-11-05"
SUPPORTED_PROTOCOLS = ("2024-11-05", "2025-03-26", "2025-06-18", "2025-11-25")


class MCPServer:
    def __init__(self, registry=None):
        self.registry = registry or build_registry()

    def handle(self, msg):
        """处理一条 JSON-RPC 消息，返回响应 dict 或 None（通知）。"""
        if not isinstance(msg, dict):
            return self._error(None, -32600, "请求必须是 JSON 对象")
        method = msg.get("method", "")
        msg_id = msg.get("id")
        params = msg.get("params") or {}
        if not isinstance(params, dict):
            return self._error(msg_id, -32602, "params 必须是 JSON 对象")
        if msg_id is None:  # notification
            return None
        try:
            if method == "initialize":
                requested = params.get("protocolVersion")
                result = {
                    # 协议协商：客户端版本在支持清单内则回同版，否则回本端最新支持版
                    "protocolVersion": requested if requested in SUPPORTED_PROTOCOLS
                                       else PROTOCOL_VERSION,
                    "capabilities": {"tools": {}},
                    "serverInfo": {"name": "EBPro-Muse", "version": __version__},
                }
            elif method == "ping":
                result = {}
            elif method == "tools/list":
                result = {"tools": self.registry.list_tools()}
            elif method == "tools/call":
                result = self._call_tool(params)
            else:
                return self._error(msg_id, -32601, f"未知方法 {method}")
        except EBProError as e:
            result = self._tool_error(e.to_dict())
        except Exception as e:  # 错误回读，不崩进程
            result = self._tool_error({"error": "internal", "message": str(e)})
        return {"jsonrpc": "2.0", "id": msg_id, "result": result}

    def _call_tool(self, params):
        name = params.get("name", "")
        arguments = params.get("arguments") or {}
        try:
            out = self.registry.call(name, arguments)
        except EBProError as e:
            return self._tool_error(e.to_dict())
        return {"content": [{"type": "text",
                             "text": json.dumps(out, ensure_ascii=False, indent=2)}],
                "isError": False}

    @staticmethod
    def _tool_error(payload):
        return {"content": [{"type": "text",
                             "text": json.dumps(payload, ensure_ascii=False, indent=2)}],
                "isError": True}

    @staticmethod
    def _error(msg_id, code, message):
        return {"jsonrpc": "2.0", "id": msg_id,
                "error": {"code": code, "message": message}}

    def serve(self, stdin=None, stdout=None):
        stdin = stdin or sys.stdin
        stdout = stdout or sys.stdout
        for line in stdin:
            line = line.strip()
            if not line:
                continue
            try:
                msg = json.loads(line)
            except ValueError:
                resp = self._error(None, -32700, "JSON 解析失败")
                stdout.write(json.dumps(resp, ensure_ascii=False) + "\n")
                stdout.flush()
                continue
            resp = self.handle(msg)
            if resp is not None:
                stdout.write(json.dumps(resp, ensure_ascii=False) + "\n")
                stdout.flush()
