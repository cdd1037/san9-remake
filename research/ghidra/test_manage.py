"""Offline checks for editable research sources. No project lock or JVM needed."""

import csv
from pathlib import Path
import tempfile
import unittest

from manage import Note, load_notes
from project import MANIFEST, PROGRAMS, ROOT


class ResearchNotesTests(unittest.TestCase):
    def test_rename_preserves_unmanaged_text(self):
        old = Note(1, "function", "before", "", "existing")
        new = Note(1, "function", "after", "int", "两行\n说明")
        first, _ = old.merge("manual")
        merged, previous = new.merge(first + "\nkeep this")
        self.assertEqual(previous, "before")
        self.assertTrue(merged.startswith("manual\n"))
        self.assertTrue(merged.endswith("\nkeep this"))
        self.assertIn("两行\n说明", merged)
        self.assertEqual(new.merge(merged), (merged, "after"))

    def test_incomplete_or_multiple_blocks_fail_closed(self):
        note = Note(1, "label", "work", "", "")
        block, _ = note.merge("")
        for damaged in ("[San9:incomplete]", "[/San9]", block + "\n" + block):
            with self.assertRaises(ValueError):
                note.merge(damaged)

    def test_duplicate_addresses_are_not_silently_merged(self):
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / "test.tsv"
            path.write_text("address\tkind\tname\tdeclaration\tcomment\n"
                            "0x12\tlabel\ta\t-\t-\n12\tfunction\tb\t-\t-\n", encoding="utf-8")
            with self.assertRaises(ValueError):
                load_notes(path)

    @unittest.skipUnless(MANIFEST.is_file(), "requires local Ghidra research data")
    def test_tracked_symbol_index_has_migrated(self):
        sample = PROGRAMS["San9PK.exe"]["sample"]
        notes = load_notes(ROOT / "annotations" / f"{sample}.tsv")
        names = {note.offset: note.name for note in notes}
        with (ROOT.parent / "symbols/san9pk-tc-101.csv").open(encoding="utf-8", newline="") as stream:
            for row in csv.DictReader(stream):
                self.assertEqual(names[int(row["address"], 16)], row["symbol"], row["address"])


if __name__ == "__main__":
    unittest.main()
