#!/usr/bin/env python3
"""Repository invariant linter for TianGong CAD Suite.

Replaces prose rules previously scattered across HANDOVER.md, PROJECT.md,
AUTO-HOLE.md, DRAWING.md, FORMAT-CONVERT.md, LICENSE.md, and server/README.md
with fast, deterministic static checks.
"""
import argparse
import os
import re
import subprocess
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
HOST = ROOT / "DEV_0.7_授权"
SRC = HOST / "src"
TESTS = HOST / "tests"
TOOLS = HOST / "tools"
SERVER = HOST / "server"


def rel(p: Path) -> str:
    return p.relative_to(ROOT).as_posix()


def strip_cs_comments_and_strings(text: str) -> str:
    """Strip C# comments and string/char literals while preserving line count."""
    out = []
    i = 0
    n = len(text)
    while i < n:
        c = text[i]
        nxt = text[i + 1] if i + 1 < n else ""
        # Line comment
        if c == "/" and nxt == "/":
            while i < n and text[i] != "\n":
                i += 1
            continue
        # Block comment
        if c == "/" and nxt == "*":
            i += 2
            while i + 1 < n and not (text[i] == "*" and text[i + 1] == "/"):
                if text[i] == "\n":
                    out.append("\n")
                i += 1
            i += 2
            continue
        # Verbatim string @"..."
        if c == "@" and nxt == '"':
            out.append('""')
            i += 2
            while i < n:
                if text[i] == '"':
                    if i + 1 < n and text[i + 1] == '"':
                        i += 2
                        continue
                    i += 1
                    break
                if text[i] == "\n":
                    out.append("\n")
                i += 1
            continue
        # Regular string "..."
        if c == '"':
            out.append('""')
            i += 1
            while i < n:
                if text[i] == "\\":
                    i += 2
                    continue
                if text[i] == '"':
                    i += 1
                    break
                if text[i] == "\n":
                    out.append("\n")
                i += 1
            continue
        # Char literal '...'
        if c == "'":
            out.append("''")
            i += 1
            while i < n:
                if text[i] == "\\":
                    i += 2
                    continue
                if text[i] == "'":
                    i += 1
                    break
                i += 1
            continue
        out.append(c)
        i += 1
    return "".join(out)


def strip_ps_comments(text: str) -> str:
    lines = []
    in_block = False
    for line in text.splitlines():
        if in_block:
            if "#>" in line:
                in_block = False
                line = line.split("#>", 1)[1]
            else:
                lines.append("")
                continue
        if "<#" in line:
            before, after = line.split("<#", 1)
            if "#>" in after:
                line = before + after.split("#>", 1)[1]
            else:
                in_block = True
                line = before
        # Strip simple # comments outside single/double quotes
        in_sq = False
        in_dq = False
        cut = len(line)
        for idx, ch in enumerate(line):
            if ch == "'" and not in_dq:
                in_sq = not in_sq
            elif ch == '"' and not in_sq:
                in_dq = not in_dq
            elif ch == "#" and not in_sq and not in_dq:
                cut = idx
                break
        lines.append(line[:cut])
    return "\n".join(lines)


def check_ps1_utf8_bom(errors: list):
    """Windows PowerShell 5.1 reads BOM-less UTF-8 .ps1 files as GBK, corrupting Chinese text."""
    for p in sorted(HOST.rglob("*.ps1")):
        if any(part in p.parts for part in ("build", "artifacts")):
            continue
        raw = p.read_bytes()
        has_non_ascii = any(b > 127 for b in raw)
        has_bom = raw.startswith(b"\xef\xbb\xbf")
        if has_non_ascii and not has_bom:
            errors.append(f"[PS1-BOM] {rel(p)}: contains non-ASCII text without UTF-8 BOM (breaks PowerShell 5.1)")


def check_version_file(errors: list):
    vf = HOST / "VERSION"
    if not vf.exists():
        errors.append(f"[VERSION] Missing {rel(vf)}")
        return
    ver = vf.read_text(encoding="utf-8-sig").strip()
    if not re.match(r"^\d+\.\d+\.\d+(\.\d+)?$", ver):
        errors.append(f"[VERSION] Invalid VERSION format in {rel(vf)}: {ver!r}")


