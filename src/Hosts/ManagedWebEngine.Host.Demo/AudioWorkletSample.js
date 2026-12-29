// The level meter of the AudioWorklet sample (#1511): the root mean square of its input over 8 quanta, posted to the page.
registerProcessor('level-meter', class extends AudioWorkletProcessor {
  constructor() {
    super();
    this.quanta = 0;
    this.sum = 0;
    this.samples = 0;
  }

  process(inputs) {
    const channel = inputs[0][0];
    if (channel) {
      for (const sample of channel) this.sum += sample * sample;
      this.samples += channel.length;
    }
    if (++this.quanta % 8 === 0) {
      this.port.postMessage({ level: this.samples ? Math.sqrt(this.sum / this.samples) : 0, frame: currentFrame });
      this.sum = 0;
      this.samples = 0;
    }
    return true;
  }
});
