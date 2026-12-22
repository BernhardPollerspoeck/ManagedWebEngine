// The test browser's client: one WebSocket to the server. Text messages are JSON; every binary message is a PNG described by
// the text message right before it ("frame", "fullshot" or "download"). A frame, cursor or input with "side": "test" belongs
// to the split view's test page (the page loaded with the Firefox identity), everything else to the tab's own page.
(() => {
  'use strict';
  const $ = id => document.getElementById(id);
  const canvas = $('page'), context = canvas.getContext('2d'), input = $('input');
  const mainView = $('main-view'), testView = $('test-view'), testCanvas = $('test-page'), testContext = testCanvas.getContext('2d');
  const zoomSteps = [25, 33, 50, 67, 75, 80, 90, 100, 110, 125, 150, 175, 200, 250, 300, 400, 500];
  const state = { zoom: 100, preset: 'window', lastFrame: null, pendingBinary: null, loading: false, errors: 0, timings: new Map(), navigation: 0, sentViewport: '', split: false, sentTestViewport: '', inputSide: 'main', maskSite: null, dropEffect: 0, droppedFiles: null };

  const socket = new WebSocket((location.protocol === 'https:' ? 'wss://' : 'ws://') + location.host + '/ws');
  socket.binaryType = 'blob';
  // Returns whether the message went out: before the socket is open nothing is sent.
  const send = message => {
    if (socket.readyState !== WebSocket.OPEN) return false;
    socket.send(JSON.stringify(message));
    return true;
  };

  // Viewport: the client area in CSS px (the left pane, or a fixed preset), the device pixel ratio and the zoom.
  function viewportSize(view) {
    if (state.preset === 'window') return { width: Math.max(1, Math.floor(view.clientWidth)), height: Math.max(1, Math.floor(view.clientHeight)) };
    const [width, height] = state.preset.split('x').map(Number);
    return { width, height };
  }
  const viewportOf = view => {
    const size = viewportSize(view);
    return { type: 'viewport', width: size.width, height: size.height, dpr: window.devicePixelRatio || 1, zoom: state.zoom / 100 };
  };
  function sendViewport() {
    const message = viewportOf(mainView);
    const key = JSON.stringify(message);
    $('size').textContent = `${message.width} × ${message.height} CSS px at ${state.zoom} %`;
    if (state.split) {
      const test = { ...viewportOf(testView), side: 'test' };
      const testKey = JSON.stringify(test);
      if (testKey !== state.sentTestViewport && send(test)) state.sentTestViewport = testKey;
    }
    if (key === state.sentViewport) return;
    // Remembered only once sent: a resize reported before the socket opened is sent again on open.
    if (send(message)) state.sentViewport = key;
  }
  const resized = new ResizeObserver(() => { if (state.preset === 'window') sendViewport(); });
  resized.observe(mainView);
  resized.observe(testView);
  window.addEventListener('resize', sendViewport);
  $('preset').addEventListener('change', e => { state.preset = e.target.value; sendViewport(); });

  function setZoom(zoom) {
    state.zoom = Math.min(500, Math.max(25, zoom));
    $('zoom').textContent = state.zoom + ' %';
    sendViewport();
  }
  const zoomIn = () => setZoom(zoomSteps.find(step => step > state.zoom) ?? 500);
  const zoomOut = () => setZoom([...zoomSteps].reverse().find(step => step < state.zoom) ?? 25);
  $('zoom-in').onclick = zoomIn;
  $('zoom-out').onclick = zoomOut;
  $('zoom-reset').onclick = () => setZoom(100);

  // The server creates the page from the first viewport, so it goes out before home.
  socket.addEventListener('open', () => { state.sentViewport = ''; sendViewport(); send({ type: 'home' }); });
  socket.addEventListener('close', () => showError('The connection to the server is closed. Reload this page to start again.'));
  socket.addEventListener('message', event => {
    if (typeof event.data !== 'string') { onBinary(event.data); return; }
    const message = JSON.parse(event.data);
    if (message.side === 'test' && onTestMessage(message)) return;
    switch (message.type) {
      case 'frame': case 'fullshot': case 'download': state.pendingBinary = message; break;
      case 'download-failed': showError(`Download of ${message.name} failed: ${message.message}`); break;
      case 'navigation': onNavigation(message); break;
      case 'committed': $('address').value = message.url; break;
      case 'history': $('address').value = message.url; $('back').disabled = !message.canBack; $('forward').disabled = !message.canForward; break;
      case 'failed': setLoading(false); showError(`Navigation failed (${message.error}): ${message.message} – ${message.url}`); break;
      case 'load': setLoading(message.state !== 'complete'); break;
      case 'title': $('title').textContent = message.title; document.title = (message.title ? message.title + ' – ' : '') + 'Testbrowser'; break;
      case 'cursor': (message.side === 'test' ? testCanvas : canvas).style.cursor = message.cursor; break;
      case 'dropeffect': state.dropEffect = message.effect; break;
      case 'drop-upload': uploadDrop(message.upload); break;
      case 'mask-active': showMask(message.site); break;
      case 'mask-ended': if (state.maskSite === message.site) showMask(null); break;
      case 'copy': copyText(message.text); break;
      case 'caret': placeInput(message); break;
      case 'filepicker': showFilePicker(message); break;
      case 'console': addConsoleLine(message); break;
      case 'dialog': showDialog(message); break;
      case 'timings': updateTimings(message); break;
      case 'source': $('source').textContent = message.html; break;
      case 'fault': showError('Engine fault: ' + message.message); break;
      case 'crashed': showCrash(message); break;
      case 'pages': showPages(message); break;
      case 'fullshot-failed': $('shot-status').textContent = 'Failed: ' + message.message; break;
    }
  });

  // The page asks for files (#1273): a plain file field over the page; the chosen files are uploaded to the server, which
  // passes them to the engine. Cancel (or an empty choice) cancels.
  function showFilePicker(request) {
    document.getElementById('file-picker')?.remove();
    const box = document.createElement('div');
    box.id = 'file-picker';
    box.style.cssText = 'position:fixed;left:50%;top:30%;transform:translateX(-50%);z-index:1000;background:#fff;border:1px solid #889;padding:12px;font:14px sans-serif;box-shadow:0 2px 8px rgba(0,0,0,.3)';
    const label = document.createElement('div');
    label.textContent = request.directory ? 'The page asks for a folder:' : (request.multiple ? 'The page asks for files:' : 'The page asks for a file:');
    const input = document.createElement('input');
    input.type = 'file';
    if (request.accept) input.accept = request.accept;
    input.multiple = request.multiple;
    if (request.directory) input.webkitdirectory = true;
    const cancel = document.createElement('button');
    cancel.textContent = 'Cancel';
    cancel.onclick = () => { box.remove(); send({ type: 'files-cancel' }); };
    input.onchange = async () => {
      box.remove();
      if (input.files.length === 0) { send({ type: 'files-cancel' }); return; }
      const form = new FormData();
      for (const file of input.files) form.append('files', file, file.webkitRelativePath || file.name);
      const response = await fetch(request.upload, { method: 'POST', body: form });
      if (!response.ok) showError('Uploading the chosen files failed: HTTP ' + response.status);
    };
    box.append(label, input, ' ', cancel);
    document.body.append(box);
  }

  // The files of a drop (#1424), uploaded where the server asked; a failed upload ends the drag on the page.
  async function uploadDrop(upload) {
    const { files, side } = state.droppedFiles || { files: [], side: state.inputSide };
    state.droppedFiles = null;
    const form = new FormData();
    for (const file of files) form.append('files', file, file.name);
    let ok = false;
    try { ok = (await fetch(upload, { method: 'POST', body: form })).ok; } catch { ok = false; }
    if (!ok) {
      showError('Uploading the dropped files failed.');
      send({ type: 'drag', side, action: 'drop-failed', x: 0, y: 0, allowed: 0, modifiers: 0, text: '', files: [] });
    }
  }

  async function onBinary(blob) {
    const header = state.pendingBinary;
    state.pendingBinary = null;
    if (!header) return;
    // A download of the page: the server collected it, this browser saves it.
    if (header.type === 'download') { download(new Blob([blob], { type: header.mime }), header.name); return; }
    const png = new Blob([blob], { type: 'image/png' });
    if (header.type === 'fullshot') { download(png, 'whole-page.png'); $('shot-status').textContent = 'Downloaded.'; return; }
    const test = header.side === 'test';
    if (test && !state.split) return;
    if (!test) state.lastFrame = png;
    const image = await createImageBitmap(png);
    const target = test ? testCanvas : canvas;
    const dpr = window.devicePixelRatio || 1;
    if (target.width !== header.width || target.height !== header.height) {
      target.width = header.width;
      target.height = header.height;
    }
    target.style.width = header.width / dpr + 'px';
    target.style.height = header.height / dpr + 'px';
    // A frame is transparent where the page paints no background: clear the last one, so the canvas's white shows there
    // instead of the previous frame (or the previous page).
    const target2d = test ? testContext : context;
    target2d.clearRect(0, 0, target.width, target.height);
    target2d.drawImage(image, 0, 0);
    image.close();
  }

  // Script dialogs (alert, confirm, prompt, beforeunload): an HTML dialog over the frame; the page waits for its answer.
  const jsDialog = $('js-dialog');
  let openDialog = null;
  function showDialog(message) {
    openDialog = message;
    const leave = message.kind === 'beforeunload';
    const origin = !message.origin || message.origin === 'null' ? 'This page' : message.origin;
    $('js-dialog-title').textContent = leave ? 'Leave site?' : `${origin} says`;
    $('js-dialog-message').textContent = leave ? 'Changes you made may not be saved.' : message.message;
    $('js-dialog-text').hidden = message.kind !== 'prompt';
    $('js-dialog-text').value = message.defaultText || '';
    $('js-dialog-ok').textContent = leave ? 'Leave' : 'OK';
    $('js-dialog-cancel').textContent = leave ? 'Stay' : 'Cancel';
    $('js-dialog-cancel').hidden = message.kind === 'alert';
    jsDialog.returnValue = '';
    jsDialog.showModal();
    if (message.kind === 'prompt') $('js-dialog-text').select();
  }
  // Closed by a button or Escape (Cancel; OK for an alert).
  jsDialog.addEventListener('close', () => {
    if (!openDialog) return;
    const accept = jsDialog.returnValue === 'ok' || openDialog.kind === 'alert';
    send({ type: 'dialog', id: openDialog.id, accept, text: accept && openDialog.kind === 'prompt' ? $('js-dialog-text').value : null });
    openDialog = null;
    canvas.focus();
  });
  // Enter in the prompt's text box is OK.
  $('js-dialog-text').addEventListener('keydown', event => {
    if (event.key === 'Enter') { event.preventDefault(); jsDialog.close('ok'); }
  });

  // Split view: left the page as it is, right a test load of the current address with the Firefox identity. The person
  // judges which side works; nothing is masked before "Seite funktioniert nicht?" is used.
  function setSplit(open) {
    state.split = open;
    state.sentTestViewport = '';
    $('test-status').hidden = true;
    $('test-pane').hidden = !open;
    $('split-bar').hidden = !open;
    document.querySelector('#stage .pane .caption').hidden = !open;
    if (!open) {
      testContext.clearRect(0, 0, testCanvas.width, testCanvas.height);
      if (state.inputSide === 'test') state.inputSide = 'main';
    }
  }
  $('split-open').onclick = () => {
    hideNotice();
    setSplit(true);
    // The main page shrinks to the left half first; the test page starts at the size of the right half.
    sendViewport();
    send({ ...viewportOf(testView), type: 'split-open' });
  };
  const closeSplit = () => { setSplit(false); send({ type: 'split-close' }); sendViewport(); canvas.focus(); };
  $('split-close').onclick = closeSplit;
  $('split-right').onclick = () => { closeSplit(); send({ type: 'mask-warning' }); };
  $('split-neither').onclick = () => {
    closeSplit();
    showNotice('Die Seite geht auch mit der Firefox-Kennung nicht: die Ursache liegt in der Engine, nicht an der Browser-Kennung.');
  };

  // A failed test load, a fault or a crash of the test page shows on the right side, so the person can judge it.
  function onTestMessage(message) {
    const text = {
      failed: () => `Testladung fehlgeschlagen (${message.error}): ${message.message}`,
      fault: () => 'Fehler der Testseite: ' + message.message,
      crashed: () => 'Die Testseite ist abgestürzt: ' + message.message,
    }[message.type];
    if (!text) return false;
    if (state.split) { $('test-status').textContent = text(); $('test-status').hidden = false; }
    return true;
  }

  // The indicator while the tab's page is masked; "Maskierung beenden" takes the site off the list and loads it again.
  function showMask(site) {
    state.maskSite = site;
    $('mask').hidden = !site;
    $('mask').title = site ? site + ' wird mit der Firefox-Kennung geladen.' : '';
  }
  $('mask-end').onclick = () => { if (state.maskSite) send({ type: 'unmask', site: state.maskSite }); canvas.focus(); };

  function showNotice(text) { $('notice-text').textContent = text; $('notice').hidden = false; }
  function hideNotice() { $('notice').hidden = true; }
  $('notice-close').onclick = hideNotice;

  function onNavigation(message) {
    state.navigation = message.id;
    $('address').value = message.url;
    $('back').disabled = !message.canBack;
    $('forward').disabled = !message.canForward;
    hideError();
    $('crash').hidden = true;
    setLoading(true);
    clearConsole();
    const row = document.createElement('tr');
    row.innerHTML = '<td></td><td></td><td></td><td></td><td></td><td></td><td></td>';
    row.cells[0].textContent = message.url;
    row.cells[0].title = message.url;
    state.timings.forEach(old => old.classList.remove('running'));
    row.classList.add('running');
    state.timings.set(message.id, row);
    $('timings').prepend(row);
    if (!$('panel-source').hidden) send({ type: 'source' });
  }

  function setLoading(loading) {
    state.loading = loading;
    $('loading').hidden = !loading;
    $('reload').innerHTML = loading ? '&#215;' : '&#8635;';
    $('reload').title = loading ? 'Stop' : 'Reload';
    if (!loading) state.timings.get(state.navigation)?.classList.remove('running');
    if (!loading && !$('panel-source').hidden) send({ type: 'source' });
  }

  // The page's renderer process is gone: its crash page covers the frame until Reload starts it again.
  function showCrash(message) {
    setLoading(false);
    $('crash-title').textContent = message.reason === 'unresponsive' ? 'This page is not responding'
      : message.reason === 'outofmemory' ? 'This page ran out of memory' : 'This page crashed';
    $('crash-text').textContent = message.message + ' Reload starts the page again.';
    $('crash').hidden = false;
  }

  // The pages of the session (#1270): the tab's page and its popups; a popup is shown when it opens and leaves the list when
  // it closes itself. One button per page switches to it.
  function showPages(message) {
    const bar = $('pages');
    bar.hidden = message.pages.length < 2;
    bar.replaceChildren(...message.pages.map((page, index) => {
      const button = document.createElement('button');
      button.textContent = page.title || page.url || (index === 0 ? 'Page' : 'Popup');
      button.title = page.url;
      button.className = page.page === message.shown ? 'active' : '';
      button.onclick = () => { send({ type: 'switch', page: page.page }); canvas.focus(); };
      return button;
    }));
  }

  function showError(text) { $('error-text').textContent = text; $('error').hidden = false; }
  function hideError() { $('error').hidden = true; }
  $('error-close').onclick = hideError;

  // Toolbar.
  $('back').onclick = () => send({ type: 'back' });
  $('forward').onclick = () => send({ type: 'forward' });
  $('reload').onclick = () => send({ type: state.loading ? 'stop' : 'reload' });
  $('crash-reload').onclick = () => { $('crash').hidden = true; send({ type: 'reload' }); canvas.focus(); };
  $('address-form').addEventListener('submit', e => { e.preventDefault(); send({ type: 'navigate', url: $('address').value }); canvas.focus(); });

  // Panels: a tab opens its panel, a click on the open tab closes the drawer.
  document.querySelectorAll('.tabs button').forEach(tab => tab.addEventListener('click', () => {
    const open = !tab.classList.contains('active');
    document.querySelectorAll('.tabs button').forEach(other => other.classList.remove('active'));
    document.querySelectorAll('.panel').forEach(panel => { panel.hidden = true; });
    if (open) {
      tab.classList.add('active');
      $('panel-' + tab.dataset.panel).hidden = false;
      if (tab.dataset.panel === 'source') send({ type: 'source' });
    }
  }));

  function addConsoleLine(message) {
    const line = document.createElement('li');
    line.className = message.level;
    const text = document.createElement('span');
    text.className = 'text';
    text.textContent = message.text;
    const where = document.createElement('span');
    where.className = 'where';
    where.textContent = message.source ? `${message.source}:${message.line}` : '';
    line.append(text, where);
    $('console').append(line);
    if (message.level === 'error') { state.errors++; $('error-count').textContent = state.errors; $('error-count').hidden = false; }
  }
  function clearConsole() { $('console').replaceChildren(); state.errors = 0; $('error-count').hidden = true; }
  $('console-clear').onclick = clearConsole;

  function updateTimings(message) {
    const row = state.timings.get(message.navigation);
    if (!row) return;
    ['parse', 'style', 'layout', 'paint', 'raster', 'total'].forEach((name, index) => { row.cells[index + 1].textContent = message[name].toFixed(1); });
  }

  $('source-refresh').onclick = () => send({ type: 'source' });
  $('source-copy').onclick = () => copyText($('source').textContent);

  $('shot-visible').onclick = () => { if (state.lastFrame) download(state.lastFrame, 'visible.png'); };
  $('shot-full').onclick = () => { $('shot-status').textContent = 'Rendering the whole page…'; send({ type: 'fullshot' }); };

  function download(blob, name) {
    const link = document.createElement('a');
    link.href = URL.createObjectURL(blob);
    link.download = name;
    document.body.append(link);
    link.click();
    link.remove();
    setTimeout(() => URL.revokeObjectURL(link.href), 10000);
  }

  // The test instance is no secure context, so without the Clipboard API a hidden textarea and execCommand('copy') copy.
  function copyText(text) {
    if (navigator.clipboard && window.isSecureContext) { navigator.clipboard.writeText(text).catch(() => copyFallback(text)); return; }
    copyFallback(text);
  }
  function copyFallback(text) {
    const area = document.createElement('textarea');
    area.value = text;
    area.style.position = 'fixed';
    area.style.opacity = '0';
    document.body.append(area);
    area.select();
    try { document.execCommand('copy'); } catch { /* nothing to do */ }
    area.remove();
    input.focus({ preventScroll: true });
  }

  // Input: pointer and wheel in device px of the frame (zoom included, since the frame keeps its device size).
  const modifiers = e => (e.shiftKey ? 1 : 0) | (e.ctrlKey ? 2 : 0) | (e.altKey ? 4 : 0) | (e.metaKey ? 8 : 0);
  // Both sides of the split view take input alike; keys and text go to the side clicked last.
  function point(target, e) {
    const rect = target.getBoundingClientRect();
    return { x: (e.clientX - rect.left) * target.width / Math.max(1, rect.width), y: (e.clientY - rect.top) * target.height / Math.max(1, rect.height) };
  }
  function attachInput(target, side) {
    const pointer = (action, e) => send({ type: 'pointer', side, action, ...point(target, e), button: e.button, buttons: e.buttons, modifiers: modifiers(e) });
    target.addEventListener('pointermove', e => pointer('move', e));
    target.addEventListener('pointerdown', e => { e.preventDefault(); target.setPointerCapture(e.pointerId); state.inputSide = side; input.focus({ preventScroll: true }); pointer('down', e); });
    target.addEventListener('pointerup', e => pointer('up', e));
    target.addEventListener('pointerleave', e => pointer('leave', e));
    target.addEventListener('contextmenu', e => e.preventDefault());
    target.addEventListener('wheel', e => { e.preventDefault(); send({ type: 'wheel', side, ...point(target, e), dx: e.deltaX, dy: e.deltaY, mode: e.deltaMode, modifiers: modifiers(e) }); }, { passive: false });
    target.addEventListener('focus', () => { state.inputSide = side; input.focus({ preventScroll: true }); });
    // Files dragged from the computer onto the page (#1424): one entry per file while it moves, the files uploaded with the
    // drop. The browser needs the effect at once, so it shows the one the engine answered last.
    const effects = { none: 0, copy: 1, move: 2, link: 4, copyMove: 3, copyLink: 5, linkMove: 6, all: 7, uninitialized: 7 };
    const names = ['none', 'copy', 'move', 'copyMove', 'link', 'copyLink', 'linkMove', 'all'];
    // Read at once: the event's dataTransfer is empty once its listeners have returned.
    const drag = (action, e) => ({
      type: 'drag', side, action, ...point(target, e), allowed: effects[e.dataTransfer.effectAllowed] ?? 7, modifiers: modifiers(e),
      text: action === 'drop' ? e.dataTransfer.getData('text/plain') : '', files: [],
    });
    const shownFiles = e => [...e.dataTransfer.items].filter(item => item.kind === 'file').map(item => ({ name: '', mime: item.type }));
    const over = action => e => {
      e.preventDefault();
      const effect = names[state.dropEffect || 0];
      e.dataTransfer.dropEffect = effect === 'none' ? 'none' : effect.startsWith('copy') ? 'copy' : effect.startsWith('move') ? 'move' : 'link';
      send({ ...drag(action, e), files: shownFiles(e) });
    };
    target.addEventListener('dragenter', over('enter'));
    target.addEventListener('dragover', over('over'));
    target.addEventListener('dragleave', e => { state.dropEffect = 0; send(drag('leave', e)); });
    target.addEventListener('drop', e => {
      e.preventDefault();
      // The files are uploaded as the file picker's (multipart to the address the server answers with), not over the socket.
      state.droppedFiles = { files: [...e.dataTransfer.files], side };
      send({ ...drag('drop', e), files: state.droppedFiles.files.map(() => ({})) });
    });
  }
  attachInput(canvas, 'main');
  attachInput(testCanvas, 'test');

  // Keys go from the hidden textarea, which also receives committed text (and IME compositions).
  const key = (action, e) => send({ type: 'key', side: state.inputSide, action, key: e.key, code: e.code, modifiers: modifiers(e), repeat: e.repeat });
  input.addEventListener('keydown', e => {
    if (e.isComposing) return;
    key('down', e);
    if (['Tab', 'Backspace', 'Enter', 'ArrowUp', 'ArrowDown', 'ArrowLeft', 'ArrowRight', 'PageUp', 'PageDown', 'Home', 'End', ' '].includes(e.key)) e.preventDefault();
    // Undo and redo (#1422) are the page's: the textarea's own history would replay earlier typed text into the page.
    if ((e.ctrlKey || e.metaKey) && !e.altKey && ['z', 'Z', 'y', 'Y'].includes(e.key)) e.preventDefault();
  });
  input.addEventListener('keyup', e => { if (!e.isComposing) key('up', e); });
  // An IME composition (#1384) goes to the page, which shows it inline: its text and caret on every update, then commit, or
  // cancel when it ends empty (Esc). The textarea holds only the composition, so its value and caret are the IME's; they are
  // current only in input (compositionupdate fires before the textarea changes), so the update goes from there.
  input.addEventListener('input', e => {
    if (e.isComposing) {
      send({ type: 'composition', side: state.inputSide, text: input.value, start: input.selectionStart, end: input.selectionEnd });
      return;
    }
    // The textarea's own undo or redo (an Edit menu) is no typed text.
    if (e.inputType === 'historyUndo' || e.inputType === 'historyRedo') { input.value = ''; return; }
    if (input.value) send({ type: 'text', side: state.inputSide, text: input.value });
    input.value = '';
  });
  input.addEventListener('compositionstart', () => { input.value = ''; });
  input.addEventListener('compositionend', e => {
    send(e.data ? { type: 'commit', side: state.inputSide, text: e.data } : { type: 'cancel', side: state.inputSide });
    input.value = '';
  });
  // The textarea follows the caret of the page's focused text field, so the browser's IME window opens there.
  function placeInput(message) {
    if (message.side !== state.inputSide) return;
    const target = message.side === 'test' ? testCanvas : canvas;
    if (!message.editable) { input.style.position = ''; input.style.left = ''; input.style.top = ''; input.style.height = ''; return; }
    const rect = target.getBoundingClientRect();
    const scaleX = rect.width / Math.max(1, target.width), scaleY = rect.height / Math.max(1, target.height);
    input.style.position = 'fixed';
    input.style.left = rect.left + message.x * scaleX + 'px';
    input.style.top = rect.top + message.y * scaleY + 'px';
    input.style.height = Math.max(1, message.height * scaleY) + 'px';
  }

  // Ctrl+Plus, Ctrl+Minus and Ctrl+0 zoom the page, wherever the focus is.
  window.addEventListener('keydown', e => {
    if (!(e.ctrlKey || e.metaKey) || e.altKey) return;
    if (e.key === '+' || e.key === '=') { e.preventDefault(); e.stopPropagation(); zoomIn(); }
    else if (e.key === '-') { e.preventDefault(); e.stopPropagation(); zoomOut(); }
    else if (e.key === '0') { e.preventDefault(); e.stopPropagation(); setZoom(100); }
  }, true);
})();