def check_build_rules(errors: list):
    """Verify build.ps1 enforces Admin exclusion, DevBuild TrainingExport gate, and no third-party DLL refs."""
    bp = TOOLS / "build.ps1"
    if not bp.exists():
        errors.append("[BUILD] Missing DEV_0.7_授权/tools/build.ps1")
        return
    code = strip_ps_comments(bp.read_text(encoding="utf-8-sig"))
    if r"\\src\\Admin\\" not in code:
        errors.append("[BUILD] build.ps1 must exclude src\\Admin\\ from plugin DLL sources")
    if r"\\src\\Modules\\TrainingExport\\" not in code or "TG_DEV_BUILD" not in code:
        errors.append("[BUILD] build.ps1 must gate src\\Modules\\TrainingExport\\ behind -DevBuild / TG_DEV_BUILD")

    allowed_refs = {
        "System.Web.Extensions.dll",
        "System.Data.dll",
        "System.Xml.dll",
        "System.Windows.Forms.dll",
        "System.Drawing.dll",
        "Microsoft.CSharp.dll",
        "System.Management.dll",
        "System.IO.Compression.dll",
        "System.IO.Compression.FileSystem.dll",
    }
    for m in re.finditer(r"/reference:([A-Za-z0-9_.\-]+\.dll)", code):
        dll = m.group(1)
        if dll not in allowed_refs:
            errors.append(f"[NO-3P-DEP] build.ps1 references non-standard assembly: {dll}")

    # Installer/update scripts must not use Compress-Archive (PS 5.1 writes backslash zip entries rejected by server)
    for name in ("make-installer.ps1", "publish-update.ps1"):
        sp = TOOLS / name
        if sp.exists():
            sc = strip_ps_comments(sp.read_text(encoding="utf-8-sig"))
            if re.search(r"\bCompress-Archive\b", sc, re.IGNORECASE):
                errors.append(f"[ZIP-SLASH] {rel(sp)}: must not use Compress-Archive (PS 5.1 writes backslash paths)")


def check_no_tracked_secrets(errors: list):
    """Private keys (.tgkey, server.key) and production ledgers must never be tracked in git."""
    if not (ROOT / ".git").exists():
        return
    try:
        proc = subprocess.run(
            ["git", "ls-files"],
            cwd=str(ROOT),
            capture_output=True,
            text=True,
            encoding="utf-8",
            errors="replace",
            check=False,
        )
        if proc.returncode != 0:
            return
    except OSError:
        return

    for line in proc.stdout.splitlines():
        path = line.strip()
        low = path.lower()
        if low.endswith(".tgkey") or low.endswith("/server.key") or low == "server.key":
            errors.append(f"[SECRET] Private key tracked in git: {path}")
        if low.endswith(".ledger.tsv") and "/tests/fixtures/" not in low:
            errors.append(f"[SECRET] Non-fixture ledger tracked in git: {path}")


def check_license_slots(errors: list):
    """Verify embedded license key/server slots are valid and non-placeholder."""
    key_slot = SRC / "License" / "LicenseKeySlot.cs"
    srv_slot = SRC / "License" / "LicenseServerSlot.cs"
    if key_slot.exists():
        txt = key_slot.read_text(encoding="utf-8-sig")
        m_id = re.search(r'KeyId\s*=\s*"([^"]*)"', txt)
        if not m_id or m_id.group(1).strip() in ("", "placeholder", "testmaster"):
            errors.append(f"[LICENSE-SLOT] {rel(key_slot)}: KeyId is placeholder or testmaster ({m_id.group(1) if m_id else 'missing'})")
        if re.search(r'Value[XY]\s*=\s*"A{40,}=?"', txt):
            errors.append(f"[LICENSE-SLOT] {rel(key_slot)}: contains all-zero placeholder public key")
    if srv_slot.exists():
        txt = srv_slot.read_text(encoding="utf-8-sig")
        m_url = re.search(r'Url\s*=\s*"([^"]*)"', txt)
        if not m_url or not m_url.group(1).startswith("https://"):
            errors.append(f"[LICENSE-SLOT] {rel(srv_slot)}: Url must be an https:// endpoint")


