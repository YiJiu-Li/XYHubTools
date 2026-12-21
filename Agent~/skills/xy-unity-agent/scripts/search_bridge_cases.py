"""Search the installed, evidence-labelled cases. No Editor, network or project discovery."""
import argparse
import json
from pathlib import Path

def search(query):
    path=Path(__file__).resolve().parents[1]/"references"/"bridge-regressions.json"
    cases=json.loads(path.read_text(encoding="utf-8"))["cases"]
    words=query.casefold().split()
    return [x for x in cases if all(w in json.dumps(x,ensure_ascii=False).casefold() for w in words)]

if __name__=="__main__":
    p=argparse.ArgumentParser(description="按中文词、英文标签或案例 ID 检索已验证边界；无关键词列出全部")
    p.add_argument("keywords",nargs="*")
    print(json.dumps(search(" ".join(p.parse_args().keywords)),indent=2,ensure_ascii=False))
