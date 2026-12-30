#!/usr/bin/env python3
"""Fails unless NAME.pdb has the symbols of NAME.dll, by the id that both have.

    scripts/check-symbols.py NAME
"""
import struct
import sys


def id_of_assembly(data):
    """The id in the CodeView entry of the debug directory of a PE file."""
    pe = struct.unpack_from("<I", data, 0x3C)[0]
    if data[pe:pe + 4] != b"PE\0\0":
        raise ValueError("not a PE file")
    sections, optional_size = struct.unpack_from("<H12xH", data, pe + 6)
    optional = pe + 24
    directories = optional + (112 if struct.unpack_from("<H", data, optional)[0] == 0x20B else 96)
    address, size = struct.unpack_from("<II", data, directories + 6 * 8)
    for i in range(sections):
        length, start, raw_length, raw = struct.unpack_from("<IIII", data, optional + optional_size + i * 40 + 8)
        if start <= address < start + max(length, raw_length):
            table = address - start + raw
            break
    else:
        raise ValueError("no debug directory")
    for entry in range(table, table + size, 28):
        stamp, kind, pointer = struct.unpack_from("<4xI4xI8xI", data, entry)
        if kind == 2 and data[pointer:pointer + 4] == b"RSDS":
            return data[pointer + 4:pointer + 20] + struct.pack("<I", stamp)
    raise ValueError("no CodeView entry")


def id_of_symbols(data):
    """The id in the #Pdb stream of a portable PDB."""
    if data[:4] != b"BSJB":
        raise ValueError("not a portable PDB")
    position = 16 + struct.unpack_from("<I", data, 12)[0]
    streams = struct.unpack_from("<H", data, position + 2)[0]
    position += 4
    for _ in range(streams):
        offset = struct.unpack_from("<I", data, position)[0]
        end = data.index(b"\0", position + 8)
        if data[position + 8:end] == b"#Pdb":
            return data[offset:offset + 20]
        position += 8 + (end - position - 8) // 4 * 4 + 4
    raise ValueError("no #Pdb stream")


name = sys.argv[1]
with open(name + ".dll", "rb") as assembly, open(name + ".pdb", "rb") as symbols:
    ids = id_of_assembly(assembly.read()), id_of_symbols(symbols.read())
print(name, *(i.hex() for i in ids))
sys.exit(0 if ids[0] == ids[1] else "The symbols are of another build")