def check_license_protocol_parity(errors: list):
    """Verify C# LicensePlans/LicensePayload/LicenseCodec constants match Python server/tg_license/codec.py."""
    codec_py = SERVER / "tg_license" / "codec.py"
    plans_cs = SRC / "License" / "LicensePlans.cs"
    payload_cs = SRC / "License" / "LicensePayload.cs"
    codec_cs = SRC / "License" / "LicenseCodec.cs"
    if not all(p.exists() for p in (codec_py, plans_cs, payload_cs, codec_cs)):
        return

    py_txt = codec_py.read_text(encoding="utf-8-sig")
    cs_plans = plans_cs.read_text(encoding="utf-8-sig")
    cs_payload = payload_cs.read_text(encoding="utf-8-sig")
    cs_codec = codec_cs.read_text(encoding="utf-8-sig")

    # 1. Alphabet parity
    py_alpha = re.search(r'ALPHABET\s*=\s*"([^"]+)"', py_txt)
    cs_alpha = re.search(r'Alphabet\s*=\s*"([^"]+)"', cs_codec)
    if py_alpha and cs_alpha and py_alpha.group(1) != cs_alpha.group(1):
        errors.append(f"[PROTOCOL-PARITY] Alphabet mismatch: Python={py_alpha.group(1)!r} vs C#={cs_alpha.group(1)!r}")

    # 2. Payload size parity
    py_psz = re.search(r'PAYLOAD_SIZE\s*=\s*(\d+)', py_txt)
    cs_psz = re.search(r'const\s+int\s+Size\s*=\s*(\d+)', cs_payload)
    if py_psz and cs_psz and py_psz.group(1) != cs_psz.group(1):
        errors.append(f"[PROTOCOL-PARITY] Payload size mismatch: Python={py_psz.group(1)} vs C#={cs_psz.group(1)}")

    # 3. Checksum salt parity
    py_salt = re.search(r'CHECK_SALT\s*=\s*b"([^"]+)"', py_txt)
    cs_salt = re.search(r'CheckSalt\s*=.*?"([^"]+)"', cs_codec)
    if py_salt and cs_salt and py_salt.group(1) != cs_salt.group(1):
        errors.append(f"[PROTOCOL-PARITY] Checksum salt mismatch: Python={py_salt.group(1)!r} vs C#={cs_salt.group(1)!r}")

    # 4. Plan codes & days parity
    cs_consts = {m.group(1): int(m.group(2)) for m in re.finditer(r'public\s+const\s+byte\s+(\w+)\s*=\s*(\d+)\s*;', cs_plans)}
    cs_plan_map = {}
    for m in re.finditer(r'new\s+LicensePlan\(\s*(\w+)\s*,\s*"([^"]+)"\s*,\s*"[^"]+"\s*,\s*(\d+)\s*\)', cs_plans):
        code_name, letter, days = m.group(1), m.group(2), int(m.group(3))
        if code_name in cs_consts:
            cs_plan_map[cs_consts[code_name]] = (letter, days)

    py_plans = {int(m.group(1)): int(m.group(2)) for m in re.finditer(r'(\d+)\s*:\s*\("[^"]+"\s*,\s*(\d+)\)', py_txt)}
    py_letters = {int(m.group(2)): m.group(1) for m in re.finditer(r'"([A-Z]+)"\s*:\s*(\d+)', py_txt)}
    py_plan_map = {code: (py_letters.get(code, ""), days) for code, days in py_plans.items()}

    if cs_plan_map != py_plan_map:
        errors.append(f"[PROTOCOL-PARITY] License plans mismatch: C#={cs_plan_map} vs Python={py_plan_map}")

    # 5. Admin PowerShell scripts plan letters must match C#/Python catalog
    expected_letters = {letter for letter, _days in cs_plan_map.values() if letter}
    la_cli = TOOLS / "LicenseAdmin" / "license-admin.ps1"
    if la_cli.exists():
        cli_txt = la_cli.read_text(encoding="utf-8-sig")
        for m in re.finditer(r"\$plan\s+-notin\s+@\(([^)]+)\)", cli_txt, re.IGNORECASE):
            found = set(re.findall(r'["\']([A-Z]+)["\']', m.group(1)))
            if found != expected_letters:
                errors.append(f"[PROTOCOL-PARITY] {rel(la_cli)} plan allowlist {sorted(found)} != {sorted(expected_letters)}")
    la_gui = TOOLS / "LicenseAdmin" / "license-admin-gui.ps1"
    if la_gui.exists():
        gui_txt = la_gui.read_text(encoding="utf-8-sig")
        gui_letters = set(re.findall(r'\$cboPlan\.Items\.Add\(\s*"([A-Z]+)\s+', gui_txt))
        if gui_letters and gui_letters != expected_letters:
            errors.append(f"[PROTOCOL-PARITY] {rel(la_gui)} plan dropdown {sorted(gui_letters)} != {sorted(expected_letters)}")


