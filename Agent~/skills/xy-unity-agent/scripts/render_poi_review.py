"""Render a self-contained editable review from a UTF-8 JSON brief on stdin."""
import argparse
import html
import json
from pathlib import Path
import re
import sys
import unicodedata

PALETTE = {
    "原文": ("#F2F7F4", "#92B4A6", "#173D33"),
    "已核实": ("#EDF5FA", "#95B6C6", "#22495C"),
    "建议": ("#F4F2FA", "#B6ACCB", "#493A67"),
    "待确认": ("#FFF7E9", "#D4AF73", "#654C29"),
    "后续定稿": ("#EDF4FA", "#9FADC5", "#354A64"),
}


def lines(text, width):
    return sum(max(1, (sum(2 if unicodedata.east_asian_width(c) in "FWA" else 1
                           for c in line) + width - 1) // width) for line in text.split("\n"))


def layout(page):
    nodes, edges, ids = [], [], set()
    y = 34
    for row in page["rows"]:
        if not 1 <= len(row) <= 2:
            raise ValueError("Each row needs one or two cards.")
        width = 1196 if len(row) == 1 else 574
        height = 116
        for column, card in enumerate(row):
            key, kind, title, body = (card[k] for k in ("id", "kind", "title", "body"))
            if not key or key in ids:
                raise ValueError(f"Duplicate or missing card id: {key}")
            ids.add(key)
            fill, stroke, color = PALETTE[kind]
            title = f"{kind} · {title}"
            height = max(height, 38 + 30 * lines(title, (width-40)//13)
                         + 28 * lines(body, (width-40)//10))
            nodes.append(dict(id=key, x=36+column*622, y=y, w=width, h=height,
                              title=title, body=body, fill=fill, stroke=stroke,
                              color=color, size=21, bold=True))
        for node in nodes[-len(row):]:
            node["h"] = height
        y += height + 54
    for source, target in page.get("links", []):
        if source not in ids or target not in ids:
            raise ValueError(f"Unknown edge: {source} -> {target}")
        edges.append(dict(id=f"edge-{len(edges)}", source=source, target=target, vertices=[]))
    if not nodes or any(e["id"] in ids for e in edges):
        raise ValueError("Page needs cards with unique graph ids.")
    return dict(name=page["name"], w=1268, h=y, nodes=nodes, edges=edges)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    brief = json.loads(sys.stdin.buffer.read().decode("utf-8-sig"))
    pages = [layout(page) for page in brief["pages"]]
    if not pages or args.output.suffix.lower() != ".html":
        parser.error("Provide at least one page and an .html output path.")
    template = Path(__file__).resolve().parents[1] / "references" / "poi-review-template.html"
    doc = template.read_text(encoding="utf-8")
    title = html.escape(brief["title"])
    doc = doc.replace("<title>点位流程审核稿</title>", f"<title>{title}</title>")
    doc = doc.replace("<strong>点位流程审核稿</strong>", f"<strong>{title}</strong>")
    pattern = r'(<script type="application/json" id="pages">).*?(</script>)'
    payload = json.dumps(pages, ensure_ascii=False).replace("<", r"\u003c")
    doc, count = re.subn(pattern, lambda m: m[1]+payload+m[2], doc, flags=re.S)
    if count != 1:
        raise ValueError("Review template is missing the pages container.")
    with args.output.open("x", encoding="utf-8") as output:
        output.write(doc)


if __name__ == "__main__":
    main()
