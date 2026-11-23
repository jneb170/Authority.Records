#!/usr/bin/env python3
"""Extract the NCIC code tables Authority.Records imports from the NIEM ncic.xsd code list.

The FBI publishes NCIC code values through NIEM (the National Information Exchange Model).
NIEM 6.0 ships them as xsd/codes/ncic.xsd in https://github.com/niemopen/niem-model
(Creative Commons Attribution 4.0). This script reads that file and writes one tab-separated
file per picklist type into Modules.Records.Application/Picklists/Ncic/Data, which
the application embeds and the "Load NCIC codes" action on the picklist page imports.

Usage (from the repository root):

    git clone --depth 1 --branch 6.0-ps02 https://github.com/niemopen/niem-model /tmp/niem-model
    python3 -I scripts/ncic-codes/extract_niem_ncic.py /tmp/niem-model/xsd/codes/ncic.xsd \
        --release "NIEM 6.0 (niemopen/niem-model 6.0-ps02, commit d6e74ac, 2025-04-29)"

Then update NcicCodeTables.SourceRelease in the application to the same text and run the tests.

Changes made to the published text, so the tables can be stored as picklist items:
- Labels: runs of whitespace collapse to one space; NIEM's "%" separator (between a maker's
  name and its city, or a code and its usage note) becomes " - "; labels longer than 200
  characters (the picklist label limit) are cut at a word boundary and end in "...".
- Values that are not 1 to 7 upper-case letters or digits are skipped and listed in the
  output, except for the corrections below.
- Corrections: the gun type combination list publishes "PISTOL, AUTOMATIC" under the value
  "--". NCIC gun type codes are character 1 (weapon type, P = pistol) followed by character 2
  (description, A = automatic action), both published in the same file, so it is written as PA.
"""

import argparse
import re
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

XS = "{http://www.w3.org/2001/XMLSchema}"

# (picklist type, NIEM simple type, NCIC field, title). Keep in step with NcicCodeTables.cs.
TABLES = [
    ("Sex", "SEXCodeSimpleType", "SEX", "Sex"),
    ("Race", "RACECodeSimpleType", "RAC", "Race"),
    ("Ethnicity", "ETNCodeSimpleType", "ETN", "Ethnicity"),
    ("HairColor", "HAIRCodeSimpleType", "HAI", "Hair colour"),
    ("EyeColor", "EYECodeSimpleType", "EYE", "Eye colour"),
    ("SkinTone", "SKINCodeSimpleType", "SKN", "Skin tone"),
    ("VehicleColor", "VCOCodeSimpleType", "VCO", "Vehicle colour"),
    ("VehicleMake", "VMACodeSimpleType", "VMA", "Vehicle make and brand name"),
    ("VehicleStyle", "VSTCodeSimpleType", "VST", "Vehicle style"),
    ("PlateType", "LITCodeSimpleType", "LIT", "Licence plate type"),
    ("GunType", "GTYP3CodeSimpleType", "TYP", "Gun type"),
    ("GunMake", "MAKCodeSimpleType", "MAK", "Gun make"),
    ("ArticleType", "TYPCodeSimpleType", "TYP", "Article type"),
]

CORRECTIONS = {
    ("GTYP3CodeSimpleType", "--", "PISTOL, AUTOMATIC"): "PA",
}

VALID_VALUE = re.compile(r"^[A-Z0-9]{1,7}$")
MAX_LABEL = 200


def clean_label(text: str) -> str:
    label = re.sub(r"\s*%\s*", " - ", text or "")
    label = re.sub(r"\s+", " ", label).strip()
    if len(label) > MAX_LABEL:
        cut = label[: MAX_LABEL - 3]
        if " " in cut:
            cut = cut[: cut.rindex(" ")]
        label = cut.rstrip(" ,;-") + "..."
    return label


def read_types(path: Path) -> dict:
    root = ET.parse(path).getroot()
    types = {}
    for simple in root.iter(XS + "simpleType"):
        name = simple.get("name")
        if not name:
            continue
        codes = []
        for enum in simple.iter(XS + "enumeration"):
            doc = enum.find(f"{XS}annotation/{XS}documentation")
            codes.append((enum.get("value") or "", doc.text if doc is not None and doc.text else ""))
        types[name] = codes
    return types


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("xsd", type=Path, help="Path to NIEM xsd/codes/ncic.xsd")
    parser.add_argument("--release", required=True, help="Source release text written into each file header")
    parser.add_argument(
        "--out",
        type=Path,
        default=Path(__file__).resolve().parents[2] / "Modules.Records.Application/Picklists/Ncic/Data",
    )
    args = parser.parse_args()

    types = read_types(args.xsd)
    args.out.mkdir(parents=True, exist_ok=True)

    for picklist_type, niem_type, field, title in TABLES:
        if niem_type not in types:
            print(f"error: {niem_type} is not in {args.xsd}", file=sys.stderr)
            return 1

        rows, seen, skipped = [], set(), []
        for raw_value, raw_label in types[niem_type]:
            label = clean_label(raw_label)
            value = CORRECTIONS.get((niem_type, raw_value, label), raw_value.strip())
            if not VALID_VALUE.match(value) or not label:
                skipped.append(f"{raw_value!r} {label!r}")
                continue
            if value in seen:
                skipped.append(f"{raw_value!r} duplicate")
                continue
            seen.add(value)
            rows.append((value, label))

        lines = [
            f"# NCIC {field} ({title}) codes, from the NIEM NCIC code list ({niem_type}).",
            f"# Source: {args.release}. Licensed CC BY 4.0; see THIRD-PARTY-NOTICES.md.",
            "# Generated by scripts/ncic-codes/extract_niem_ncic.py. Do not edit by hand.",
            "value\tlabel",
        ]
        lines += [f"{v}\t{l}" for v, l in rows]
        (args.out / f"{picklist_type}.tsv").write_text("\n".join(lines) + "\n", encoding="utf-8")

        note = f"; skipped {len(skipped)}: {', '.join(skipped)}" if skipped else ""
        print(f"{picklist_type}: {len(rows)} codes{note}")

    return 0


if __name__ == "__main__":
    sys.exit(main())
