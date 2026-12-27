#!/usr/bin/env python3
"""Reconcile the live BepInEx config with what this build actually defines.

Runs after every build. It is deliberately conservative:

  * orphaned entries -- keys the plugin no longer defines -- are REMOVED,
    because BepInEx preserves unknown keys forever and they accumulate into
    a file that no longer describes the plugin.
  * missing entries are only REPORTED. BepInEx writes them itself, with the
    correct type metadata and comments, the next time the plugin binds.
  * values that differ from a default are never touched. That is the user's
    tuning, and the whole point of a config file.

A backup is written before any change.
"""
import io, os, re, shutil, sys, time

src_dir, cfg_path = sys.argv[1], sys.argv[2]

if not os.path.isfile(cfg_path):
    print(f"[sync-config] no config at {cfg_path} yet; it appears on first run.")
    sys.exit(0)

# --- what this build defines -------------------------------------------
defined = {}
for name in sorted(os.listdir(src_dir)):
    if not name.endswith(".cs"):
        continue
    text = io.open(os.path.join(src_dir, name), encoding="utf-8").read()
    for section, key, default in re.findall(
            r'[Cc]onfig\.Bind\(\s*"([^"]+)"\s*,\s*"([^"]+)"\s*,\s*([^,]+?),', text, re.S):
        d = default.strip().rstrip("f")
        d = d.replace("new KeyboardShortcut(KeyCode.", "").rstrip(")")
        defined[(section, key)] = d

# --- what the file holds -----------------------------------------------
# newline="" throughout: BepInEx writes this file with CRLF, and rewriting it
# through Python's default translation would silently convert the whole thing.
lines = io.open(cfg_path, encoding="utf-8", newline="").read().split("\n")
present, section = {}, None
for line in lines:
    stripped = line.strip()
    if stripped.startswith("[") and stripped.endswith("]"):
        section = stripped[1:-1]
    elif "=" in stripped and not stripped.startswith("#") and section:
        k, v = stripped.split("=", 1)
        present[(section, k.strip())] = v.strip()

orphans = [k for k in present if k not in defined]
missing = [k for k in defined if k not in present]

# --- remove orphans, with their comment blocks --------------------------
out = list(lines)

if orphans:
    # Matched on (section, key), NOT on key alone. Keys repeat across
    # sections -- "Enabled" and "Intensity" appear in several -- so a name
    # match deletes every one of them the moment any single section's copy
    # becomes an orphan. That is a config-destroying bug, and it destroyed
    # three settings before it was noticed.
    orphan_pairs = set(orphans)
    out, section = [], None
    for line in lines:
        stripped = line.strip()
        if stripped.startswith("[") and stripped.endswith("]"):
            section = stripped[1:-1]

        key = stripped.split("=", 1)[0].strip() if "=" in stripped else None
        if key and section and (section, key) in orphan_pairs:
            # drop the comment block that introduced it
            j = len(out) - 1
            while j >= 0 and (out[j].startswith("#") or out[j].strip() == ""):
                j -= 1
            del out[j + 1:]
            continue

        out.append(line)

# A section whose every key has gone leaves a bare header behind, and a
# previous run that removed the last key will not have cleaned it up -- so this
# runs unconditionally, not only when something was removed this time.
if True:
    # A section whose every key has gone leaves a bare header behind.
    live_sections = {k[0] for k in defined}
    pruned, i = [], 0
    while i < len(out):
        line = out[i].strip()
        if line.startswith("[") and line.endswith("]") and line[1:-1] not in live_sections:
            i += 1
            while i < len(out) and not out[i].strip().startswith("["):
                if out[i].strip() != "":
                    break
                i += 1
            continue
        pruned.append(out[i])
        i += 1

    if pruned != lines:
        shutil.copy2(cfg_path, f"{cfg_path}.bak-{time.strftime('%Y%m%d-%H%M%S')}")
        io.open(cfg_path, "w", encoding="utf-8", newline="").write("\n".join(pruned))
        for section in {k[0] for k in present} - {k[0] for k in defined}:
            print(f"[sync-config]   removed empty section [{section}]")

# --- report -------------------------------------------------------------
print(f"[sync-config] {len(defined)} settings defined, {len(present)} in the file.")
for section, key in sorted(orphans):
    print(f"[sync-config]   removed orphan  [{section}] {key} = {present[(section, key)]}")
for section, key in sorted(missing):
    print(f"[sync-config]   will be created [{section}] {key} (default {defined[(section, key)]})")

def as_number(text):
    try:
        return float(text)
    except ValueError:
        return None

def normalise(text):
    """An unset key and a default of None or "" are the same thing."""
    t = text.strip().strip('"')
    return "" if t.lower() == "none" else t

tuned = []
for k in sorted(set(defined) & set(present)):
    want, have = defined[k], present[k]
    a, b = as_number(want), as_number(have)
    same = ((a is not None and b is not None and abs(a - b) < 1e-12)
            or normalise(want).lower() == normalise(have).lower())
    if not same and k[1] != "ConfigVersion":
        tuned.append(f"[{k[0]}] {k[1]}={have} (default {want})")

if tuned:
    print(f"[sync-config]   left alone, tuned by hand: {', '.join(tuned)}")