def check_admin_ui_dynamic_plans(errors: list):
    """Web admin segmented plan selector must scale dynamically with plan count (no hardcoded 3-column grid)."""
    css = SERVER / "admin" / "app.css"
    js = SERVER / "admin" / "app.js"
    if css.exists():
        txt = css.read_text(encoding="utf-8-sig")
        if re.search(r"\.seg\s*\{[^}]*repeat\(\s*3\s*,", txt, re.DOTALL):
            errors.append(f"[ADMIN-UI] {rel(css)}: .seg hardcodes repeat(3, ...); use var(--seg-count)")
        if "--seg-count" not in txt or "--seg-index" not in txt:
            errors.append(f"[ADMIN-UI] {rel(css)}: .seg must use --seg-count and --seg-index custom properties")
    if js.exists():
        txt = js.read_text(encoding="utf-8-sig")
        if "--seg-count" not in txt or "--seg-index" not in txt:
            errors.append(f"[ADMIN-UI] {rel(js)}: renderPlans must set --seg-count and --seg-index")


def check_propcard_com_safety(errors: list):
    """PropCardCad.cs must not use 'dynamic' (IDispatch cache mismatch) or '.Item(0)' (FWKAUTO.DLL AV crash)."""
    p = SRC / "Modules" / "PropCard" / "PropCardCad.cs"
    if not p.exists():
        return
    stripped = strip_cs_comments_and_strings(p.read_text(encoding="utf-8-sig"))
    for idx, line in enumerate(stripped.splitlines(), 1):
        if re.search(r"\bdynamic\b", line):
            errors.append(f"[PROPCARD-COM] {rel(p)}:{idx}: forbidden 'dynamic' in PropCardCad (causes IDispatch cache corruption)")
        if re.search(r"\.Item\s*\(\s*0\s*\)", line):
            errors.append(f"[PROPCARD-COM] {rel(p)}:{idx}: forbidden '.Item(0)' in PropCardCad (causes FWKAUTO.DLL AV crash)")


def check_autohole_com_invariants(errors: list):
    """Enforce verified TianGong CAD COM invariants in src/Modules/AutoHole/."""
    ah_dir = SRC / "Modules" / "AutoHole"
    if not ah_dir.exists():
        return
    rules = [
        (r"foreach\s*\([^)]*\bin\s+[^)]*RefPlanes\b", "AUTOHOLE-REFPLANES", "never foreach RefPlanes (skips newly created planes; use Count + Item(i))"),
        (r"\.\s*AddSync\s*\(", "AUTOHOLE-ADDSYNC", "Holes.AddSync returns E_NOTSUPPORTED (0x80004021) in TianGong CAD"),
        (r"RefPlanes\s*\.\s*AddBy3Points\s*\(", "AUTOHOLE-ADD3PTS", "RefPlanes.AddBy3Points fails with DISP_E_TYPEMISMATCH"),
        (r"ScreenUpdating\s*=\s*false", "AUTOHOLE-SCREEN", "disabling ScreenUpdating during in-place edit causes CAD UI freeze"),
    ]
    for p in sorted(ah_dir.rglob("*.cs")):
        stripped = strip_cs_comments_and_strings(p.read_text(encoding="utf-8-sig"))
        for idx, line in enumerate(stripped.splitlines(), 1):
            for pattern, tag, msg in rules:
                if re.search(pattern, line):
                    errors.append(f"[{tag}] {rel(p)}:{idx}: {msg}")


