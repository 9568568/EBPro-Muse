"""差分实验命令行：python tools/diff_emtp.py 改前.emtp 改后.emtp

EBPro 里每次只改一个属性，保存前后各一份，diff 明文定位字段。
"""
import json
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
from ebpro_claude.offline.diff import diff_emtp

if __name__ == "__main__":
    if len(sys.argv) != 3:
        print(__doc__)
        raise SystemExit(2)
    a = Path(sys.argv[1]).read_bytes()
    b = Path(sys.argv[2]).read_bytes()
    print(json.dumps(diff_emtp(a, b), ensure_ascii=False, indent=2))
