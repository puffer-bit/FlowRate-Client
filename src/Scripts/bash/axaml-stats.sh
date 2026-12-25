#!/usr/bin/env bash
# Counts the selector kinds the explicit-themes rule forbids in the client's AXAML, so the refactor
# can only push the numbers down. Selectors inside a ControlTheme are skipped: there `^` and
# `/template/` are the allowed way to style variants and template parts.
#
# Usage: ./axaml-stats.sh            totals per kind
#        ./axaml-stats.sh --files    also the worst files
#
# Kinds (one selector can hit several):
#   descendant  has a space or `>` between parts (outside /template/)
#   is          uses :is(...)
#   type.class  starts with a bare type plus class, like Border.x
#   type        a bare type alone, styling every control of that type
#   template    /template/ outside a theme
#
# Then what the design tokens should take over, themes included:
#   text without theme   TextBlock, SelectableTextBlock with no Theme
#   FontSize in place    a number, or a token on the text itself instead of a theme of the type scale
#   Foreground in place  on a text; allowed, this is how a text gets its color, so it is only watched
#   icon size number     an Image as wide as it is high, or an IconSize, set by a number
set -euo pipefail
cd "$(dirname "$(readlink -f "$0")")/../.."

python3 -I - "${1:-}" <<'PY'
import re, sys, pathlib, collections

skip = {"IconImages.axaml"}
kinds = ["descendant", "is", "type.class", "type", "template"]
total = collections.Counter()
per_file = collections.Counter()
selectors = themes = 0
token_kinds = ["text without theme", "FontSize in place", "Foreground in place", "icon size number"]
tokens = collections.Counter()
tokens_per_file = collections.Counter()
element = re.compile(r"<([\w:.]+)((?:\s+[\w:.]+\s*=\s*(?:\"[^\"]*\"|'[^']*'))*)\s*/?>")
attribute = re.compile(r"([\w:.]+)\s*=\s*(?:\"([^\"]*)\"|'([^']*)')")


def token_hits(text):
    for tag, attributes in element.findall(re.sub(r"<!--.*?-->", "", text, flags=re.S)):
        a = {name: x or y for name, x, y in attribute.findall(attributes)}
        if tag in ("TextBlock", "SelectableTextBlock"):
            if "Theme" not in a:
                yield "text without theme"
            if "FontSize" in a:
                yield "FontSize in place"
            if "Foreground" in a:
                yield "Foreground in place"
        width = a.get("Width", "")
        if a.get("IconSize", "").isdigit() or tag == "Image" and width.isdigit() and width == a.get("Height"):
            yield "icon size number"


for path in sorted(pathlib.Path(".").rglob("*.axaml")):
    if path.name in skip or any(p in ("bin", "obj") for p in path.parts):
        continue
    text = path.read_text(encoding="utf-8")
    themes += len(re.findall(r"<ControlTheme\b", text))
    for kind in token_hits(text):
        tokens[kind] += 1
        tokens_per_file[str(path)] += kind != "Foreground in place"
    # Cut ControlTheme bodies out: their nested selectors are allowed.
    outside = re.sub(r"<ControlTheme\b.*?</ControlTheme>", "", text, flags=re.S)
    for sel in re.findall(r"<Style\b[^>]*?\bSelector=\"([^\"]*)\"", outside):
        selectors += 1
        for part in sel.split(","):
            s = part.strip()
            hits = set()
            if "/template/" in s:
                hits.add("template")
            bare = re.sub(r"\s*/template/\s*", "/", s)
            if re.search(r"\s|>", bare.replace("> ", ">").strip()) or ">" in bare:
                hits.add("descendant")
            if ":is(" in s:
                hits.add("is")
            if s.startswith("^"):
                pass
            elif re.fullmatch(r"[A-Za-z_][\w|:]*", s):
                hits.add("type")
            elif re.match(r"[A-Za-z_][\w|:]*\.", s) and not hits & {"descendant"}:
                hits.add("type.class")
            for k in hits:
                total[k] += 1
            if hits:
                per_file[str(path)] += 1

print(f"selectors outside themes: {selectors}, ControlTheme: {themes}")
for k in kinds:
    print(f"  {k:<11} {total[k]}")
print(f"  forbidden   {sum(per_file.values())}")
print("design tokens:")
for k in token_kinds:
    print(f"  {k:<20} {tokens[k]}")
if sys.argv[1] == "--files":
    print()
    for f, n in per_file.most_common(20):
        print(f"  {n:4}  {f}")
    print()
    for f, n in tokens_per_file.most_common(20):
        print(f"  {n:4}  {f}")
PY