def check_formatconvert_com_invariants(errors: list):
    """FormatConvert must never touch EdgeBarVisible or StatusBarVisible (concurrent theme XML crash)."""
    fc_dir = SRC / "Modules" / "FormatConvert"
    if not fc_dir.exists():
        return
    for p in sorted(fc_dir.rglob("*.cs")):
        stripped = strip_cs_comments_and_strings(p.read_text(encoding="utf-8-sig"))
        for idx, line in enumerate(stripped.splitlines(), 1):
            if re.search(r"\b(EdgeBarVisible|StatusBarVisible)\b", line):
                errors.append(f"[FC-THEME-CRASH] {rel(p)}:{idx}: never touch EdgeBarVisible/StatusBarVisible in FormatConvert")


def check_drawing_tolerance_invariant(errors: list):
    """Whenever UseStandardLimitAndFitTolerance = true is set, PrimaryToleranceSymbol must also be assigned nearby."""
    dr_dir = SRC / "Modules" / "Drawing"
    if not dr_dir.exists():
        return
    for p in sorted(dr_dir.rglob("*.cs")):
        stripped = strip_cs_comments_and_strings(p.read_text(encoding="utf-8-sig"))
        lines = stripped.splitlines()
        for idx, line in enumerate(lines):
            if re.search(r"UseStandardLimitAndFitTolerance\s*=\s*true", line):
                window = "\n".join(lines[max(0, idx - 5):min(len(lines), idx + 12)])
                if "PrimaryToleranceSymbol" not in window:
                    errors.append(
                        f"[DRAWING-TOL] {rel(p)}:{idx + 1}: UseStandardLimitAndFitTolerance=true without nearby PrimaryToleranceSymbol assignment"
                    )


def check_license_admin_ps1_safety(errors: list):
    """LicenseAdmin scripts must not mutate OutputEncoding, call Clear-Host, or launch LicenseAdmin.exe via Start-Process."""
    la_dir = TOOLS / "LicenseAdmin"
    if not la_dir.exists():
        return
    for p in sorted(la_dir.glob("*.ps1")):
        code = strip_ps_comments(p.read_text(encoding="utf-8-sig"))
        for idx, line in enumerate(code.splitlines(), 1):
            if re.search(r"\[Console\]::OutputEncoding\s*=", line, re.IGNORECASE):
                errors.append(f"[PS-CONHOST] {rel(p)}:{idx}: do not set [Console]::OutputEncoding (causes conhost black flicker)")
            if re.search(r"\bClear-Host\b", line, re.IGNORECASE):
                errors.append(f"[PS-CONHOST] {rel(p)}:{idx}: do not use Clear-Host in LicenseAdmin scripts")
            if re.search(r"\bStart-Process\b", line, re.IGNORECASE) and "notepad" not in line.lower():
                errors.append(f"[PS-STARTPROC] {rel(p)}:{idx}: do not use Start-Process for backend exe (crashes when NO_PROXY & no_proxy coexist)")


def check_winforms_begininvoke(errors: list):
    """WinForms BeginInvoke in Modules/License must guard IsHandleCreated, InvokeRequired, or catch InvalidOperationException."""
    for base in (SRC / "Modules", SRC / "License"):
        if not base.exists():
            continue
        for p in sorted(base.rglob("*.cs")):
            stripped = strip_cs_comments_and_strings(p.read_text(encoding="utf-8-sig"))
            lines = stripped.splitlines()
            for idx, line in enumerate(lines):
                if re.search(r"\bBeginInvoke\s*\(", line):
                    window = "\n".join(lines[max(0, idx - 8):min(len(lines), idx + 2)])
                    if not any(tok in window for tok in ("IsHandleCreated", "InvokeRequired", "try", "SafeBeginInvoke")):
                        errors.append(
                            f"[WINFORMS-HANDLE] {rel(p)}:{idx + 1}: BeginInvoke without IsHandleCreated/InvokeRequired/try guard"
                        )


