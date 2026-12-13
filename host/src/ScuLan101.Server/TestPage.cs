namespace ScuLan101.Server;

internal static class TestPage
{
    // Plain Web Audio scheduling: AudioWorklet is unavailable on http:// LAN addresses.
    public const string Html = """
        <!DOCTYPE html>
        <html lang="en">
        <head>
        <meta charset="utf-8"><meta name="viewport" content="width=device-width">
        <title>SCU-LAN101 receive test</title>
        <style>
        body { font-family: system-ui, sans-serif; max-width: 34rem; margin: 2rem auto; padding: 0 1rem; background: #14181c; color: #e8ecef; }
        .freq { font-size: 2.6rem; font-variant-numeric: tabular-nums; }
        button { font-size: 1.1rem; padding: .6rem 1.2rem; }
        meter { width: 100%; height: 1.4rem; }
        dt { color: #9aa7b1; } dd { margin: 0 0 .7rem; }
        </style>
        </head>
        <body>
        <h1>SCU-LAN101 receive test</h1>
        <p id="state">Connecting…</p>
        <div class="freq" id="a">--</div>
        <dl>
        <dt>VFO B</dt><dd id="b">--</dd>
        <dt>Main signal meter (raw)</dt><dd><meter id="s" min="0" max="255"></meter></dd>
        <dt>Sound</dt><dd id="audio">Stopped</dd>
        </dl>
        <button id="go">Listen</button>
        <label> Channel <select id="ch"><option value="0">Left</option><option value="1">Right</option></select></label>
        <script>
        const $ = id => document.getElementById(id);
        const mhz = f => (f / 1e6).toFixed(6) + ' MHz';
        const TARGET = 0.08;
        let ctx = null, ws = null, next = 0, last = 0, lost = 0, late = 0, overruns = 0, skips = 0, catchingUp = false;
        async function poll() {
          try {
            const s = await (await fetch('/status', { signal: AbortSignal.timeout(2000) })).json();
            const r = s.radio;
            overruns = s.audio.overruns;
            $('state').textContent = r.radioOn
              ? `Radio on, ${r.mode}, ${r.transmitting ? 'transmitting' : 'receiving'}, CAT reply ${r.replyMs.toFixed(1)} ms`
              : 'No CAT reply: is the radio switched on?';
            $('a').textContent = r.radioOn ? mhz(r.vfoA) : '--';
            $('b').textContent = r.radioOn ? mhz(r.vfoB) : '--';
            $('s').value = r.meter;
          } catch { $('state').textContent = 'Cannot reach the Pi'; }
          if (ctx && ws) $('audio').textContent =
            `Playing, ${Math.max(0, (next - ctx.currentTime) * 1000).toFixed(0)} ms buffered, ${lost} blocks lost, ${late} gaps, ${skips} skips, ${overruns} capture overruns`;
          setTimeout(poll, 250);
        }
        function play(buf) {
          const seq = new DataView(buf).getUint32(0, true);
          if (last && seq !== last + 1) lost += seq - last - 1;
          last = seq;
          const pcm = new Int16Array(buf, 4), n = pcm.length / 2, c = +$('ch').value;
          const now = ctx.currentTime;
          if (next < now) { if (next) late++; next = now + TARGET; }
          // Too far behind (start-up burst, or the two sound clocks drifting): skip ahead to the target delay.
          if (!catchingUp && next > now + TARGET + 0.08) { catchingUp = true; skips++; }
          if (catchingUp) { if (next > now + TARGET) return; catchingUp = false; }
          const b = ctx.createBuffer(1, n, 48000), d = b.getChannelData(0);
          for (let i = 0; i < n; i++) d[i] = pcm[2 * i + c] / 32768;
          const src = ctx.createBufferSource();
          src.buffer = b; src.connect(ctx.destination); src.start(next);
          next += n / 48000;
        }
        function stop() {
          if (ws) { ws.onclose = null; ws.close(); ws = null; }
          if (ctx) { ctx.close(); ctx = null; }
          $('go').textContent = 'Listen'; $('audio').textContent = 'Stopped';
        }
        $('go').onclick = () => {
          if (ws) { stop(); return; }
          ctx = new AudioContext({ sampleRate: 48000, latencyHint: 'interactive' });
          next = last = lost = late = skips = 0; catchingUp = false;
          ws = new WebSocket(`ws://${location.host}/audio`);
          ws.binaryType = 'arraybuffer';
          ws.onmessage = e => play(e.data);
          ws.onclose = stop;
          $('go').textContent = 'Stop';
        };
        poll();
        </script>
        </body>
        </html>
        """;
}
