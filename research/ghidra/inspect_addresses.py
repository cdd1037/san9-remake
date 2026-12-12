"""Query comments, references, instructions or decompiled functions by virtual address."""

import argparse

import pyghidra

from project import PROGRAMS, open_project, read_only


def inspect(program, options):
    from ghidra.app.decompiler import DecompInterface
    from ghidra.program.model.listing import CommentType

    space = program.getAddressFactory().getDefaultAddressSpace()
    listing = program.getListing()
    references = program.getReferenceManager()
    decompiler = DecompInterface()
    try:
        if not options.disassembly and not decompiler.openProgram(program):
            raise RuntimeError(str(decompiler.getLastMessage()))
        for offset in options.addresses:
            address = space.getAddress(offset)
            if not program.getMemory().contains(address):
                raise ValueError(f"{address}: outside {program.getName()}")
            function = program.getFunctionManager().getFunctionContaining(address)
            entry = function.getEntryPoint() if function else address
            print(f"\n{program.getName()} @ {address}")
            for location in dict.fromkeys((address, entry)):
                symbol = program.getSymbolTable().getPrimarySymbol(location)
                if symbol:
                    print(f"{location} {symbol.getName()}")
                for kind in CommentType.values():
                    comment = listing.getComment(kind, location)
                    if comment:
                        print(f"{location} {kind}: {comment}")
                for ref in references.getReferencesTo(location):
                    print(f"{ref.getFromAddress()} -> {location} [{ref.getReferenceType()}]")
            for ref in references.getReferencesFrom(address):
                print(f"{address} -> {ref.getToAddress()} [{ref.getReferenceType()}]")
            if options.disassembly:
                if function:
                    for instruction in listing.getInstructions(function.getBody(), True):
                        print(f"{instruction.getAddress()} {instruction}")
                elif instruction := listing.getInstructionContaining(address):
                    print(f"{instruction.getAddress()} {instruction}")
            elif function:
                result = decompiler.decompileFunction(function, 30, pyghidra.task_monitor())
                if not result.decompileCompleted():
                    raise RuntimeError(str(result.getErrorMessage()))
                print(result.getDecompiledFunction().getC())
    finally:
        decompiler.dispose()


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--program", choices=PROGRAMS, default="San9PK.exe")
    parser.add_argument("addresses", nargs="+", type=lambda text: int(text, 16))
    parser.add_argument("--disassembly", action="store_true")
    args = parser.parse_args()
    with open_project() as project, read_only(project, args.program) as program:
        inspect(program, args)