def check_pure_tests_sync(errors: list):
    """Verify PureTests.csproj paths exist and pure non-WinForms *PureTests.cs are wired into both csproj and Program.cs."""
    csproj = TESTS / "pure" / "PureTests.csproj"
    prog = TESTS / "Program.cs"
    if not csproj.exists():
        errors.append("[PURE-SYNC] Missing DEV_0.7_授权/tests/pure/PureTests.csproj")
        return

    tree = ET.parse(str(csproj))
    cs_dir = csproj.parent
    includes = set()
    for elem in tree.iter():
        tag = elem.tag.split("}")[-1]
        if tag in ("Compile", "EmbeddedResource"):
            inc = elem.attrib.get("Include")
            cond = elem.attrib.get("Condition", "")
            if inc:
                resolved = (cs_dir / inc).resolve()
                if not resolved.exists() and "Exists(" not in cond:
                    errors.append(f"[PURE-SYNC] {rel(csproj)} references missing file: {inc}")
                includes.add(resolved.name)

    prog_txt = prog.read_text(encoding="utf-8-sig") if prog.exists() else ""
    pure_prog = TESTS / "pure" / "Program.cs"
    pure_prog_txt = pure_prog.read_text(encoding="utf-8-sig") if pure_prog.exists() else ""
    partial_autohole = {"AutoHolePureTests.cs", "AutoHoleScanPureTests.cs", "AutoHoleLinkPureTests.cs"}
    for tf in sorted(TESTS.glob("*PureTests.cs")):
        txt = tf.read_text(encoding="utf-8-sig")
        uses_ui_or_cad = bool(re.search(r"\b(System\.Windows\.Forms|SolidEdgeFramework|SolidEdgePart|SolidEdgeAssembly)\b", txt))
        if not uses_ui_or_cad and tf.name not in includes:
            errors.append(f"[PURE-SYNC] Pure test {rel(tf)} is not included in PureTests.csproj")
        stem = tf.stem
        if tf.name not in partial_autohole:
            if stem not in prog_txt:
                errors.append(f"[PURE-SYNC] Test file {rel(tf)} is not invoked from tests/Program.cs")
            if not uses_ui_or_cad and stem not in pure_prog_txt:
                errors.append(f"[PURE-SYNC] Pure test {rel(tf)} is not invoked from tests/pure/Program.cs")


def check_markdown_links(errors: list):
    """Verify no active markdown document has broken local relative links."""
    link_re = re.compile(r"\[[^\]]+\]\(([^)#]+)(?:#[^)]+)?\)")
    for p in sorted(ROOT.rglob("*.md")):
        if any(part in p.parts for part in (".git", "artifacts", "releases", "build", "archive")):
            continue
        txt = p.read_text(encoding="utf-8-sig")
        for idx, line in enumerate(txt.splitlines(), 1):
            for m in link_re.finditer(line):
                target = m.group(1).strip()
                if not target or target.startswith(("http://", "https://", "mailto:", "#")):
                    continue
                if not (p.parent / target).exists():
                    errors.append(f"[DOC-LINK] {rel(p)}:{idx}: broken relative link -> {target}")


def main() -> int:
    parser = argparse.ArgumentParser(description="Run TianGong CAD Suite repository invariant checks.")
    parser.add_argument("--check-docs", action="store_true", help="Also verify all local links in active markdown docs.")
    args = parser.parse_args()

    errors = []
    checks = [
        check_ps1_utf8_bom,
        check_version_file,
        check_build_rules,
        check_no_tracked_secrets,
        check_license_slots,
        check_license_protocol_parity,
        check_admin_ui_dynamic_plans,
        check_propcard_com_safety,
        check_autohole_com_invariants,
        check_formatconvert_com_invariants,
        check_drawing_tolerance_invariant,
        check_license_admin_ps1_safety,
        check_winforms_begininvoke,
        check_pure_tests_sync,
    ]
    if args.check_docs:
        checks.append(check_markdown_links)

    for fn in checks:
        fn(errors)

    if errors:
        print(f"REPO LINT FAILED ({len(errors)} issue(s)):")
        for err in errors:
            print("  " + err)
        return 1

    print(f"REPO LINT PASSED ({len(checks)} check groups, 0 issues)")
    return 0


if __name__ == "__main__":
    sys.exit(main())
