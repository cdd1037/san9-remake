"""Import missing local samples, synchronize research notes or verify saved programs."""

import argparse
import csv
from dataclasses import dataclass
import json
from pathlib import Path
import re

import pyghidra

from project import PROGRAMS, REPO, ROOT, check_identity, import_program, open_project, read_only
from record_types import missing_types

BLOCK = re.compile(r"(?ms)^\[San9:(\w+|-)\]\n.*?^\[/San9\]$")


@dataclass(frozen=True)
class Note:
    offset: int
    kind: str
    name: str
    declaration: str
    comment: str

    def merge(self, current):
        matches = list(BLOCK.finditer(current))
        if len(matches) > 1 or current.count("[San9:") != len(matches) or current.count("[/San9]") != len(matches):
            raise ValueError(f"{self.offset:#x}: ambiguous research block")
        lines = [f"[San9:{self.name or '-'}]"]
        if self.kind == "entry":
            lines.append("旧库函数入口，Ghidra 边界待复核。")
        if self.declaration:
            lines.append(self.declaration)
        if self.comment:
            lines.append(self.comment)
        lines.append("[/San9]")
        block = "\n".join(lines)
        if matches:
            match = matches[0]
            return current[:match.start()] + block + current[match.end():], match[1]
        return (current + "\n" if current else "") + block, None


def load_notes(path):
    notes = {}
    with path.open(encoding="utf-8", newline="") as stream:
        rows = csv.reader(stream, delimiter="\t", quoting=csv.QUOTE_NONE)
        if next(rows) != ["address", "kind", "name", "declaration", "comment"]:
            raise ValueError(f"{path}: unexpected columns")
        for address, kind, name, declaration, comment in rows:
            offset = int(address, 16)
            if (offset in notes or kind not in ("function", "label", "entry")
                    or not re.fullmatch(r"[A-Za-z_]\w*|-", name)
                    or "[San9:" in comment or "[/San9]" in comment):
                raise ValueError(f"{path}:{rows.line_num}: invalid or duplicate note")
            notes[offset] = Note(offset, kind, "" if name == "-" else name,
                                 "" if declaration == "-" else declaration,
                                 "" if comment == "-" else comment.replace(r"\n", "\n"))
    return list(notes.values())


def ensure_function(program, address):
    from ghidra.app.cmd.disassemble import DisassembleCommand
    from ghidra.app.cmd.function import CreateFunctionCmd
    from ghidra.program.model.symbol import SourceType

    listing = program.getListing()
    if (program.getFunctionManager().getFunctionContaining(address)
            or listing.getDefinedDataContaining(address)
            or (listing.getInstructionContaining(address) and not listing.getInstructionAt(address))):
        raise ValueError(f"{address}: conflicting function or data, review boundaries")
    if not listing.getInstructionAt(address):
        DisassembleCommand(address, None, True).applyTo(program)
    cmd = CreateFunctionCmd(None, address, None, SourceType.ANALYSIS)
    if not listing.getInstructionAt(address) or not cmd.applyTo(program):
        raise ValueError(f"{address}: cannot create function ({cmd.getStatusMsg()})")


def sync_big5(program, write):
    from ghidra.program.model.data import CharsetSettingsDefinition, DataUtilities, StringDataType

    changes = []
    space = program.getAddressFactory().getDefaultAddressSpace()
    charset = CharsetSettingsDefinition.CHARSET
    with (ROOT / "tc-strings.tsv").open(encoding="utf-8", newline="") as stream:
        for row in csv.DictReader(stream, delimiter="\t"):
            if row["display"] != "cp950":
                continue
            address = space.getAddress(int(row["address"], 16))
            size = int(row["size"])
            item = program.getListing().getDefinedDataAt(address)
            if item and item.hasStringValue():
                if item.getLength() != size or charset.getCharset(item, "") != "x-windows-950":
                    raise ValueError(f"{address}: conflicting string")
                continue
            changes.append(str(address))
            if write:
                mode = DataUtilities.ClearDataMode.CLEAR_ALL_UNDEFINED_CONFLICT_DATA
                item = DataUtilities.createData(program, address, StringDataType(), size, False, mode)
                charset.setCharset(item, "x-windows-950")
    return changes


