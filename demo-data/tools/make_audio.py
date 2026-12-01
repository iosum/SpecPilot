"""Generate the M05 multi-speaker meeting recording and its golden transcript.

Requires Windows OneCore zh-TW voices (Zhiwei / Yating / Hanhan) and ffmpeg.
Usage: python tools/make_audio.py
"""
import json
import random
import shutil
import subprocess
import tempfile
import wave
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
SCRIPT = ROOT / "source" / "M05_audio_script.json"
OUT_WAV = ROOT / "meetings" / "M05_2026-04-09_approval-level-change_recording.wav"
OUT_MP3 = OUT_WAV.with_suffix(".mp3")
OUT_TRANSCRIPT_MD = ROOT / "source" / "M05_transcript_golden.md"
OUT_TRANSCRIPT_JSON = ROOT / "source" / "M05_transcript_golden.json"
SAMPLE_RATE = 22050


def fmt_ts(seconds: float) -> str:
    m, s = divmod(seconds, 60)
    return f"{int(m):02d}:{s:05.2f}"


def main() -> None:
    random.seed(42)
    data = json.loads(SCRIPT.read_text(encoding="utf-8"))
    speakers = data["speakers"]
    tmp = Path(tempfile.mkdtemp(prefix="specpilot_tts_"))
    try:
        jobs = []
        for u in data["utterances"]:
            sp = speakers[u["speaker"]]
            jobs.append({"text": u["text"], "voice": sp["voice"], "rate": sp["rate"],
                         "out": str(tmp / f"{u['id']}_raw.wav")})
        jobs_path = tmp / "jobs.json"
        jobs_path.write_text(json.dumps(jobs, ensure_ascii=False), encoding="utf-8")
        subprocess.run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File",
                        str(ROOT / "tools" / "tts.ps1"), str(jobs_path)], check=True)

        # Optional pitch shift so two speakers sharing one voice sound different.
        clips = []
        for u in data["utterances"]:
            raw = tmp / f"{u['id']}_raw.wav"
            final = tmp / f"{u['id']}.wav"
            factor = speakers[u["speaker"]]["pitch_factor"]
            af = (f"asetrate={SAMPLE_RATE}*{factor},aresample={SAMPLE_RATE},atempo={1 / factor:.4f}"
                  if factor != 1.0 else "anull")
            subprocess.run(["ffmpeg", "-y", "-loglevel", "error", "-i", str(raw), "-af", af,
                            "-ar", str(SAMPLE_RATE), "-ac", "1", "-sample_fmt", "s16", str(final)],
                           check=True)
            clips.append((u, final))

        # Concatenate with natural pauses and record timestamps.
        segments = []
        t = 0.6
        with wave.open(str(OUT_WAV), "wb") as out:
            out.setnchannels(1)
            out.setsampwidth(2)
            out.setframerate(SAMPLE_RATE)
            out.writeframes(b"\x00\x00" * int(0.6 * SAMPLE_RATE))
            for u, clip in clips:
                with wave.open(str(clip), "rb") as w:
                    frames = w.readframes(w.getnframes())
                    dur = w.getnframes() / w.getframerate()
                segments.append({"id": u["id"], "speaker": u["speaker"], "start": round(t, 2),
                                 "end": round(t + dur, 2), "text": u["text"]})
                out.writeframes(frames)
                pause = random.uniform(0.35, 0.9)
                out.writeframes(b"\x00\x00" * int(pause * SAMPLE_RATE))
                t += dur + pause

        subprocess.run(["ffmpeg", "-y", "-loglevel", "error", "-i", str(OUT_WAV), "-b:a", "64k",
                        str(OUT_MP3)], check=True)

        OUT_TRANSCRIPT_JSON.write_text(json.dumps(
            {"meeting": data["meeting"], "title": data["title"], "date": data["date"],
             "duration_seconds": round(t, 2), "segments": segments},
            ensure_ascii=False, indent=2), encoding="utf-8")

        lines = [f"# {data['title']} 逐字稿（標準答案）", "",
                 f"- 日期：{data['date']}", f"- 長度：{fmt_ts(t)}",
                 "- 說話者：" + "、".join(f"{k}（{v['role']}）" for k, v in speakers.items()), "",
                 "| ID | 時間 | 說話者 | 內容 |", "|---|---|---|---|"]
        for s in segments:
            lines.append(f"| {s['id']} | {fmt_ts(s['start'])} | {s['speaker']} | {s['text']} |")
        OUT_TRANSCRIPT_MD.write_text("\n".join(lines) + "\n", encoding="utf-8")
        print(f"wrote {OUT_WAV.name}, {OUT_MP3.name} ({fmt_ts(t)}), {len(segments)} segments")
    finally:
        shutil.rmtree(tmp, ignore_errors=True)


if __name__ == "__main__":
    main()
