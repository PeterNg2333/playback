"""CPU inference for a rolling 10-second, 16 kHz mono PCM window."""

import argparse
import hashlib
import json
from http.server import BaseHTTPRequestHandler, HTTPServer
from pathlib import Path

import numpy as np
import onnxruntime as ort
import sherpa_onnx


RATE = 16_000
WINDOW = RATE * 10
HOP = RATE // 2
SPEAKERS = np.array([[0, 0, 0], [1, 0, 0], [0, 1, 0], [0, 0, 1],
                     [1, 1, 0], [1, 0, 1], [0, 1, 1]], dtype=bool)


class DiarizationModel:
    def __init__(self, segmentation, embedding, threads=1):
        options = ort.SessionOptions()
        options.intra_op_num_threads = threads
        options.inter_op_num_threads = 1
        self.segmentation = ort.InferenceSession(segmentation, options, providers=["CPUExecutionProvider"])
        self.input_name = self.segmentation.get_inputs()[0].name
        metadata = self.segmentation.get_modelmeta().custom_metadata_map
        if (int(metadata["window_size"]), int(metadata["sample_rate"]), int(metadata["num_classes"])) != (WINDOW, RATE, 7):
            raise ValueError("Expected the 10-second pyannote segmentation 3.0 ONNX model")
        self.shift = int(metadata["receptive_field_shift"])
        self.center = (int(metadata["receptive_field_size"]) - 1) // 2
        self.embedding = sherpa_onnx.SpeakerEmbeddingExtractor(
            sherpa_onnx.SpeakerEmbeddingExtractorConfig(model=embedding, num_threads=threads)
        )
        self.version = "eres2net:" + hashlib.sha256(Path(embedding).read_bytes()).hexdigest()

    def predict(self, pcm):
        if len(pcm) != WINDOW * 2:
            raise ValueError("Expected exactly 10 seconds of PCM16LE")
        audio = np.frombuffer(pcm, dtype="<i2").astype(np.float32) / 32768
        logits = self.segmentation.run(None, {self.input_name: audio[None, None, :]})[0][0]
        mask = SPEAKERS[logits.argmax(axis=1)]
        edges = np.r_[0, self.center + np.arange(1, len(mask)) * self.shift - self.shift // 2, WINDOW]
        recent = edges[1:] > WINDOW - HOP * 3
        result = []
        for slot in np.flatnonzero(mask[recent].any(axis=0)):
            active = mask[:, slot] & recent
            boundaries = np.flatnonzero(np.diff(np.r_[False, active, False]))
            spans = [[max(int(edges[a]), WINDOW - HOP * 3) - WINDOW, int(edges[b]) - WINDOW]
                     for a, b in boundaries.reshape(-1, 2)]

            clean = mask[:, slot] & (mask.sum(axis=1) == 1)
            boundaries = np.flatnonzero(np.diff(np.r_[False, clean, False]))
            samples = [audio[edges[a]:edges[b]] for a, b in boundaries.reshape(-1, 2)
                       if edges[b] - edges[a] >= RATE // 5]
            vector = None
            if sum(len(sample) for sample in samples) >= RATE:
                stream = self.embedding.create_stream()
                stream.accept_waveform(RATE, np.concatenate(samples)[-RATE * 3:])
                stream.input_finished()
                if self.embedding.is_ready(stream):
                    vector = [float(value) for value in self.embedding.compute(stream)]
            result.append({"slot": int(slot), "spans": spans, "embedding": vector})
        return result


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("segmentation")
    parser.add_argument("embedding")
    parser.add_argument("--threads", type=int, default=1)
    args = parser.parse_args()
    model = DiarizationModel(args.segmentation, args.embedding, args.threads)

    class Handler(BaseHTTPRequestHandler):
        def setup(self):
            super().setup()
            self.connection.settimeout(5)

        def do_POST(self):
            if self.path != "/infer" or self.headers.get("Content-Length") != str(WINDOW * 2):
                self.send_error(400, "Expected a PCM16 diarization window")
                return
            try:
                slots = model.predict(self.rfile.read(WINDOW * 2))
                result = json.dumps({"version": model.version, "slots": slots}, allow_nan=False).encode()
            except (ValueError, RuntimeError, OSError):
                self.send_error(422, "Diarization failed")
                return
            self.send_response(200)
            self.send_header("Content-Type", "application/json")
            self.send_header("Content-Length", str(len(result)))
            self.end_headers()
            self.wfile.write(result)

        def log_message(self, format, *args):
            pass

    print("Playback diarization listening on 127.0.0.1:5092", flush=True)
    HTTPServer(("127.0.0.1", 5092), Handler).serve_forever()


if __name__ == "__main__":
    main()
