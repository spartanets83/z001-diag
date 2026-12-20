#!/usr/bin/env python3
"""Builds data/dtc/zeekr-2023.yaml from the Zeekr 001 2021-2023 DTC table (tools/data/zeekr001-2023-dtc.csv).

The table lists 4 601 codes of 45 modules: module, code with failure type (7 characters), English title that
ends with the SAE J2012 failure type wording. One row per module and code (5 characters) is written; its title
has the failure type wording removed, because the app shows the failure type from ftb.yaml.

Use on a 2024 car (zeekr001-2024): the car's own code lists (tools/data/zeekr001-2024-codes.json, trips 1-3)
are compared module by module with the table.
- A module whose 2024 list is at least 90 % in the 2023 table (at least 5 codes) keeps the same table:
  every row of it applies.
- The code numbers outside U2F00-U2FFF are shared by all modules: in the table 404 of 464 codes that several
  modules use have the same title, the rest are synonyms (Body CAN = Vehicle Communication Bus B). Such rows apply
  to any module, also to a 2024 module whose software changed; "ANY:<code>" rows hold them for modules that
  do not list the code themselves.
- U2F00-U2FFF is each module's own range (U2F13: seat supply at CEM, SD card full at DVR): on 2024 only for a
  module with the same table.

Usage: build-zeekr-2023-dtc.py <repo root> [--titles out.tsv]"""
import collections, csv, json, re, sys
from pathlib import Path

ROOT = Path(sys.argv[1])
TOOLS = ROOT / "tools" / "data"
PROFILES_ALL = ["zeekr001-2021", "zeekr001-2024"]
SOURCE = "zeekr001-2023-table"

CATS = ["General Failure Information", "Failure Information", "General Electrical Failures", "General Electrical Failure",
        "Electrical Failures", "General Signal Failures", "General Signal Failure", "Signal Failures",
        "FM (Frequency Modulated)/PWM (Pulse Width Modulated) Failures", "System Internal Failures", "Internal Failures",
        "System Programming Failures", "Programming Failures", "Algorithm-Based Failures", "Algorithm Based Failures",
        "Mechanical Failures", "Bus Signal/Message Failures", "Component Failures"]
