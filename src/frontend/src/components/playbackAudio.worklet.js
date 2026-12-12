class PlaybackAudioProcessor extends AudioWorkletProcessor {
  generation = 0;
  enabled = false;
  offset = 0;
  packet = new Int16Array(960 * 2);

  constructor() {
    super();
    this.port.onmessage = ({ data }) => {
      this.generation = data.generation;
      this.enabled = data.enabled;
      this.offset = 0;
    };
  }

  process([input]) {
    // The default silent output keeps the graph clocked without also playing the WebView audio.
    if (!this.enabled || !input.length) return true;
    const [left, right = left] = input;
    for (let frame = 0; frame < left.length; frame++) {
      this.packet[this.offset++] = Math.max(-1, Math.min(1, left[frame])) * 32767;
      this.packet[this.offset++] = Math.max(-1, Math.min(1, right[frame])) * 32767;
      if (this.offset === this.packet.length) {
        this.port.postMessage({ generation: this.generation, pcm: this.packet.buffer }, [this.packet.buffer]);
        this.packet = new Int16Array(960 * 2);
        this.offset = 0;
      }
    }
    return true;
  }
}

registerProcessor('owlrec-playback-audio', PlaybackAudioProcessor);
