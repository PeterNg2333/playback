"""Replay a local PCM16 mono WAV through the same inference used by Playback."""

import argparse
import json
import sys
import time
import wave
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "app-temp" / "diarization-worker"))
from worker import DiarizationModel, HOP, RATE, WINDOW


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("segmentation")
    parser.add_argument("embedding")
    parser.add_argument("wav")
    args = parser.parse_args()
    model = DiarizationModel(args.segmentation, args.embedding)
    elapsed = []
    detected = turns = speech_windows = 0
    with wave.open(args.wav, "rb") as wav:
        if (wav.getframerate(), wav.getnchannels(), wav.getsampwidth()) != (RATE, 1, 2):
            parser.error("Expected a 16 kHz mono PCM16 WAV")
        window = bytes(WINDOW * 2)
        while pcm := wav.readframes(HOP):
            window = (window + pcm)[-WINDOW * 2:]
            start = time.perf_counter()
            speakers = model.predict(window)
            elapsed.append(time.perf_counter() - start)
            detected += sum(speaker["embedding"] is not None for speaker in speakers)
            speech_windows += bool(speakers)
            turns += sum(len(speaker["spans"]) for speaker in speakers)
    elapsed.sort()
    if not elapsed:
        parser.error("No audio frames")
    print(json.dumps({"windows": len(elapsed), "windowsWithSpeakerSpans": speech_windows, "spans": turns, "embeddings": detected,
                      "cpuWallSeconds": round(sum(elapsed), 3), "p95WindowMs": round(elapsed[int((len(elapsed)-1)*.95)]*1000, 1)}))


if __name__ == "__main__":
    main()
