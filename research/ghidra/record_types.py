"""Build explicitly sized TC-101 records under /San9, including self references."""

import re


def build_types(program, definitions):
    from ghidra.program.model import data

    manager = program.getDataTypeManager()
    category = data.CategoryPath("/San9")
    types = {}
    for name, spec in definitions.items():
        factory = data.EnumDataType if "values" in spec else data.StructureDataType
        types[name] = factory(category, name, spec["size"], manager)

    primitives = {
        "int": data.IntegerDataType, "unsigned int": data.UnsignedIntegerDataType,
        "__int16": data.ShortDataType, "unsigned __int16": data.UnsignedShortDataType,
        "unsigned __int8": data.UnsignedCharDataType, "char": data.CharDataType,
        "void": data.VoidDataType, "LONG": data.LongDataType, "LPARAM": data.LongDataType,
        "DWORD": data.DWordDataType, "UINT": data.UnsignedIntegerDataType,
        "WPARAM": data.UnsignedIntegerDataType, "HWND": data.PointerDataType,
    }

    def resolve(text):
        if match := re.fullmatch(r"(.+)\[(\d+)\]", text):
            element = resolve(match[1])
            return data.ArrayDataType(element, int(match[2]), element.getLength(), manager)
        if text.endswith("*"):
            return data.PointerDataType(resolve(text[:-1].strip()), 4, manager)
        key = text.removeprefix("const ").removeprefix("struct ")
        return types[key] if key in types else primitives[key]().clone(manager)

    for name, spec in definitions.items():
        record = types[name]
        for key, value in spec.get("values", {}).items():
            record.add(key, value)
        for field, (offset, declaration, *comment) in spec.get("fields", {}).items():
            member = resolve(declaration)
            record.replaceAtOffset(offset, member, member.getLength(), field, comment[0] if comment else None)
        if record.getLength() != spec["size"] or (
            "fields" in spec and len(record.getDefinedComponents()) != len(spec["fields"])
        ):
            raise ValueError(f"Invalid field layout: {name}")
    return types


def missing_types(program, definitions):
    manager = program.getDataTypeManager()
    missing = []
    for name, expected in build_types(program, definitions).items():
        saved = manager.getDataType("/San9/" + name)
        if saved is None:
            missing.append(expected)
        elif not saved.isEquivalent(expected):
            raise ValueError(f"Conflicting type: /San9/{name}")
    return missing
