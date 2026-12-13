"""Compare managed pictures to an independent developer-side FFmpeg decode."""
import argparse
import os
from pathlib import Path
import shutil
import struct
import subprocess
import tempfile


def reference_avi(data):
    """Extend coded packets for FFmpeg's one-bit raw-skip guard; preserve empty slots."""
    def chunks(start, end):
        result = bytearray()
        pos = start
        while pos < end:
            tag, size = struct.unpack_from("<4sI", data, pos)
            body = pos + 8
            stop = body + size
            payload = data[body:stop]
            if tag == b"LIST" and payload[:4] in (b"movi", b"rec "):
                payload = payload[:4] + chunks(body + 4, stop)
            elif tag == b"idx1":
                pos = stop + (size & 1)
                continue
            elif tag.endswith(b"dc") and size:
                payload += b"\0"
            result += struct.pack("<4sI", tag, len(payload)) + payload
            if len(payload) & 1:
                result.append(0)
            pos = stop + (size & 1)
        return result
    body = b"AVI " + chunks(12, len(data))
    return struct.pack("<4sI", b"RIFF", len(body)) + body


def reference_hashes(path, padded=False):
    cmd = ["ffmpeg", "-nostdin", "-v", "error", "-i", "pipe:0" if padded else str(path),
           "-map", "0:v:0", "-fps_mode", "passthrough", "-pix_fmt", "yuv420p",
           "-f", "framehash", "-hash", "sha256", "-"]
    data = reference_avi(path.read_bytes()) if padded else None
    ref = subprocess.check_output(cmd, input=data).decode("utf-8")
    expected = {}
    for line in ref.splitlines():
        if line and not line.startswith("#"):
            _, _, pts, _, size, digest = map(str.strip, line.split(","))
            if int(size) != 640 * 480 * 3 // 2:
                raise RuntimeError("Unexpected reference picture size")
            expected[int(pts)] = digest
    return expected


parser = argparse.ArgumentParser()
parser.add_argument("input", type=Path)
args = parser.parse_args()
paths = sorted(p for p in args.input.iterdir() if p.suffix.lower() in {".mpg", ".wma"}) if args.input.is_dir() else [args.input]
if not paths:
    parser.error("No source clips")
godot = shutil.which("godot")
if not godot:
    parser.error("Godot .NET is required")
if os.name == "nt" and Path(godot).suffix.lower() in {".cmd", ".bat"}:
    # Invoke the actual console executable, including for paths containing spaces.
    console = sorted(Path(godot).parent.glob("Godot*mono*console.exe"))
    if console:
        godot = str(console[-1])
project = Path(__file__).resolve().parent
subprocess.run(["dotnet", "build", str(project / "MediaProbe.csproj"), "--nologo"], check=True)
total = default_matches = pictures = pcm = movies = music = 0
for path in paths:
    if path.suffix.lower() == ".wma":
        cache = project.parents[1] / "local" / "generated" / "media-decoder-probe"
        cache.mkdir(parents=True, exist_ok=True)
        with tempfile.TemporaryDirectory(dir=cache) as temp:
            raw = Path(temp) / "reference.pcm"
            subprocess.run(["ffmpeg", "-nostdin", "-v", "error", "-i", str(path),
                            "-map", "0:a:0", "-f", "s16le", str(raw)], check=True)
            subprocess.run([godot, "--headless", "--path", str(project), "--", "--compare-music",
                            str(path.resolve()), str(raw)], check=True)
        music += 1
        continue
    output = subprocess.check_output(
        [godot, "--headless", "--path", str(project), "--", "--check", str(path.resolve())],
        text=True, encoding="utf-8")
    decoded = {}
    summary = None
    for line in output.splitlines():
        if line.startswith("FRAME "):
            _, index, digest = line.rsplit(" ", 2)
            decoded[int(index)] = digest
        if line.startswith("CHECK "):
            summary = dict(field.split("=") for field in line.rsplit(" ", 5)[1:])
    if not summary or not decoded:
        raise RuntimeError(f"{path.name}: missing managed output")
    expected = reference_hashes(path)
    if expected.keys() != decoded.keys():
        raise RuntimeError(f"{path.name}: reference and managed frame positions differ")
    unmodified = sum(digest == expected[i] for i, digest in decoded.items())
    if unmodified < len(decoded):
        expected = reference_hashes(path, padded=True)
        indices = sorted(i for i in decoded.keys() | expected.keys() if decoded.get(i) != expected.get(i))
        if indices:
            raise RuntimeError(f"{path.name}: {len(indices)} differing pictures after padding, first {indices[:12]}")
    print(f"{path.name}: {unmodified}/{len(decoded)} identical to default reference", flush=True)
    default_matches += unmodified
    total += len(decoded)
    movies += 1
    pictures += int(summary["frames"])
    pcm += int(summary["pcm"])
    print(f"{path.name}: {len(decoded)} matching coded pictures; {summary['pcm']} stereo frames", flush=True)
print(f"{music} music tracks, {movies} movies, {total} matching coded pictures ({default_matches} with unmodified reference input), {pictures} video slots, {pcm} movie PCM stereo frames.")
