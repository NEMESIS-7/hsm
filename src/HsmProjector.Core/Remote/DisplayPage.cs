namespace HsmProjector.Core.Remote;

/// <summary>The web page served at /display — what OBS / vMix / any browser shows. It follows /events live.</summary>
public static class DisplayPage
{
    public const string Html = """
<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>HSM Projector Display</title>
<style>
  html, body { margin: 0; height: 100%; overflow: hidden; }
  body { background: var(--bg, #000); color: var(--text, #fff); font-family: var(--font, Georgia, serif); }
  body.transparent { background: transparent; }
  #stage { position: fixed; inset: 0; display: flex; flex-direction: column; align-items: center; justify-content: center;
           text-align: center; padding: 5vh 6vw; box-sizing: border-box; transition: opacity .32s ease; }
  #stage.hide { opacity: 0; }
  .ref   { color: var(--accent); letter-spacing: .24em; text-transform: uppercase; font-size: 2.2vw; margin-bottom: 3vh; }
  .text  { line-height: 1.38; white-space: pre-line; font-style: var(--italic, italic); max-height: 74vh; }
  .meta  { color: var(--dim); font-size: 1.6vw; margin-top: 3vh; letter-spacing: .12em; text-transform: uppercase; }
  .sect  { color: var(--accent); letter-spacing: .24em; text-transform: uppercase; font-size: 1.8vw; margin-bottom: 2.4vh; }
  .church{ color: var(--accent); letter-spacing: .3em; text-transform: uppercase; font-size: 3.2vw; }
  .standby { color: var(--dim); }
  /* lower-third: a bar at the bottom for stream overlays */
  body.lower #stage { justify-content: flex-end; padding: 0 4vw 5vh; }
  body.lower .box { background: color-mix(in srgb, var(--bg, #000) 82%, transparent); border-left: .6vw solid var(--accent);
                    padding: 2.2vh 2.6vw; text-align: left; max-width: 92vw; }
  body.lower .ref, body.lower .sect { font-size: 1.5vw; margin-bottom: 1vh; }
  body.lower .meta { font-size: 1.2vw; margin-top: 1vh; }
</style>
</head>
<body>
<div id="stage"></div>
<script>
  const q = new URLSearchParams(location.search);
  document.body.classList.toggle('transparent', q.get('transparent') === '1');
  document.body.classList.toggle('lower', q.get('mode') === 'lowerthird');
  const lower = q.get('mode') === 'lowerthird';
  const stage = document.getElementById('stage');
  let last = '';

  function el(tag, cls, text) { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; }

  function fit(node, boxHeightVh, startVw) {
    let size = startVw;
    node.style.fontSize = size + 'vw';
    const max = innerHeight * boxHeightVh / 100;
    while (node.scrollHeight > max && size > 1.2) { size -= 0.15; node.style.fontSize = size + 'vw'; }
  }

  function render(s) {
    const root = document.documentElement.style;
    if (s.theme) {
      root.setProperty('--bg', s.theme.bg); root.setProperty('--text', s.theme.text); root.setProperty('--accent', s.theme.accent);
      root.setProperty('--dim', s.theme.dim); root.setProperty('--font', s.theme.font); root.setProperty('--italic', s.theme.italic ? 'italic' : 'normal');
    }
    const key = JSON.stringify([s.type, s.reference, s.text, s.page, s.title, s.section, s.index, s.body, s.theme && s.theme.name]);
    if (key === last) return;
    last = key;
    stage.classList.add('hide');
    setTimeout(() => {
      stage.replaceChildren();
      const wrap = lower ? el('div', 'box') : stage;
      if (s.type === 'scripture') {
        wrap.append(el('div', 'ref', s.reference));
        const t = el('div', 'text', s.text); wrap.append(t);
        if (s.pageCount > 1) wrap.append(el('div', 'meta', (s.page + 1) + ' / ' + s.pageCount));
        else wrap.append(el('div', 'meta', (s.translation || '').toUpperCase()));
        if (lower) stage.append(wrap);
        fit(t, lower ? 22 : 62, lower ? 2.6 : (s.text.length > 220 ? 3.2 : 4.6));
      } else if (s.type === 'lyric') {
        if (s.section) wrap.append(el('div', 'sect', s.section));
        const t = el('div', 'text', s.text); wrap.append(t);
        if (s.title) wrap.append(el('div', 'meta', s.title + (s.artist ? ' · ' + s.artist : '') + '  ' + (s.index + 1) + '/' + s.total));
        if (lower) stage.append(wrap);
        fit(t, lower ? 22 : 62, lower ? 2.6 : 5.2);
      } else if (s.type === 'announcement') {
        wrap.append(el('div', 'ref', s.title));
        const t = el('div', 'text', s.body); wrap.append(t);
        if (lower) stage.append(wrap);
        fit(t, lower ? 22 : 62, lower ? 2.4 : 4);
      } else if (s.type === 'logo') {
        stage.append(el('div', 'church', s.church));
      } else if (s.type === 'standby') {
        if (!lower) { stage.append(el('div', 'church', s.church)); stage.append(el('div', 'meta standby', 'Standby')); }
      } /* blank: nothing */
      stage.classList.remove('hide');
    }, 160);
  }

  function connect() {
    const es = new EventSource('/events');
    es.onmessage = e => { try { render(JSON.parse(e.data)); } catch (_) {} };
  }
  connect();
</script>
</body>
</html>
""";
}
