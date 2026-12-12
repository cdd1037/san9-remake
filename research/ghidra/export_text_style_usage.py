"""Inventory direct TC-101 text-style calls with temporary ABI hints from RE-0167."""

import argparse
import json
from pathlib import Path
import struct

import pyghidra

from export_text_evidence import read_bytes
from project import REPO, open_project, read_only

# Channel, argument index (including implicit this), stack argument count.
TARGETS = {
    0x5BA1D0: ("foreground", 1, 1), 0x5BA2B0: ("shadow", 1, 1),
    0x5BA350: ("outline", 1, 1), 0x5BA3F0: ("palette", 1, 1),
    0x427F90: ("button-outline-table", 1, 1), 0x427E50: ("button-foreground", 2, 4),
    0x427770: ("text-layout", 4, 6), 0x427E20: ("button-layout", 4, 6),
    0x58C130: ("foreground-wrapper", 1, 1), 0x411510: ("escape-normalization", 1, 2),
    0x411640: ("style-lookup", 0, 1), 0x427F60: ("button-foreground-table", 1, 1),
    0x427F80: ("button-shadow-table", 1, 1), 0x427E80: ("button-foreground-table-five", 1, 1),
    0x427EC0: ("button-shadow-table-five", 1, 1), 0x427F10: ("button-outline-table-five", 1, 1),
    0x427FC0: ("button-shadow", 1, 1), 0x427FE0: ("button-outline", 1, 1),
}
CDECL = {0x411510, 0x411640}


def observe(program, caller, call, target):
    channel, index, _ = TARGETS[target]
    args = list(call.getInputs())[1:]
    row = dict(address=hex(call.getSeqnum().getTarget().getOffset()), target=hex(target), channel=channel,
               function=hex(caller.getEntryPoint().getOffset()), functionName=str(caller.getName()),
               receiver=str(args[0]) if args and target not in CDECL else None,
               arguments=list(map(str, args)), status="dynamic-or-context-dependent")
    if index >= len(args) or not args[index].isConstant():
        return row
    value = args[index].getOffset()
    if "-table" not in channel:
        row.update(value=value, status="constant-channel-observation")
    else:
        count = 5 if channel.endswith("-five") else 8
        address = program.getAddressFactory().getDefaultAddressSpace().getAddress(value)
        block = program.getMemory().getBlock(address)
        if block and block.isInitialized() and block.contains(address.add(count * 4 - 1)):
            raw = read_bytes(program, address, count * 4)
            values = struct.unpack(f"<{count}I", raw)
            if count == 5:
                values = [values[i] for i in (0, 1, 2, 2, 3, 4, 3, 4)]
            row.update(tableAddress=hex(value), rawHex=raw.hex(), values=values, status="static-state-table")
    return row


def collect(program):
    from ghidra.app.decompiler import DecompInterface
    from ghidra.program.model.data import DWordDataType
    from ghidra.program.model.listing import Function, ParameterImpl
    from ghidra.program.model.pcode import PcodeOp
    from ghidra.program.model.symbol import SourceType

    space = program.getAddressFactory().getDefaultAddressSpace()
    manager = program.getFunctionManager()
    sites, rows, errors = [], [], []
    callers = {}
    for target, (channel, _, count) in TARGETS.items():
        address = space.getAddress(target)
        function = manager.getFunctionAt(address)
        if function:
            function.setCallingConvention("__cdecl" if target in CDECL else "__thiscall")
            params = [ParameterImpl(f"arg{i}", DWordDataType(), program) for i in range(count)]
            function.replaceParameters(Function.FunctionUpdateType.DYNAMIC_STORAGE_ALL_PARAMS,
                                       True, SourceType.ANALYSIS, *params)
        else:
            errors.append(dict(function=hex(target), reason="No distinct function at target"))
        for ref in program.getReferenceManager().getReferencesTo(address):
            if not ref.getReferenceType().isCall():
                continue
            origin = ref.getFromAddress()
            caller = manager.getFunctionContaining(origin)
            entry = caller.getEntryPoint().getOffset() if caller else None
            if caller:
                callers[entry] = caller
            sites.append(dict(address=hex(origin.getOffset()), target=hex(target), channel=channel,
                              function=hex(entry) if caller else None))

    decompiler = DecompInterface()
    try:
        if not decompiler.openProgram(program):
            raise RuntimeError(str(decompiler.getLastMessage()))
        for entry, caller in sorted(callers.items()):
            result = decompiler.decompileFunction(caller, 30, pyghidra.task_monitor())
            if not result.decompileCompleted():
                errors.append(dict(function=hex(entry), reason=str(result.getErrorMessage())))
                continue
            for op in result.getHighFunction().getPcodeOps():
                if op.getOpcode() == PcodeOp.CALL:
                    target = op.getInput(0).getOffset()
                    if target in TARGETS:
                        rows.append(observe(program, caller, op, target))
    finally:
        decompiler.dispose()
    found = {(r["address"], r["target"]) for r in rows}
    return dict(sha256=str(program.getExecutableSHA256()), targets={hex(k): v[0] for k, v in TARGETS.items()},
                directCallSites=sites, observations=rows, errors=errors,
                unmatchedSites=[s for s in sites if (s["address"], s["target"]) not in found],
                boundary="Ghidra direct calls only. Individual channels do not establish complete styles.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, default=REPO / "local/generated/research/text-styles/usage.json")
    output = parser.parse_args().output
    with open_project() as project, read_only(project, "San9PK.exe") as program:
        transaction = program.startTransaction("Temporary text style argument layout")
        try:
            report = collect(program)
        finally:
            program.endTransaction(transaction, False)
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_text(json.dumps(report, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print({key: len(report[key]) for key in ("directCallSites", "observations", "unmatchedSites", "errors")})
