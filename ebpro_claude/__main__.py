"""CLI：python -m ebpro_claude [serve|doctor|capabilities|tools|demo|mcp-config]

无参数默认启动 MCP stdio 服务（Agent 配置里直接用）。
"""
import argparse
import json
import sys
from pathlib import Path

from .config import load_config
from .errors import EBProError
from .server import MCPServer
from .tools import build_registry


def _print(obj):
    print(json.dumps(obj, ensure_ascii=False, indent=2))


def main(argv=None):
    parser = argparse.ArgumentParser(prog="ebpro-Muse", description="EBPro-Muse MCP 服务")
    parser.add_argument("command", nargs="?", default="serve",
                        choices=["serve", "doctor", "capabilities", "tools",
                                 "mcp-config", "build", "preview", "lint"])
    parser.add_argument("--tags", help="点表 CSV 路径（build 用）")
    parser.add_argument("--alarms", help="报警表 CSV 路径（build 用）")
    parser.add_argument("--spec", help="规格 JSON 路径（preview/lint 用）")
    parser.add_argument("--out", help="输出路径")
    parser.add_argument("--config", help="配置文件路径")
    args = parser.parse_args(argv)

    try:
        return _run(args, parser)
    except EBProError as e:
        _print(e.to_dict())
        return 1
    except (OSError, ValueError) as e:
        _print({"error": "io_error", "message": str(e)})
        return 1


def _run(args, parser):
    config = load_config(args.config)
    if args.command == "serve":
        MCPServer(build_registry(config=config)).serve()
        return 0

    registry = build_registry(config=config)
    if args.command == "doctor":
        _print(registry.call("eb_doctor"))
    elif args.command == "capabilities":
        _print(registry.call("eb_capabilities"))
    elif args.command == "tools":
        for t in registry.list_tools():
            print(f"{t['name']}\t{t['description']}")
    elif args.command == "mcp-config":
        _print({"mcpServers": {"ebpro-Muse": {
            "command": sys.executable, "args": ["-m", "ebpro_claude"],
            "cwd": str(Path.cwd())}}})
    elif args.command == "build":
        if not args.tags:
            parser.error("build 需要 --tags 点表.csv")
        tags = registry.call("eb_import_tags", {"path": args.tags})
        alarms = (registry.call("eb_import_alarms", {"path": args.alarms})
                  if args.alarms else {"alarms": []})
        built = registry.call("eb_build_from_iotable",
                              {"tags": tags["tags"], "alarms": alarms["alarms"]})
        if args.out:
            Path(args.out).write_text(
                json.dumps(built["spec"], ensure_ascii=False, indent=2), encoding="utf-8")
            _print({"spec_written": args.out, "summary": built["summary"],
                    "warnings": built["warnings"]})
        else:
            _print(built)
    elif args.command in ("preview", "lint"):
        if not args.spec:
            parser.error(f"{args.command} 需要 --spec 规格.json")
        spec = json.loads(Path(args.spec).read_text(encoding="utf-8"))
        if args.command == "preview":
            out = registry.call("eb_preview_html",
                                {"spec": spec, "output_path": args.out or "preview.html"})
            _print(out)
        else:
            result = registry.call("eb_lint", {"spec": spec})
            _print(result)
            return 0 if result["ok"] else 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