def reconcile(program, notes, definitions, write=False):
    from ghidra.program.model.listing import CommentType
    from ghidra.program.model.symbol import SourceType

    space = program.getAddressFactory().getDefaultAddressSpace()
    listing = program.getListing()
    functions = program.getFunctionManager()
    table = program.getSymbolTable()
    missing = missing_types(program, definitions)
    changes = [str(t.getName()) for t in missing]
    if write:
        for record in missing:
            program.getDataTypeManager().resolve(record, None)
    for note in notes:
        address = space.getAddress(note.offset)
        if not program.getMemory().contains(address):
            raise ValueError(f"{address}: outside program")
        need_function = note.kind == "function" and not functions.getFunctionAt(address)
        if write and need_function:
            ensure_function(program, address)
        kind = CommentType.PLATE if note.kind == "function" else CommentType.PRE
        current = str(listing.getComment(kind, address) or "")
        updated, previous = note.merge(current)
        symbol = table.getPrimarySymbol(address)
        name = str(symbol.getName()) if symbol else None
        rename = note.name and name != note.name
        if rename and symbol and symbol.getSource() == SourceType.USER_DEFINED and name != previous:
            raise ValueError(f"{address}: manual name {name} conflicts with {note.name}")
        if need_function or rename or updated != current:
            changes.append(str(address))
            if write:
                if rename:
                    if symbol and not symbol.isDynamic():
                        symbol.setName(note.name, SourceType.USER_DEFINED)
                    else:
                        table.createLabel(address, note.name, SourceType.USER_DEFINED).setPrimary()
                if updated != current:
                    listing.setComment(address, kind, updated)
    if str(program.getName()) == "San9PK.exe":
        changes.extend(sync_big5(program, write))
    return changes


def require_clean(name, changes):
    if changes:
        raise ValueError(f"{name}: {len(changes)} differences, first: {', '.join(changes[:10])}")


def manage(project, name, action, source_dir):
    sample = PROGRAMS[name]["sample"]
    directory = ROOT / "annotations"
    notes = load_notes(directory / f"{sample}.tsv")
    types_path = directory / f"{sample}.types.json"
    definitions = json.loads(types_path.read_text(encoding="utf-8")) if types_path.exists() else {}
    if action == "sync" and project.getProjectData().getFile("/" + name) is None:
        import_program(project, name, source_dir / name)
    with read_only(project, name) as program:
        changes = reconcile(program, notes, definitions)
    if action == "plan":
        print(f"{name}: {len(changes)} changes")
        print(*changes, sep="\n")
        return
    if changes and action == "sync":
        with pyghidra.program_context(project, "/" + name) as program:
            check_identity(program, name)
            with pyghidra.transaction(program, "Sync San9 research"):
                reconcile(program, notes, definitions, write=True)
                require_clean(name, reconcile(program, notes, definitions))
            program.save("Sync San9 research", pyghidra.task_monitor())
        with read_only(project, name) as program:
            require_clean(name, reconcile(program, notes, definitions))
    else:
        require_clean(name, changes)
    pending = sum(n.kind == "entry" for n in notes)
    print(f"{name}: verified {len(notes)} notes ({pending} unresolved entries), "
          f"{len(definitions)} types, {len(changes)} changes", flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", choices=("plan", "sync", "verify"))
    parser.add_argument("--program", choices=PROGRAMS)
    parser.add_argument("--source-dir", type=Path, default=REPO / "private/game-files")
    args = parser.parse_args()
    with open_project(create=args.action == "sync") as project:
        for name in [args.program] if args.program else PROGRAMS:
            manage(project, name, args.action, args.source_dir)


if __name__ == "__main__":
    main()
