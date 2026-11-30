import {
  acceptSpeakerMessage,
  refreshSpeakers,
  SpeakerMessage,
} from "../../lib/backend/speakers";

const RATE = 16_000;
const HOP = RATE / 2;
const HEADER = 8;
const MAX_PENDING = 12;

// A short replay queue covers normal WebSocket reconnects. The archival upload queue remains independent.
class SpeakerStream {
  private socket: WebSocket | undefined;
  private retry: number | undefined;
  private reconnectDelay = 250;
  private closed = false;
  private nextSample: number;
  private acknowledged: number;
  private reconnected = false;
  private samples = new Int16Array(HOP);
  private count = 0;
  private phase = 0;
  private sum = 0;
  private inputCount = 0;
  private pending: { through: number; packet: ArrayBuffer }[] = [];

  constructor(
    private sessionId: string,
    private sourceId: string,
    private recordingId: string,
    startMs: number,
    private onStatus: (status: string | null) => void,
  ) {
    this.nextSample = Math.round((startMs * RATE) / 1000);
    this.acknowledged = this.nextSample;
    this.connect();
  }

  feed(block: Float32Array, inputRate: number) {
    if (this.closed) return;
    for (const sample of block) {
      this.phase += RATE;
      this.sum += sample;
      this.inputCount++;
      if (this.phase < inputRate) continue;
      const value = Math.round(
        Math.max(-1, Math.min(1, this.sum / this.inputCount)) * 32767,
      );
      while (this.phase >= inputRate) {
        this.phase -= inputRate;
        this.samples[this.count++] = value;
        if (this.count === HOP) this.send();
      }
      this.sum = this.inputCount = 0;
    }
  }

  close() {
    if (this.closed) return;
    if (this.count > 0) this.send();
    this.closed = true;
    window.clearTimeout(this.retry);
    if (this.socket?.readyState === WebSocket.OPEN && this.pending.length > 0) {
      this.retry = window.setTimeout(() => this.socket?.close(), 2500);
    } else if (this.socket?.readyState === WebSocket.CLOSED) this.refresh(0);
    else this.socket?.close();
  }

  private send() {
    const packet = new ArrayBuffer(HEADER + this.count * 2);
    const view = new DataView(packet);
    view.setBigInt64(0, BigInt(this.nextSample), true);
    for (let index = 0; index < this.count; index++)
      view.setInt16(HEADER + index * 2, this.samples[index], true);
    this.nextSample += this.count;
    this.count = 0;
    this.pending.push({ through: this.nextSample, packet });
    if (this.pending.length > MAX_PENDING) this.pending.shift();
    if (this.socket?.readyState === WebSocket.OPEN) {
      if (this.socket.bufferedAmount > MAX_PENDING * (HEADER + HOP * 2))
        this.socket.close();
      else this.socket.send(packet);
    }
  }

  private refresh(after: number) {
    void refreshSpeakers(this.sessionId, after).catch(() => undefined);
  }

  private connect() {
    if (this.closed) return;
    const url = new URL(
      `/api/sessions/${this.sessionId}/speakers/live/${this.sourceId}?mode=meeting&recording=${this.recordingId}`,
      location.href,
    );
    url.protocol = location.protocol === "https:" ? "wss:" : "ws:";
    const socket = new WebSocket(url);
    this.socket = socket;
    socket.onopen = () => {
      for (const { packet } of this.pending) socket.send(packet);
    };
    socket.onmessage = (event) => {
      try {
        const message = SpeakerMessage.parse(JSON.parse(String(event.data)));
        this.pending = this.pending.filter(
          (frame) => frame.through > message.through,
        );
        this.reconnectDelay = 250;
        this.onStatus(null);
        acceptSpeakerMessage(this.sessionId, message);
        // Labels saved while the connection was down were not sent here.
        if (this.reconnected) this.refresh(this.acknowledged);
        this.reconnected = false;
        this.acknowledged = message.through;
        if (this.closed && this.pending.length === 0) socket.close();
      } catch {
        socket.close();
      }
    };
    socket.onclose = () => {
      window.clearTimeout(this.retry);
      if (this.closed) return this.refresh(0);
      this.reconnected = true;
      this.onStatus("Speaker tracking reconnecting. Audio is still recording.");
      this.retry = window.setTimeout(() => this.connect(), this.reconnectDelay);
      this.reconnectDelay = Math.min(this.reconnectDelay * 2, 5000);
    };
  }
}

export { SpeakerStream };
