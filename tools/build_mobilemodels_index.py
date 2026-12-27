from __future__ import annotations

import argparse
import json
import re
import subprocess
from pathlib import Path

SOURCES = (
    ("oppo_cn.md", "OPPO", "zh-CN", "CN"),
    ("oppo_global_en.md", "OPPO", "en", "Global"),
    ("oneplus.md", "OnePlus", "zh-CN", "ALL"),
    ("oneplus_en.md", "OnePlus", "en", "Global"),
    ("realme_cn.md", "realme", "zh-CN", "CN"),
    ("realme_global_en.md", "realme", "en", "Global"),
)

HEADER = re.compile(r"^\*\*(?P<name>.+?)(?:\s*\(`(?P<codename>[^`]+)`\))?:\*\*$")
MODEL_LINE = re.compile(r"^(?P<codes>(?:`[^`]+`\s*)+):\s*(?P<name>.+?)\s*$")
HEADING = re.compile(r"^##\s+(?P<title>.+?)\s*$")


def parse_file(path: Path, brand: str, locale: str, market: str) -> list[dict]:
    entries: list[dict] = []
    section = ""
    group = ""
    group_alias = ""
    skip = False
    for raw_line in path.read_text(encoding="utf-8").splitlines():
        heading = HEADING.match(raw_line)
        if heading:
            section = heading.group("title")
            skip = any(word in section for word in ("手表", "手环", "穿戴", "Watch", "Band", "Wearable"))
            group = ""
            group_alias = ""
            continue
        if skip:
            continue
        header = HEADER.match(raw_line.strip())
        if header:
            group = header.group("name").strip()
            group_alias = (header.group("codename") or "").strip()
            continue
        model = MODEL_LINE.match(raw_line.strip())
        if not model:
            continue
        codes = [value.strip("`").strip() for value in re.findall(r"`[^`]+`", model.group("codes"))]
        name = model.group("name").strip()
        aliases: list[str] = []
        for alias in (group, group_alias):
            if alias and alias.casefold() != name.casefold() and alias not in aliases:
                aliases.append(alias)
        entries.append(
            {
                "brand": brand,
                "name": name,
                "family": group or name,
                "codename": group_alias,
                "aliases": aliases,
                "codes": codes,
                "locale": locale,
                "market": market,
                "section": section,
                "source_file": path.name,
            }
        )
    return entries


def build(source: Path) -> dict:
    brand_dir = source / "brands"
    entries: list[dict] = []
    seen: set[tuple] = set()
    for filename, brand, locale, market in SOURCES:
        for entry in parse_file(brand_dir / filename, brand, locale, market):
            key = (entry["brand"], entry["name"], tuple(entry["codes"]), locale, market)
            if key not in seen:
                seen.add(key)
                entries.append(entry)
    entries.sort(key=lambda item: (item["brand"], item["name"].casefold(), item["codes"]))
    try:
        commit = subprocess.check_output(
            ["git", "-C", str(source), "rev-parse", "HEAD"],
            text=True,
            encoding="utf-8",
        ).strip()
    except (OSError, subprocess.CalledProcessError):
        commit = "unknown"
    return {
        "schema": 1,
        "source": "https://github.com/KHwang9883/MobileModels",
        "source_commit": commit,
        "license": "CC BY-NC-SA 4.0",
        "entries": entries,
    }


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--source", type=Path, required=True)
    parser.add_argument("--output", type=Path, default=Path("src/OtaStudio.App/Resources/model_index.json"))
    options = parser.parse_args()
    payload = build(options.source)
    options.output.parent.mkdir(parents=True, exist_ok=True)
    options.output.write_text(json.dumps(payload, ensure_ascii=False, separators=(",", ":")), encoding="utf-8")
    print(f"Wrote {len(payload['entries'])} entries to {options.output}")


if __name__ == "__main__":
    main()
