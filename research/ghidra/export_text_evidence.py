"""Read TC-101 string bytes and current references. San9.Tools owns text conversion."""

import argparse
import csv
import json
from pathlib import Path

import jpype

from project import REPO, ROOT, open_project, read_only

NON_MESSAGES = {
    0x61C258: ("style-control-fragment", "Control sequence consumed by emit_text_escape_sequence."),
    0x620008: ("catalog-row-template", "Padding template for format_catalog_row_text."),
}


def read_bytes(program, address, size):
    buffer = jpype.JArray(jpype.JByte)(size)
    if program.getMemory().getBytes(address, buffer) != size:
        raise ValueError(f"{address}: short read")
    return bytes(buffer)


def export(program, output):
    space = program.getAddressFactory().getDefaultAddressSpace()
    rows = []
    with (ROOT / "tc-strings.tsv").open(encoding="utf-8", newline="") as stream:
        for row in csv.DictReader(stream, delimiter="\t"):
            offset = int(row["address"], 16)
            address = space.getAddress(offset)
            raw = read_bytes(program, address, int(row["size"])).split(b"\0", 1)[0]
            refs = []
            for ref in program.getReferenceManager().getReferencesTo(address):
                origin = ref.getFromAddress()
                function = program.getFunctionManager().getFunctionContaining(origin)
                refs.append(dict(address=hex(origin.getOffset()), function=str(function.getName()) if function else ""))
            usage, boundary = NON_MESSAGES.get(offset, ("message-candidate", "C-string locator only. UI usage unknown."))
            rows.append(dict(address=hex(offset), rawHex=raw.hex(), references=refs, usage=usage, boundary=boundary))
    report = dict(sha256=str(program.getExecutableSHA256()), strings=rows)
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_text(json.dumps(report, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(f"{len(rows)} strings -> {output}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, default=REPO / "local/generated/research/unified-text/exe-evidence.json")
    args = parser.parse_args()
    with open_project() as project, read_only(project, "San9PK.exe") as program:
        export(program, args.output)