# Failure type wording of the table where it differs from ftb.yaml (SAE J2012-DA titles).
EXTRA = {
    "01": ["General Electrical Failure"], "02": ["General Signal Failure"], "03": ["FM/PWM Failures"],
    "04": ["System Internal Failures"], "05": ["System Programming Failures"],
    "06": ["Algorithm Based Failures", "Algorithm-Based Failures"], "07": ["Mechanical Failures"],
    "08": ["Bus Signal/Message Failures"], "09": ["Component Failures"], "0A": ["General Electrical Failures"],
    "14": ["Circuit short to ground or open load", "Circuit short to ground or Open Load"],
    "2A": ["Signal Stuck In Range"], "35": ["Signal high time > maximum"], "41": ["General checksum failure"],
    "47": ["Watchdog/safety μC failure"], "57": ["Invalid / Incompatible Software Component"],
    "56": ["Invalid / incompatible configuration"], "7C": ["Slow Response"],
    "9A": ["Component or System Operating Conditions"], "99": ["Exceeded Learning Limit"], "9C": ["Low/Insufficient Flow"],
    "9E": ["Stuck On"], "9F": ["Stuck Off"], "A1": ["System Voltage"], "A2": ["System Voltage Low"],
    "A3": ["System Voltage High"], "91": ["Parametric"], "21": ["Signal amplitude < minimum"],
    "22": ["Signal amplitude > maximum"], "28": ["Signal bias level out of range/zero adjustment failure"],
    "2F": ["Signal erratic"], "8F": ["Erratic"], "82": ["Alive/sequence counter incorrect/not updated"],
    "83": ["Value of signal protection calculation incorrect"], "89": ["Data Transfer Failure"],
    "4A": ["Incorrect component installed"], "4B": ["Over temperature"],
    "97": ["Component or system operation obstructed or blocked"], "98": ["Component or system over temperature"],
}
# Titles the table spells in two ways for one code, or with a failure type left inside.
TITLE = {
    ("ADCU", "U2F43"): "External Watchdog Failures",
    ("BBM", "C05C2"): "Brake Booster Motor \"A\"",
    ("CDD", "P0D33"): "DC/DC Converter Current High",
    ("CEM", "B11DB"): "Battery Monitoring Module \"A\"",
    ("CEM", "U0037"): "Body CAN",
    ("CEM", "U1324"): "Adjustable Steering Wheel Module (ASWM)",
    ("CEM", "U1359"): "Interior Motion Sensor (IMS)",
    ("CEM", "U2F05"): "Popout Tailgate Window Control (SMART)",
    ("CEM", "U2FF2"): "Spare AI#5 Sensor Supply",
    ("DHU1201", "U1337"): "Head Up Display (HUD)",
    ("ECM_EV", "P0C32"): "Hybrid/EV Battery Cooling System \"A\" Performance",
    ("ECM_EV", "U1320"): "Active Grill Shutter Module (AGM)",
    ("ECM_EV", "U133A"): "High Voltage Coolant Heater (HVCH)",
    ("IEM", "P3007"): "Electric Motor Angle Offset",
    ("MGM", "P3007"): "Electric Motor Angle Offset",
    ("SUM2", "C1124"): "Position Sensor(s), Wheel Suspension",
    ("VDDM", "U0168"): "Lost Communication With Active Safety Domain Master (ASDM)",
    ("VDDM", "U2778"): "Corrupted Data Received in EpbActvnReqSts",
    ("VDDM", "U2C8A"): "Invalid Data Received in StandStillReqForCmftToBrk",
    ("WAM", "U2F30"): "ECU Supply Voltage for EHW Too High",
}
# One title for a code that several modules name differently (all are synonyms).
GLOBAL = {
    "U0028": "Vehicle Communication Bus A (Chassis CAN)",
    "U0037": "Vehicle Communication Bus B (Body CAN)",
    "U0064": "Vehicle Communication Bus E (Propulsion CAN)",
    "U1002": "Data Integrity Fault in NVM",
    "U3003": "Supply Voltage",
    "P0602": "Control Module Programming Error",
    "B1206": "Crash Occurred",
    "U2C77": "Invalid Data Received in Driver Belt Status Signal",
    "U2C8A": "Invalid Data Received in StandStillReqForCmftToBrk",
    "U2778": "Corrupted Data Received in EpbActvnReqSts",
    "U2D5A": "Corrupted Data Received in VehModMngtGlbSafe1",
    "U2D9B": "Corrupted Data Received in WhlSpdCircumlFrnt",
    "B11DB": "Battery Monitoring Module \"A\"",
    "C05C2": "Brake Booster Motor \"A\"",
    "P0C32": "Hybrid/EV Battery Cooling System \"A\" Performance",
    "U1324": "Steering Wheel Module (SWM)",
    "U1359": "Interior Motion Sensor (IMS)",
    "U2718": "Corrupted Data Received in VehMtnSt",
    "U272E": "Corrupted Data Received in VehSpdLgt",
    "U2D42": "Corrupted Data Received in ADataRawSafe",
    "C1124": "Position Sensor(s), Wheel Suspension",
    "C1A03": "Position Sensor, Wheel Suspension, Front Left",
    "C1A04": "Position Sensor, Wheel Suspension, Front Right",
    "C1A05": "Position Sensor, Wheel Suspension, Rear Left",
    "C1A06": "Position Sensor, Wheel Suspension, Rear Right",
    "P3007": "Electric Motor Angle Offset",
    "U0168": "Lost Communication With Active Safety Domain Master (ASDM)",
}
FIX = {  # spelling of the source, kept in the original English (Original) only when the meaning is unchanged
    "Recieved": "Received", "recieved": "received", "Talgate": "Tailgate", "talgate": "tailgate", "Fornt": "Front",
    "Pairring": "Pairing", "pairring": "pairing", "Occured": "Occurred", "occured": "occurred", "to low": "too low",
    "To Low": "Too Low", "Arround": "Around", "arround": "around",
}


def ftb_names():
    cur, out = None, {}
    for line in (ROOT / "data/dtc/ftb.yaml").read_text(encoding="utf-8").splitlines():
        m = re.match(r'^- id: "code-([0-9A-F]{2})"', line)
        if m: cur = m.group(1); continue
        m = re.match(r'^  en: "(.*)"', line)
        if m and cur: out[cur] = m.group(1); cur = None
    return out


NAMES = ftb_names()
ALLSUBS = sorted(set(NAMES.values()) | {x for v in EXTRA.values() for x in v}, key=len, reverse=True)
CATS_SORTED = sorted(CATS, key=len, reverse=True)


def strip(desc, ftb):
    """Removes the failure type wording (category, then sub type) from the end of a title."""
    s = re.sub(r"\s+", " ", desc.strip())
    own = sorted(set(EXTRA.get(ftb, [])) | ({NAMES[ftb]} if ftb in NAMES else set()), key=len, reverse=True)
    for _ in range(8):
        low = s.lower()
        hit = next((c + " " + sub for c in CATS_SORTED for sub in ALLSUBS if low.endswith(" " + (c + " " + sub).lower())), None)
        hit = hit or next((c for c in CATS_SORTED if low.endswith(" " + c.lower())), None)
        if hit is None and own:
            hit = next((sub for sub in own if low.endswith(" " + sub.lower()) and len(s) > len(sub) + 3), None)
            own = []
        if hit is None: break
        s = s[:-len(hit)].rstrip()
    return s.strip(" -,")


