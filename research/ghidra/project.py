"""Sample identity and access to the local San9 Ghidra project."""

import csv
import hashlib
from contextlib import contextmanager
from pathlib import Path

import pyghidra

ROOT = Path(__file__).resolve().parent
REPO = ROOT.parents[1]
PROJECT = ROOT.parent / "analysis" / "ghidra"
MANIFEST = ROOT / "programs.tsv"
PROGRAMS = {}
if MANIFEST.is_file():
    with MANIFEST.open(encoding="utf-8", newline="") as f:
        PROGRAMS = {row["program"]: row for row in csv.DictReader(f, delimiter="\t")}


@contextmanager
def open_project(create=False):
    if not PROGRAMS:
        raise ValueError(f"{MANIFEST}: restore local research data first (see research/ghidra/README.md)")
    pyghidra.start()
    if create:
        PROJECT.mkdir(parents=True, exist_ok=True)
    with pyghidra.open_project(PROJECT, "San9", create=create) as project:
        yield project


def check_identity(program, name):
    row = PROGRAMS[name]
    if (str(program.getExecutableSHA256()).lower() != row["sha256"]
            or program.getImageBase().getOffset() != int(row["base"], 16)
            or str(program.getLanguageID()) != "x86:LE:32:default"):
        raise ValueError(f"{name}: unexpected program hash, image base or architecture")


def import_program(project, name, source):
    row = PROGRAMS[name]
    data = source.read_bytes()
    if len(data) != int(row["size"]) or hashlib.sha256(data).hexdigest() != row["sha256"]:
        raise ValueError(f"{source}: expected {row['sample']}")
    loader = pyghidra.program_loader().project(project).source(str(source.resolve())).name(name)
    with loader.load() as results:
        loaded = results.getPrimary()
        program = loaded.getDomainObject()
        check_identity(program, name)
        print(f"{name}: analyzing {row['sample']}", flush=True)
        pyghidra.analyze(program)
        loaded.save(pyghidra.task_monitor())


@contextmanager
def read_only(project, name):
    from ghidra.framework.model import DomainFile
    from java.lang import Object

    file = project.getProjectData().getFile("/" + name)
    if file is None:
        raise FileNotFoundError(f"{name}: run sync first")
    consumer = Object()
    program = file.getReadOnlyDomainObject(consumer, DomainFile.DEFAULT_VERSION, pyghidra.task_monitor())
    try:
        check_identity(program, name)
        yield program
    finally:
        program.release(consumer)