def tidy(title):
    for a, b in FIX.items(): title = title.replace(a, b)
    return re.sub(r"\s+", " ", title).strip()


def family(module):
    m = re.match(r"(PSCM\d{4})_", module)
    return m.group(1) if m else module


def catalog():
    acr, out = None, {}
    for line in (ROOT / "data/modules/zeekr001.yaml").read_text(encoding="utf-8").splitlines():
        m = re.match(r'^- acronym: "(.*)"', line)
        if m: acr = m.group(1)
        m = re.match(r'^  id: "(.*)"', line)
        if m: out.setdefault(m.group(1), None); last = m.group(1)
        m = re.match(r'^  address: "(0x[0-9A-F]+)"', line)
        if m: out[acr] = m.group(1)
    return out


def norm(t):
    return re.sub(r"\s+", " ", re.sub(r"[()\"'/-]", " ", t.lower())).strip()


def main():
    rows = list(csv.reader((TOOLS / "zeekr001-2023-dtc.csv").open(encoding="utf-8-sig")))
    assert rows[0] == ["блок", "ошибка", "описание"], rows[0]
    rows = rows[1:]
    groups = collections.defaultdict(lambda: {"titles": collections.Counter(), "ftb": set(), "modules": set()})
    for module, code, desc in rows:
        assert re.fullmatch(r"[PCBU][0-3][0-9A-F]{3}[0-9A-F]{2}", code), code
        g = groups[(family(module), code[:5])]
        g["titles"][tidy(strip(desc, code[5:]))] += 1
        g["ftb"].add(code[5:])
        g["modules"].add(module)
    addresses = catalog()
    missing = {f for f, _ in groups} - set(addresses)
    assert not missing, missing
    evidence = json.loads((TOOLS / "zeekr001-2024-codes.json").read_text(encoding="utf-8"))["modules"]
    table = collections.defaultdict(set)
    for module, code, _ in rows: table[family(module)].add(code)
    same = {}
    for f, codes in table.items():
        seen = set(evidence.get(addresses.get(f) or "", []))
        both = len(seen & codes)
        same[f] = len(seen) >= 5 and both >= 0.9 * len(seen)
    out = []
    by_code = collections.defaultdict(list)
    for (f, code), g in sorted(groups.items()):
        title = TITLE.get((f, code)) or sorted(g["titles"].items(), key=lambda kv: (-kv[1], -len(kv[0])))[0][0]
        own = code.startswith("U2F")
        profiles = PROFILES_ALL if (not own or same[f]) else PROFILES_ALL[:1]
        out.append({"id": f"{f}:{code}", "module": f, "code": code, "en": title, "ftb": sorted(g["ftb"]),
                    "profiles": profiles})
        if not own: by_code[code].append(title)
    for code, titles in sorted(by_code.items()):
        variants = collections.Counter(titles)
        title = GLOBAL.get(code)
        if title is None:
            assert len({norm(t) for t in variants}) == 1, (code, variants)
            title = variants.most_common(1)[0][0]
        out.append({"id": f"ANY:{code}", "module": "ANY", "code": code, "en": title, "profiles": PROFILES_ALL})
    if "--titles" in sys.argv:
        Path(sys.argv[sys.argv.index("--titles") + 1]).write_text(
            "\n".join(sorted({r["en"] for r in out})) + "\n", encoding="utf-8")
        return
    ru = {}
    for line in (TOOLS / "zeekr001-2023-ru.tsv").read_text(encoding="utf-8").splitlines():
        if not line or line.startswith("#"): continue
        en, text = line.split("\t")
        ru[en] = text
    lacking = sorted({r["en"] for r in out} - set(ru))
    assert not lacking, f"{len(lacking)} titles without Russian: {lacking[:5]}"
    stats = collections.Counter()
    with (ROOT / "data/dtc/zeekr-2023.yaml").open("w", encoding="utf-8") as f:
        f.write("# Built by tools/build-zeekr-2023-dtc.py from the Zeekr 001 2021-2023 DTC table (stage 7).\n")
        f.write("# Same-table modules on the 2024 car: " + ", ".join(sorted(k for k, v in same.items() if v)) + "\n")
        for r in out:
            r["ru"] = ru[r["en"]]
            r["source"] = SOURCE
            r["status"] = "verified"
            stats["module" if r["module"] != "ANY" else "any"] += 1
            stats["2024"] += "zeekr001-2024" in r["profiles"]
            f.write(f"- id: {json.dumps(r['id'])}\n")
            for k in ("module", "code", "en", "ru", "ftb", "profiles", "source", "status"):
                if k in r: f.write(f"  {k}: {json.dumps(r[k], ensure_ascii=False)}\n")
    print(len(rows), "codes,", dict(stats), "same table:", sorted(k for k, v in same.items() if v))


main()
